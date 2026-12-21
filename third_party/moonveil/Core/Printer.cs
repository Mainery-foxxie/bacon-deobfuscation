#nullable enable
using System.Text;
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Rendering;

public sealed class Printer
{
    private readonly string _indentStr;
    public readonly List<string> Lines = new();
    private int? _lastIdx;

    public Printer(string indent = "\t") => _indentStr = indent;

    public static string Repeat(string s, int count)
    {
        if (count <= 0) return "";
        if (s.Length == 1) return new string(s[0], count);
        var sb = new StringBuilder(s.Length * count);
        for (int i = 0; i < count; i++) sb.Append(s);
        return sb.ToString();
    }

    public void Emit(int depth, string text) => Lines.Add(Repeat(_indentStr, depth) + text);

    private static string Join(string sep, List<string> items) => string.Join(sep, items);

    private static List<string> ExprStrings(Printer p, List<Expr> exprs, int depth)
    {
        var result = new List<string>(exprs.Count);
        for (int i = 0; i < exprs.Count; i++) result.Add(p.Expr(exprs[i], depth));
        return result;
    }

    public string Expr(Expr e, int depth = 0)
    {
        switch (e)
        {
            case Name n: return n.Text;
            case Number num: return LuaText.FormatNumber(num.Value);
            case Ast.String str:
            {
                string? ls = LuaText.SourceStringLiteral(str.Value);
                return ls ?? LuaText.QuoteString(str.Value);
            }
            case Nil: return "nil";
            case TrueE: return "true";
            case FalseE: return "false";
            case Vararg: return "...";
            case Paren p: return "(" + Expr(p.Expr, depth) + ")";
            case Ast.Index ix:
            {
                string obj = Prefix(ix.Obj, depth);
                if (ix.Key is Ast.String sk && LuaText.IsIdent(sk.Value))
                    return obj + "." + sk.Value;
                return obj + "[" + Expr(ix.Key, depth) + "]";
            }
            case Call c:
                return Prefix(c.Func, depth) + Args(c.Args, depth);
            case Method m:
                return Prefix(m.Obj, depth) + ":" + m.Name + Args(m.Args, depth);
            case Function f:
                return FuncExpr(f, depth);
            case Table t:
                return TableText(t, depth);
            case BinOp b:
                return BinOpText(b, depth);
            case UnOp u:
                return UnOpText(u, depth);
            case MultiRef mr:
                return $"<{mr.Var.Name}...>";
            case SelectN sn:
                return $"<{sn.Var.Name}#{sn.Index}>";
            case ClosureExpr ce:
                return ce.Func is not null ? FuncExpr(ce.Func, depth) : $"<closure {ce.Proto}>";
            case IfExpr ie:
            {
                var parts = new StringBuilder();
                for (int i = 0; i < ie.Conds.Count && i < ie.Values.Count; i++)
                {
                    parts.Append(i == 0 ? "if " : " elseif ")
                         .Append(Expr(ie.Conds[i], depth))
                         .Append(" then ")
                         .Append(Expr(ie.Values[i], depth));
                }
                parts.Append(" else ").Append(Expr(ie.Orelse, depth));
                return parts.ToString();
            }
            default:
                throw new InvalidOperationException($"cannot print {e.GetType().Name}");
        }
    }

    public string MethodCallText(Call c, int depth) =>
        c.Func is Method m && c.Args.Count == 0 ? Expr(m, depth) : Expr(c, depth);

    public string Prefix(Expr e, int depth)
    {
        if (e is Name or Ast.Index or Call or Method or Paren) return Expr(e, depth);
        return "(" + Expr(e, depth) + ")";
    }

    private const int WrapArgs = 100;

    private string Args(List<Expr> args, int depth)
    {
        var items = ExprStrings(this, args, depth);
        string one = "(" + Join(", ", items) + ")";
        bool hasNewline = false;
        for (int i = 0; i < items.Count; i++) if (items[i].Contains('\n')) { hasNewline = true; break; }
        if (items.Count < 2 || LuaText.PyLen(one) <= WrapArgs || hasNewline) return one;
        var ind = Repeat(_indentStr, depth + 1);
        var buf = new StringBuilder("(\n");
        for (int i = 0; i < args.Count; i++)
        {
            if (i > 0) buf.Append(",\n");
            buf.Append(ind).Append(Expr(args[i], depth + 1));
        }
        buf.Append('\n').Append(Repeat(_indentStr, depth)).Append(')');
        return buf.ToString();
    }

    private string TableText(Table t, int depth)
    {
        if (t.Fields.Count == 0) return "{}";
        var items = new List<string>(t.Fields.Count);
        for (int i = 0; i < t.Fields.Count; i++)
        {
            var f = t.Fields[i];
            if (f.Kind == "pos")
            {
                items.Add(Expr((Expr)f.Value, depth + 1));
            }
            else if (f.Kind == "named" || (f.Key is Ast.String ks && LuaText.IsIdent(ks.Value)))
            {
                string keyText = f.Key is Ast.String kstr ? kstr.Value : "";
                items.Add(keyText + " = " + Expr((Expr)f.Value, depth + 1));
            }
            else
            {
                items.Add("[" + Expr((Expr)f.Key!, depth + 1) + "] = " + Expr((Expr)f.Value, depth + 1));
            }
        }
        string one = "{" + Join(", ", items) + "}";
        if (LuaText.PyLen(one) <= 100 && !one.Contains('\n')) return one;
        var ind = Repeat(_indentStr, depth + 1);
        var buf = new StringBuilder("{\n");
        for (int i = 0; i < items.Count; i++)
            buf.Append(ind).Append(items[i]).Append(",\n");
        buf.Append(Repeat(_indentStr, depth)).Append('}');
        return buf.ToString();
    }

    private string BinOpText(BinOp b, int depth)
    {
        string op = b.Op;
        LuaParser.BinPriority(op, out int lp, out int rp);
        string left = Expr(b.Left, depth);
        if (NeedsParen(b.Left, lp, false)) left = "(" + left + ")";
        string right = Expr(b.Right, depth);
        if (NeedsParen(b.Right, rp, true)) right = "(" + right + ")";
        return left + " " + op + " " + right;
    }

    public bool NeedsParen(Expr sub, int pri, bool isRight)
    {
        switch (sub)
        {
            case BinOp b:
            {
                LuaParser.BinPriority(b.Op, out int slp, out int srp);
                if (isRight) return slp <= pri;
                return srp < pri || slp < pri;
            }
            case UnOp:
                return pri > 8;
            case IfExpr:
                return true;
            case Function:
                return false;
            case Number num when !isRight && LuaText.IsNegativeNumber(num.Value):
                return pri > 8;
            default:
                return false;
        }
    }

    private string UnOpText(UnOp u, int depth)
    {
        string operand = Expr(u.Operand, depth);
        if (u.Operand is BinOp ob)
        {
            LuaParser.BinPriority(ob.Op, out int olp, out _);
            if (olp < 8 + 2 || ob.Op != "^") operand = "(" + operand + ")";
        }
        else if (u.Operand is IfExpr)
        {
            operand = "(" + operand + ")";
        }
        if (u.Op == "not") return "not " + operand;
        if (u.Op == "-" && operand.StartsWith('-')) return "- " + operand;
        return u.Op + operand;
    }

    public string FuncExpr(Function f, int depth)
    {
        var ps = new List<string>(f.Params);
        if (f.IsVararg) ps.Add("...");
        string head = "function(" + Join(", ", ps) + ")";
        if (f.Body.Count == 0) return head + " end";
        var sub = new Printer(_indentStr);
        sub.Block(f.Body, depth + 1);
        return head + "\n" + Join("\n", sub.Lines) + "\n" + Repeat(_indentStr, depth) + "end";
    }

    public void Block(List<Stat> stats, int depth)
    {
        int? saved = _lastIdx;
        _lastIdx = null;
        int spaced = 0;
        for (int i = 0; i < stats.Count; i++)
            if (stats[i] is not Comment and not Close) spaced++;
        bool doSpace = spaced >= 3;
        bool? prevMulti = null;
        int? head = null;
        for (int i = 0; i < stats.Count; i++)
        {
            var s = stats[i];
            int start = Lines.Count;
            Stat(s, depth, null);
            if (s is Comment or Close)
            {
                if (head is null && s is Comment) head = start;
                continue;
            }
            bool multi = Lines.Count - start > 1 || (start < Lines.Count && Lines[start].Contains('\n'));
            if (doSpace && prevMulti.HasValue && (multi || prevMulti.Value))
                Lines.Insert(head ?? start, "");
            head = null;
            prevMulti = multi;
            _lastIdx = Lines.Count - 1;
        }
        _lastIdx = saved;
    }

    public void Stat(Stat s, int depth, Stat? prev = null)
    {
        int ind = depth;
        switch (s)
        {
            case Local l:
            {
                var names = new List<string>(l.Names);
                if (l.Attribs is not null && l.Attribs.Count > 0)
                {
                    for (int i = 0; i < names.Count && i < l.Attribs.Count; i++)
                        if (!string.IsNullOrEmpty(l.Attribs[i])) names[i] += $" <{l.Attribs[i]}>";
                }
                if (l.Exprs.Count > 0)
                    Emit(ind, "local " + Join(", ", names) + " = " + Join(", ", ExprStrings(this, l.Exprs, depth)));
                else
                    Emit(ind, "local " + Join(", ", names));
                break;
            }
            case Assign a when a.Targets.Count == 1 && a.Exprs.Count == 1 &&
                                 a.Exprs[0] is Function f && FuncName(a.Targets[0]) is string fname:
            {
                var ps = new List<string>(f.Params);
                if (ps.Count > 0 && ps[0] == "self" && a.Targets[0] is Ast.Index)
                {
                    ps.RemoveAt(0);
                    int k = fname.LastIndexOf('.');
                    if (k >= 0) fname = fname.Substring(0, k) + ":" + fname.Substring(k + 1);
                }
                if (f.IsVararg) ps.Add("...");
                Emit(ind, $"function {fname}({Join(", ", ps)})");
                Block(f.Body, depth + 1);
                Emit(ind, "end");
                break;
            }
            case Assign a:
            {
                var targets = new List<string>(a.Targets.Count);
                for (int i = 0; i < a.Targets.Count; i++) targets.Add(Expr(a.Targets[i], depth));
                var exprs = ExprStrings(this, a.Exprs, depth);
                Emit(ind, Guard(Join(", ", targets), prev) + " = " + Join(", ", exprs));
                break;
            }
            case CompoundAssign ca:
                Emit(ind, Guard(Expr(ca.Target, depth), prev) + " " + ca.Op + "= " + Expr(ca.Expr, depth));
                break;
            case CallStat cs:
                Emit(ind, Guard(MethodCallText(cs.Call, depth), prev));
                break;
            case Do d:
                Emit(ind, "do");
                Block(d.Body, depth + 1);
                Emit(ind, "end");
                break;
            case While w:
                Emit(ind, Header("while", w.Cond, "do", depth));
                Block(w.Body, depth + 1);
                Emit(ind, "end");
                break;
            case Repeat r:
                Emit(ind, "repeat");
                Block(r.Body, depth + 1);
                Emit(ind, "until " + Expr(r.Cond, depth));
                break;
            case If nif:
            {
                for (int i = 0; i < nif.Tests.Count && i < nif.Blocks.Count; i++)
                {
                    Emit(ind, Header(i == 0 ? "if" : "elseif", nif.Tests[i], "then", depth));
                    Block(nif.Blocks[i], depth + 1);
                }
                if (nif.Orelse is not null)
                {
                    Emit(ind, "else");
                    Block(nif.Orelse, depth + 1);
                }
                Emit(ind, "end");
                break;
            }
            case NumFor nf:
            {
                string h = $"for {nf.VarName} = {Expr(nf.Start, depth)}, {Expr(nf.Stop, depth)}";
                if (nf.Step is not null) h += ", " + Expr(nf.Step, depth);
                Emit(ind, h + " do");
                Block(nf.Body, depth + 1);
                Emit(ind, "end");
                break;
            }
            case GenFor gf:
            {
                var exprs = new List<Expr>(gf.Exprs);
                while (exprs.Count > 1 && exprs[exprs.Count - 1] is Nil) exprs.RemoveAt(exprs.Count - 1);
                var exprTexts = ExprStrings(this, exprs, depth);
                Emit(ind, $"for {Join(", ", gf.Names)} in {Join(", ", exprTexts)} do");
                Block(gf.Body, depth + 1);
                Emit(ind, "end");
                break;
            }
            case FunctionStat fs:
            {
                var ps = new List<string>(fs.Func.Params);
                string name;
                if (fs.IsMethod && fs.Target is Ast.Index ti && ti.Key is Ast.String tks)
                {
                    if (ps.Count > 0) ps.RemoveAt(0);
                    name = Expr(ti.Obj, depth) + ":" + tks.Value;
                }
                else name = Expr(fs.Target, depth);
                if (fs.Func.IsVararg) ps.Add("...");
                Emit(ind, $"function {name}({Join(", ", ps)})");
                Block(fs.Func.Body, depth + 1);
                Emit(ind, "end");
                break;
            }
            case LocalFunction lf:
            {
                var ps = new List<string>(lf.Func.Params);
                if (lf.Func.IsVararg) ps.Add("...");
                Emit(ind, $"local function {lf.Name}({Join(", ", ps)})");
                Block(lf.Func.Body, depth + 1);
                Emit(ind, "end");
                break;
            }
            case Return ret:
                Emit(ind, ret.Exprs.Count > 0
                    ? "return " + Join(", ", ExprStrings(this, ret.Exprs, depth))
                    : "return");
                break;
            case Break: Emit(ind, "break"); break;
            case Continue: Emit(ind, "continue"); break;
            case Goto g: Emit(ind, "goto " + g.Label); break;
            case Label lab: Emit(ind, $"::{lab.Text}::"); break;
            case Comment cm:
            {
                string[] lines = cm.Text.Split('\n');
                for (int i = 0; i < lines.Length; i++) Emit(ind, "-- " + lines[i]);
                break;
            }
            case MultiAssign ma:
                Emit(ind, ma.Var.Name + "... := " + Expr(ma.Expr, depth));
                break;
            case Close cl:
                Emit(ind, "-- close " + cl.Var.Name);
                break;
            case SetListMulti sl:
            {
                string e = Expr(sl.Expr, depth);
                Emit(ind, $"table.move(table.pack({e}), 1, select(\"#\", {e}), {Expr(sl.Index, depth)}, {Expr(sl.Table, depth)}) --[[setlist]]");
                break;
            }
            default:
                throw new InvalidOperationException($"cannot print stat {s.GetType().Name}");
        }
    }

    private const int WrapHeader = 120;

    public string Header(string kw, Expr cond, string end, int depth)
    {
        string one = kw + " " + Expr(cond, depth) + " " + end;
        if (one.Contains('\n') || depth * 4 + LuaText.PyLen(one) <= WrapHeader) return one;
        if (cond is not BinOp b || (b.Op != "and" && b.Op != "or")) return one;
        string op = b.Op;
        var ops = new List<Expr>();
        Expr e = cond;
        while (e is BinOp eb && eb.Op == op)
        {
            ops.Add(eb.Right);
            e = eb.Left;
        }
        ops.Add(e);
        ops.Reverse();
        if (ops.Count < 3) return one;
        LuaParser.BinPriority(op, out int lp, out int rp);
        var ind = Repeat(_indentStr, depth + 1);
        var parts = new List<string>(ops.Count);
        for (int i = 0; i < ops.Count; i++)
        {
            string txt = Expr(ops[i], depth + 1);
            if (NeedsParen(ops[i], i == 0 ? lp : rp, i > 0)) txt = "(" + txt + ")";
            parts.Add(ind + (i == 0 ? "" : op + " ") + txt);
        }
        return kw + "\n" + Join("\n", parts) + "\n" + Repeat(_indentStr, depth) + end;
    }

    public string? FuncName(Expr tg)
    {
        var parts = new List<string>();
        while (tg is Ast.Index ix)
        {
            if (ix.Key is not Ast.String ks || !LuaText.IsIdent(ks.Value)) return null;
            parts.Add(ks.Value);
            tg = ix.Obj;
        }
        if (tg is not Name n) return null;
        parts.Add(n.Text);
        parts.Reverse();
        return Join(".", parts);
    }

    private string Guard(string text, Stat? prev)
    {
        if (text.StartsWith('(') && _lastIdx.HasValue)
        {
            int idx = _lastIdx.Value;
            if (idx >= 0 && idx < Lines.Count && !Lines[idx].EndsWith(';'))
                Lines[idx] += ";";
        }
        return text;
    }

    public static string ToSource(List<Stat> stats, string indent = "\t")
    {
        var p = new Printer(indent);
        p.Block(stats, 0);
        return string.Join("\n", p.Lines) + "\n";
    }

    public static string ExprToSource(Expr e) => new Printer().Expr(e);
}
