#nullable enable
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using MoonVeil.Core.Rendering;

namespace MoonVeil.Core.Ast;

public static class LuaPrinter
{
    public const int Width = 120;

    private static readonly Dictionary<string, int> Prec = new(StringComparer.Ordinal)
    {
        ["or"] = 1, ["and"] = 2,
        ["<"] = 3, [">"] = 3, ["<="] = 3, [">="] = 3, ["~="] = 3, ["=="] = 3,
        [".."] = 5, ["+"] = 6, ["-"] = 6, ["*"] = 7, ["/"] = 7, ["//"] = 7, ["%"] = 7, ["^"] = 10,
    };

    private static readonly HashSet<string> RightAssoc = new(StringComparer.Ordinal) { "..", "^" };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "if", "in",
        "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while",
    };

    private static readonly (double Value, string Text)[] PiForms =
    {
        (Math.PI, "math.pi"),
        (Math.PI / 2, "math.pi / 2"),
        (Math.PI / 3, "math.pi / 3"),
        (Math.PI / 4, "math.pi / 4"),
        (Math.PI / 6, "math.pi / 6"),
        (Math.PI / 8, "math.pi / 8"),
        (Math.PI / 12, "math.pi / 12"),
        (Math.PI / 180, "math.pi / 180"),
        (Math.PI * 2, "math.pi * 2"),
        (Math.PI * 2 / 3, "math.pi * 2 / 3"),
        (Math.PI * 3 / 2, "math.pi * 3 / 2"),
        (Math.PI * 3 / 4, "math.pi * 3 / 4"),
    };

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string ToSource(List<Stat> stats, bool prettyPi = false, string indent = "\t")
    {
        bool pi = prettyPi;
        if (pi)
        {
            foreach (var n in AstOps.IterNodes(stats))
                if (n is Name nm && nm.Var is { } v && v.Name == "math")
                {
                    pi = false;
                    break;
                }
        }
        var p = new Impl(indent, pi);
        p.Block(stats, 0);
        return string.Join("\n", p.Lines) + "\n";
    }

    public static string ExprSrc(Expr e) => new Impl("\t", false).E(e, 0, 0);

    private static string FmtNumber(object v)
    {
        if (v is bool b) v = b ? 1 : 0;
        if (v is double d)
        {
            if (double.IsNaN(d)) return "(0/0)";
            if (double.IsPositiveInfinity(d)) return "math.huge";
            if (double.IsNegativeInfinity(d)) return "-math.huge";
            if (d == Math.Floor(d) && Math.Abs(d) < 1e16)
            {
                if (d == 0.0 && LuaText.IsNegativeZero(d)) return "-0";
                return ((long)d).ToString(CultureInfo.InvariantCulture);
            }
            return LuaText.PyRepr(d);
        }
        return LuaText.FormatNumber(v);
    }

    private static int Len(string s) => LuaText.PyLen(s);

    private static string FirstLine(string s)
    {
        int i = s.IndexOf('\n');
        return i < 0 ? s : s.Substring(0, i);
    }

    private static string Esc(int o) => o switch
    {
        7 => "\\a",
        8 => "\\b",
        9 => "\\t",
        10 => "\\n",
        11 => "\\v",
        12 => "\\f",
        13 => "\\r",
        92 => "\\\\",
        _ => "",
    };

    private static string? DecodeUtf8(string s)
    {
        byte[] raw = new byte[s.Length];
        for (int i = 0; i < s.Length; i++) raw[i] = (byte)s[i];
        try { return StrictUtf8.GetString(raw); }
        catch (DecoderFallbackException) { return null; }
    }

    private static string? LongString(string s)
    {
        if (s.Length < 160 || s.IndexOf('\n') < 0 || s.IndexOf('\r') >= 0) return null;
        string? text = DecodeUtf8(s);
        if (text is null) return null;
        for (int i = 0; i < text.Length; i++)
        {
            int cp = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                cp = char.ConvertToUtf32(text[i], text[++i]);
            if ((cp < 32 && cp != '\n' && cp != '\t') || cp == 127) return null;
        }
        int level = 0;
        while (true)
        {
            string eq = new string('=', level);
            if (!text.Contains("]" + eq + "]", StringComparison.Ordinal) &&
                !text.EndsWith("]" + eq, StringComparison.Ordinal)) break;
            level++;
        }
        string pad = new string('=', level);
        return "[" + pad + "[" + (text.StartsWith('\n') ? "\n" : "") + text + "]" + pad + "]";
    }

    private static string FmtString(string s)
    {
        string? ls = LongString(s);
        if (ls is not null) return ls;
        int dq = 0, sq = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') dq++;
            else if (s[i] == '\'') sq++;
        }
        char q = dq > sq ? '\'' : '"';
        var sb = new StringBuilder();
        sb.Append(q);
        string? text = DecodeUtf8(s);
        if (text is not null)
        {
            for (int i = 0; i < text.Length; i++)
            {
                int cp = text[i];
                if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                    cp = char.ConvertToUtf32(text[i], text[++i]);
                string e = Esc(cp);
                if (e.Length != 0) { sb.Append(e); continue; }
                if (cp == q) { sb.Append('\\').Append(q); continue; }
                if (cp < 32 || cp == 127)
                {
                    bool digitNext = i + 1 < text.Length && char.IsDigit(text[i + 1]);
                    sb.Append('\\').Append(digitNext
                        ? cp.ToString("D3", CultureInfo.InvariantCulture)
                        : cp.ToString(CultureInfo.InvariantCulture));
                    continue;
                }
                sb.Append(char.ConvertFromUtf32(cp));
            }
        }
        else
        {
            for (int i = 0; i < s.Length; i++)
            {
                int o = s[i];
                string e = Esc(o);
                if (e.Length != 0) { sb.Append(e); continue; }
                if (o == q) { sb.Append('\\').Append(q); continue; }
                if (o < 32 || o >= 127)
                {
                    int nxt = i + 1 < s.Length ? s[i + 1] : 0;
                    sb.Append('\\').Append(nxt >= 48 && nxt <= 57
                        ? o.ToString("D3", CultureInfo.InvariantCulture)
                        : o.ToString(CultureInfo.InvariantCulture));
                    continue;
                }
                sb.Append((char)o);
            }
        }
        sb.Append(q);
        return sb.ToString();
    }

    private static bool IsIdent(string s)
    {
        if (s.Length == 0) return false;
        char c = s[0];
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_')) return false;
        for (int i = 1; i < s.Length; i++)
        {
            char d = s[i];
            if (!((d >= 'A' && d <= 'Z') || (d >= 'a' && d <= 'z') || (d >= '0' && d <= '9') || d == '_'))
                return false;
        }
        return !Keywords.Contains(s);
    }

    private static string? PiForm(double v)
    {
        for (int i = 0; i < PiForms.Length; i++)
            if (v == PiForms[i].Value) return PiForms[i].Text;
        return null;
    }

    private static string TakeChars(string s, int count)
    {
        if (count <= 0) return "";
        int idx = 0, seen = 0;
        while (idx < s.Length && seen < count)
        {
            seen++;
            idx++;
            if (char.IsHighSurrogate(s[idx - 1]) && idx < s.Length && char.IsLowSurrogate(s[idx])) idx++;
        }
        return s.Substring(0, idx);
    }

    private static string[] SplitLines(string s)
    {
        var res = new List<string>();
        int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\n' || c == '\r' || c == '\v' || c == '\f' || c == '\u0085' ||
                c == '\u2028' || c == '\u2029' || (c >= '\u001c' && c <= '\u001e'))
            {
                res.Add(s.Substring(start, i - start));
                if (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++;
                start = i + 1;
            }
        }
        if (start < s.Length) res.Add(s.Substring(start));
        return res.ToArray();
    }

    private sealed class Impl
    {
        private readonly string _ind;
        private readonly bool _pi;
        public readonly List<string> Lines = new();

        public Impl(string indent, bool pi)
        {
            _ind = indent;
            _pi = pi;
        }

        private string Ind(int lvl) => Printer.Repeat(_ind, lvl);

        private int WidthAt(int lvl, string text) => lvl * 4 + Len(FirstLine(text));

        private void Emit(int lvl, string s) => Lines.Add(Ind(lvl) + s);

        public string Fit(Expr e, int lvl, int used, int prec = 0)
        {
            if (e is Call { Args.Count: 0, Func: Method innerMethod }) return Fit(innerMethod, lvl, used, prec);
            string one = E(e, prec, lvl);
            if (used + Len(FirstLine(one)) <= Width) return one;
            switch (e)
            {
                case UnOp u when u.Op == "not" && u.Operand is BinOp ub && (ub.Op == "and" || ub.Op == "or"):
                {
                    string s2 = "not " + Fit(u.Operand, lvl, used + 4, 8);
                    return prec > 8 ? "(" + s2 + ")" : s2;
                }
                case BinOp b0 when b0.Op == "and" || b0.Op == "or" || b0.Op == "..":
                {
                    var ops = Chain(b0);
                    if (ops.Count < 2) return one;
                    int cont = (lvl + 1) * 4 + Len(b0.Op) + 1;
                    int p = Prec[b0.Op];
                    var parts = new List<string>
                    {
                        Fit(ops[0], lvl, used, p + (b0.Op == ".." ? 1 : 0)),
                    };
                    for (int i = 1; i < ops.Count; i++)
                        parts.Add(b0.Op + " " + Fit(ops[i], lvl + 1, cont, p + 1));
                    string s = string.Join("\n" + Ind(lvl + 1), parts);
                    return Prec[b0.Op] < prec ? "(" + s + ")" : s;
                }
                case Table t when t.Fields.Count > 0:
                    return TableText(t, lvl, true);
                case Call c:
                    return FitCall(c, one, lvl, used, c.Func, null);
                case Method m:
                    return FitCall(null, one, lvl, used, m.Obj, m);
                case Ast.Index ix when ix.Obj is Call or Method or Ast.Index:
                {
                    string o = Fit(ix.Obj, lvl, used + Len(one) - Len(Prefix(ix.Obj, lvl)));
                    if (ix.Key is String sk && IsIdent(sk.Value)) return o + "." + sk.Value;
                    return o + "[" + E(ix.Key, 0, lvl) + "]";
                }
                default:
                    return one;
            }
        }

        private string FitCall(Call? call, string one, int lvl, int used, Expr recv, Method? method)
        {
            List<Expr> args = call is not null ? call.Args : method!.Args;
            string head;
            if (recv is Call or Method or Ast.Index)
            {
                int tail = Len(one) - Len(Prefix(recv, lvl));
                head = Fit(recv, lvl, used + (args.Count <= 1 ? tail : 0));
            }
            else head = Prefix(recv, lvl);
            if (method is not null) head += ":" + method.Name;
            string last = head.LastIndexOf('\n') >= 0
                ? head.Substring(head.LastIndexOf('\n') + 1)
                : head;
            int col = head.IndexOf('\n') >= 0 ? Len(last) + lvl * 4 : used + Len(head);
            if (args.Count > 1)
            {
                string ind = Ind(lvl + 1);
                var vals = new List<string>(args.Count);
                for (int i = 0; i < args.Count; i++) vals.Add(Fit(args[i], lvl + 1, (lvl + 1) * 4));
                var sb = new StringBuilder(head + "(\n");
                for (int i = 0; i < vals.Count - 1; i++) sb.Append(ind).Append(vals[i]).Append(",\n");
                sb.Append(ind).Append(vals[^1]).Append('\n').Append(Ind(lvl)).Append(')');
                return sb.ToString();
            }
            if (args.Count == 1)
            {
                string a = Fit(args[0], lvl, col + 1);
                if (col + 1 + Len(FirstLine(a)) > Width && args[0] is not Table and not Function)
                {
                    a = Fit(args[0], lvl + 1, (lvl + 1) * 4);
                    return head + "(\n" + Ind(lvl + 1) + a + "\n" + Ind(lvl) + ")";
                }
                return head + "(" + a + ")";
            }
            return head + "()";
        }

        private List<Expr> Chain(BinOp e)
        {
            var outp = new List<Expr>();
            Go(e.Op, e, outp, e.Op == "..");
            return outp;
        }

        private void Go(string op, Expr x, List<Expr> outp, bool rightNested)
        {
            if (x is BinOp b && b.Op == op)
            {
                if (rightNested)
                {
                    outp.Add(b.Left);
                    Go(op, b.Right, outp, true);
                }
                else
                {
                    Go(op, b.Left, outp, false);
                    if (b.Right is BinOp rb && rb.Op == op) Go(op, b.Right, outp, false);
                    else outp.Add(b.Right);
                }
                return;
            }
            outp.Add(x);
        }

        private void CondLines(string kw, Expr c, string tail, int lvl)
        {
            string one = E(c, 0, lvl);
            if (one.IndexOf('\n') >= 0 || WidthAt(lvl, kw + " " + one + " " + tail) <= Width)
            {
                Emit(lvl, kw + " " + one + " " + tail);
                return;
            }
            if (c is BinOp b && (b.Op == "and" || b.Op == "or"))
            {
                var ops = Chain(b);
                if (ops.Count > 1)
                {
                    int p = Prec[b.Op];
                    Emit(lvl, kw);
                    Emit(lvl + 1, Fit(ops[0], lvl + 1, (lvl + 1) * 4, p));
                    for (int i = 1; i < ops.Count; i++)
                        Emit(lvl + 1, b.Op + " " + Fit(ops[i], lvl + 1, (lvl + 1) * 4 + Len(b.Op) + 1, p + 1));
                    Emit(lvl, tail);
                    return;
                }
            }
            Emit(lvl, kw + " " + Fit(c, lvl, lvl * 4 + Len(kw) + 1) + " " + tail);
        }

        private string WrapList(string head, List<string> items, int lvl)
        {
            var lines = new List<string> { head + items[0] };
            for (int i = 1; i < items.Count; i++)
            {
                string cur = lines[^1];
                int baseLvl = lines.Count == 1 ? lvl : lvl + 1;
                if (baseLvl * 4 + Len(cur) + 2 + Len(items[i]) > Width)
                {
                    lines[^1] = cur + ",";
                    lines.Add(items[i]);
                }
                else lines[^1] = cur + ", " + items[i];
            }
            return string.Join("\n" + Ind(lvl + 1), lines);
        }

        private string ExprsFit(List<Expr> exprs, int lvl, int used)
        {
            if (exprs.Count == 1) return Fit(exprs[0], lvl, used);
            var parts = new List<string>(exprs.Count);
            for (int i = 0; i < exprs.Count; i++) parts.Add(E(exprs[i], 0, lvl));
            string one = string.Join(", ", parts);
            bool multi = false;
            for (int i = 0; i < parts.Count; i++) if (parts[i].IndexOf('\n') >= 0) { multi = true; break; }
            if (used + Len(FirstLine(one)) <= Width || multi) return one;
            var outp = new List<string> { Fit(exprs[0], lvl, used) };
            for (int i = 1; i < exprs.Count; i++) outp.Add(Fit(exprs[i], lvl + 1, (lvl + 1) * 4));
            return string.Join(",\n" + Ind(lvl + 1), outp);
        }

        public string E(Expr e, int prec = 0, int lvl = 0)
        {
            switch (e)
            {
                case Name n:
                    return n.Var is not null ? n.Var.Name : n.Text;
                case Number num:
                {
                    if (_pi && num.Value is double d)
                    {
                        string? pf = d != 0 ? PiForm(Math.Abs(d)) : null;
                        if (pf is not null)
                        {
                            string s = d > 0 ? pf : "-" + pf;
                            bool composite = pf.IndexOf(' ') >= 0;
                            if ((d < 0 && prec > 7) || (composite && prec > Prec["*"]) ||
                                (composite && d < 0 && prec > 0)) return "(" + s + ")";
                            return s;
                        }
                    }
                    string t = FmtNumber(num.Value);
                    if (t.StartsWith('-') && prec > 8) return "(" + t + ")";
                    return t;
                }
                case String str:
                    return FmtString(str.Value);
                case Nil: return "nil";
                case TrueE: return "true";
                case FalseE: return "false";
                case Vararg: return "...";
                case Paren p: return "(" + E(p.Expr, 0, lvl) + ")";
                case Ast.Index ix:
                {
                    string o = Prefix(ix.Obj, lvl);
                    if (ix.Key is String sk && IsIdent(sk.Value)) return o + "." + sk.Value;
                    return o + "[" + E(ix.Key, 0, lvl) + "]";
                }
                case Call c when c.Func is Method && c.Args.Count == 0:
                    return E(c.Func, prec, lvl);
                case Call c:
                    return Prefix(c.Func, lvl) + "(" + Args(c.Args, lvl) + ")";
                case Method m:
                    return Prefix(m.Obj, lvl) + ":" + m.Name + "(" + Args(m.Args, lvl) + ")";
                case Function f:
                    return FuncExpr(f, lvl);
                case Table t:
                    return TableText(t, lvl);
                case BinOp b:
                {
                    int p = Prec.TryGetValue(b.Op, out int q) ? q : 0;
                    string ls, rs;
                    if (RightAssoc.Contains(b.Op))
                    {
                        ls = E(b.Left, p + 1, lvl);
                        rs = E(b.Right, p, lvl);
                    }
                    else if ((b.Op == "and" || b.Op == "or") && b.Right is BinOp rb && rb.Op == b.Op)
                    {
                        ls = E(b.Left, p, lvl);
                        rs = E(b.Right, p, lvl);
                    }
                    else
                    {
                        ls = E(b.Left, p, lvl);
                        rs = E(b.Right, p + 1, lvl);
                    }
                    if (p == 3 && b.Left is BinOp lb && Prec.TryGetValue(lb.Op, out int lp) && lp == 3)
                        ls = "(" + ls + ")";
                    string s = ls + " " + b.Op + " " + rs;
                    return p < prec ? "(" + s + ")" : s;
                }
                case UnOp u:
                {
                    string inner = E(u.Operand, 8, lvl);
                    string s;
                    if (u.Op == "not") s = "not " + inner;
                    else if (u.Op == "-" && inner.StartsWith('-'))
                        s = inner.StartsWith('(') ? "-" + inner : "-(" + inner + ")";
                    else s = u.Op + inner;
                    return prec > 8 ? "(" + s + ")" : s;
                }
                case IfExpr ie:
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < ie.Conds.Count && i < ie.Values.Count; i++)
                    {
                        sb.Append(i == 0 ? "if " : " elseif ")
                          .Append(E(ie.Conds[i], 0, lvl))
                          .Append(" then ")
                          .Append(E(ie.Values[i], 0, lvl));
                    }
                    sb.Append(" else ").Append(E(ie.Orelse, 0, lvl));
                    string s = sb.ToString();
                    return prec > 0 ? "(" + s + ")" : s;
                }
                case ClosureExpr ce when ce.Func is not null:
                    return FuncExpr(ce.Func, lvl);
                case ClosureExpr ce2:
                    return "<closure#" + RuntimeHelpers.GetHashCode(ce2).ToString(CultureInfo.InvariantCulture) + ">";
                default:
                    throw new NotSupportedException("cannot print expression " + e.GetType().Name);
            }
        }

        private string Prefix(Expr e, int lvl)
        {
            if (e is Name or Ast.Index or Call or Method or Paren) return E(e, 0, lvl);
            return "(" + E(e, 0, lvl) + ")";
        }

        private string Args(List<Expr> args, int lvl)
        {
            var parts = new List<string>(args.Count);
            for (int i = 0; i < args.Count; i++) parts.Add(E(args[i], 0, lvl));
            return string.Join(", ", parts);
        }

        private string TableText(Table t, int lvl, bool force = false)
        {
            if (t.Fields.Count == 0) return "{}";
            var items = new List<string>(t.Fields.Count);
            for (int i = 0; i < t.Fields.Count; i++)
            {
                var f = t.Fields[i];
                if (f.Kind == "pos") items.Add(E((Expr)f.Value, 0, lvl + 1));
                else if (f.Kind is "name" or "named" || (f.Key is String ks && IsIdent(ks.Value)))
                    items.Add((f.Key is String k ? k.Value : "") + " = " + E((Expr)f.Value, 0, lvl + 1));
                else items.Add("[" + E((Expr)f.Key!, 0, lvl + 1) + "] = " + E((Expr)f.Value, 0, lvl + 1));
            }
            string one = "{" + string.Join(", ", items) + "}";
            if (!force && Len(one) <= 100 && one.IndexOf('\n') < 0) return one;
            string ind = Ind(lvl + 1);
            int col = (lvl + 1) * 4;
            for (int i = 0; i < t.Fields.Count; i++)
            {
                string it = items[i];
                if (col + Len(FirstLine(it)) + 1 > Width)
                {
                    string v = E((Expr)t.Fields[i].Value, 0, lvl + 1);
                    string key = TakeChars(it, Len(it) - Len(v));
                    items[i] = key + Fit((Expr)t.Fields[i].Value, lvl + 1, col + Len(key));
                }
            }
            var sb = new StringBuilder("{\n");
            for (int i = 0; i < items.Count; i++) sb.Append(ind).Append(items[i]).Append(",\n");
            sb.Append(Ind(lvl)).Append('}');
            return sb.ToString();
        }

        private string FuncExpr(Function f, int lvl, string? name = null, bool skipSelf = false)
        {
            var ps = new List<string>(f.Params.Count);
            for (int i = 0; i < f.Params.Count; i++)
                ps.Add(AstOps.VName(f.Params[i], i < f.PVars.Count ? f.PVars[i] : null));
            if (skipSelf && ps.Count > 0) ps.RemoveAt(0);
            if (f.IsVararg) ps.Add("...");
            string head = "function" + (name is not null ? " " + name : "") + "(" + string.Join(", ", ps) + ")";
            if (f.Body.Count == 0) return head + " end";
            var sub = new Impl(_ind, _pi);
            sub.Block(f.Body, lvl + 1);
            return head + "\n" + string.Join("\n", sub.Lines) + "\n" + Ind(lvl) + "end";
        }

        private static bool IsFuncDef(Stat st)
        {
            switch (st)
            {
                case LocalFunction lf: return lf.Func.Body.Count > 0;
                case FunctionStat fs: return fs.Func.Body.Count > 0;
                case Local l0 when l0.Exprs.Count == 1 && l0.Exprs[0] is Function f0: return f0.Body.Count > 0;
                case Assign a0 when a0.Exprs.Count == 1 && a0.Exprs[0] is Function f1: return f1.Body.Count > 0;
                default: return false;
            }
        }

        public void Block(List<Stat> stats, int lvl)
        {
            bool prevMulti = false, prevFunc = false;
            for (int k = 0; k < stats.Count; k++)
            {
                int n = Lines.Count;
                Stat(stats[k], lvl);
                int added = Lines.Count - n;
                bool multi = added > 1 || (added == 1 && Lines[n].IndexOf('\n') >= 0);
                bool func = IsFuncDef(stats[k]);
                if (k > 0 && (func || prevFunc || (lvl == 0 && (multi || prevMulti))))
                {
                    Lines.Insert(n, "");
                    n++;
                }
                if (k > 0 && n > 0 && Lines.Count > n && Lines[n].TrimStart().StartsWith("(", StringComparison.Ordinal))
                {
                    int j = n - 1;
                    while (j > 0 && string.IsNullOrWhiteSpace(Lines[j])) j--;
                    Lines[j] += ";";
                }
                prevMulti = multi;
                prevFunc = func;
            }
        }

        public void Stat(Stat st, int lvl)
        {
            switch (st)
            {
                case Local l:
                {
                    var names = new List<string>(l.Names.Count);
                    for (int i = 0; i < l.Names.Count; i++)
                    {
                        string nm = AstOps.VName(l.Names[i], i < l.Vars.Count ? l.Vars[i] : null);
                        if (l.Attribs is not null && i < l.Attribs.Count && !string.IsNullOrEmpty(l.Attribs[i]))
                            nm += "<" + l.Attribs[i] + ">";
                        names.Add(nm);
                    }
                    string s = "local " + string.Join(", ", names);
                    if (l.Exprs.Count == 0 && WidthAt(lvl, s) > Width) s = WrapList("local ", names, lvl);
                    if (l.Exprs.Count > 0) s += " = " + ExprsFit(l.Exprs, lvl, lvl * 4 + Len(s) + 3);
                    Emit(lvl, s);
                    break;
                }
                case LocalFunction lf:
                    Emit(lvl, "local " + FuncExpr(lf.Func, lvl,
                        AstOps.VName(lf.Name, lf.Vars.Count > 0 ? lf.Vars[0] : null)));
                    break;
                case FunctionStat fs:
                {
                    if (fs.IsMethod && fs.Target is Ast.Index tg && tg.Key is String tks)
                        Emit(lvl, FuncExpr(fs.Func, lvl, E(tg.Obj, 0, lvl) + ":" + tks.Value, true));
                    else Emit(lvl, FuncExpr(fs.Func, lvl, E(fs.Target, 0, lvl)));
                    break;
                }
                case Assign a:
                {
                    var targets = new List<string>(a.Targets.Count);
                    for (int i = 0; i < a.Targets.Count; i++) targets.Add(E(a.Targets[i], 0, lvl));
                    string lhs = string.Join(", ", targets);
                    Emit(lvl, lhs + " = " + ExprsFit(a.Exprs, lvl, lvl * 4 + Len(lhs) + 3));
                    break;
                }
                case CompoundAssign ca:
                    Emit(lvl, E(ca.Target, 0, lvl) + " " + ca.Op + "= " + E(ca.Expr, 0, lvl));
                    break;
                case CallStat cs:
                    Emit(lvl, Fit(cs.Call, lvl, lvl * 4));
                    break;
                case Do d:
                    Emit(lvl, "do");
                    Block(d.Body, lvl + 1);
                    Emit(lvl, "end");
                    break;
                case While w:
                    CondLines("while", w.Cond, "do", lvl);
                    Block(w.Body, lvl + 1);
                    Emit(lvl, "end");
                    break;
                case Repeat r:
                    Emit(lvl, "repeat");
                    Block(r.Body, lvl + 1);
                    Emit(lvl, "until " + E(r.Cond, 0, lvl));
                    break;
                case If nif:
                {
                    for (int i = 0; i < nif.Tests.Count && i < nif.Blocks.Count; i++)
                    {
                        CondLines(i == 0 ? "if" : "elseif", nif.Tests[i], "then", lvl);
                        Block(nif.Blocks[i], lvl + 1);
                    }
                    if (nif.Orelse is { Count: > 0 })
                    {
                        Emit(lvl, "else");
                        Block(nif.Orelse, lvl + 1);
                    }
                    Emit(lvl, "end");
                    break;
                }
                case NumFor nf:
                {
                    string var = AstOps.VName(nf.VarName, nf.Vars.Count > 0 ? nf.Vars[0] : null);
                    string s = "for " + var + " = " + E(nf.Start, 0, lvl) + ", " + E(nf.Stop, 0, lvl);
                    if (nf.Step is not null) s += ", " + E(nf.Step, 0, lvl);
                    Emit(lvl, s + " do");
                    Block(nf.Body, lvl + 1);
                    Emit(lvl, "end");
                    break;
                }
                case GenFor gf:
                {
                    var names = new List<string>(gf.Names.Count);
                    for (int i = 0; i < gf.Names.Count; i++)
                        names.Add(AstOps.VName(gf.Names[i], i < gf.Vars.Count ? gf.Vars[i] : null));
                    string head = "for " + string.Join(", ", names) + " in ";
                    Emit(lvl, head + ExprsFit(gf.Exprs, lvl, lvl * 4 + Len(head)) + " do");
                    Block(gf.Body, lvl + 1);
                    Emit(lvl, "end");
                    break;
                }
                case Return ret:
                    Emit(lvl, ret.Exprs.Count > 0
                        ? "return " + ExprsFit(ret.Exprs, lvl, lvl * 4 + 7)
                        : "return");
                    break;
                case Break: Emit(lvl, "break"); break;
                case Continue: Emit(lvl, "continue"); break;
                case Comment cm:
                {
                    string[] lines = SplitLines(cm.Text);
                    for (int i = 0; i < lines.Length; i++) Emit(lvl, "-- " + lines[i]);
                    break;
                }
                default:
                {
                    var parts = new List<string>();
                    var props = st.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                    for (int i = 0; i < props.Length; i++)
                    {
                        if (props[i].Name is nameof(Node.Kind) or nameof(Node.Children)) continue;
                        object? v = props[i].GetValue(st);
                        if (v is Node n) parts.Add(props[i].Name + "=" + E((Expr)n, 0, lvl));
                        else if (v is IEnumerable<Expr> list)
                        {
                            var vals = new List<string>();
                            foreach (var x in list) vals.Add(E(x, 0, lvl));
                            parts.Add(props[i].Name + "=[" + string.Join(", ", vals) + "]");
                        }
                        else parts.Add(props[i].Name + "=" + (v?.ToString() ?? "None"));
                    }
                    Emit(lvl, "--[[IR " + st.GetType().Name + " " + string.Join(" ", parts) + "]]");
                    break;
                }
            }
        }
    }
}
