using System.Globalization;
using System.Text;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;
using LStr = MoonVeil.Core.Ast.String;

namespace MoonVeil.Core.Naming;

internal static class Nm
{
    public static bool IsUp(char c) => c is >= 'A' and <= 'Z';
    public static bool IsLo(char c) => c is >= 'a' and <= 'z';
    public static bool IsDi(char c) => c is >= '0' and <= '9';
    public static bool IsLe(char c) => IsUp(c) || IsLo(c);
    public static bool IsAl(char c) => IsLe(c) || IsDi(c);

    public static IEnumerable<Node> Nodes(IEnumerable<Stat> stats)
    {
        var stack = new Stack<Node>();
        var top = stats as IReadOnlyList<Stat> ?? new List<Stat>(stats);
        for (int i = top.Count - 1; i >= 0; i--) stack.Push(top[i]);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Stat s)
            {
                var exprs = StatExprs(s);
                var pending = new List<Stat>();
                foreach (var b in SubBlocks(s)) pending.AddRange(b);
                for (int i = pending.Count - 1; i >= 0; i--) stack.Push(pending[i]);
                for (int i = exprs.Count - 1; i >= 0; i--) stack.Push(exprs[i]);
                continue;
            }
            yield return x;
            if (x is Function f)
                for (int i = f.Body.Count - 1; i >= 0; i--) stack.Push(f.Body[i]);
            else
            {
                var kids = ChildrenExpr((Expr)x);
                for (int i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
            }
        }
    }

    public static List<Expr> ChildrenExpr(Expr e)
    {
        var r = new List<Expr>();
        switch (e)
        {
            case Index ix:
                r.Add(ix.Obj); r.Add(ix.Key); break;
            case Call c:
                r.Add(c.Func); r.AddRange(c.Args); break;
            case Method m:
                r.Add(m.Obj); r.AddRange(m.Args); break;
            case BinOp b:
                r.Add(b.Left); r.Add(b.Right); break;
            case UnOp u:
                r.Add(u.Operand); break;
            case Paren p:
                r.Add(p.Expr); break;
            case LStr str:
                break;
            case Table t:
                foreach (var f in t.Fields)
                {
                    if (f.Kind == "expr" && f.Key is Expr k) r.Add(k);
                    if (f.Value is Expr v) r.Add(v);
                }
                break;
            case IfExpr ie:
                r.Add(ie.Conds[0]); r.Add(ie.Values[0]); r.Add(ie.Orelse); break;
        }
        return r;
    }

    public static List<Expr> StatExprs(Stat s)
    {
        switch (s)
        {
            case Local l: return l.Exprs;
            case Assign a:
            {
                var r = new List<Expr>(a.Targets); r.AddRange(a.Exprs); return r;
            }
            case CallStat cs: return new List<Expr> { cs.Call.Func is Method mm ? mm : cs.Call };
            case If nif: return nif.Tests;
            case Return ret: return ret.Exprs;
            case CompoundAssign ca: return new List<Expr> { ca.Target, ca.Expr };
            case While w: return new List<Expr> { w.Cond };
            case Repeat rp: return new List<Expr> { rp.Cond };
            case NumFor nf:
            {
                var r = new List<Expr> { nf.Start, nf.Stop };
                if (nf.Step is not null) r.Add(nf.Step);
                return r;
            }
            case GenFor gf: return gf.Exprs;
            case LocalFunction lf: return new List<Expr> { lf.Func };
            case FunctionStat fs: return new List<Expr> { fs.Target, fs.Func };
            default: return new List<Expr>();
        }
    }

    public static List<List<Stat>> SubBlocks(Stat s)
    {
        switch (s)
        {
            case Do d: return new List<List<Stat>> { d.Body };
            case While w: return new List<List<Stat>> { w.Body };
            case Repeat r: return new List<List<Stat>> { r.Body };
            case NumFor nf: return new List<List<Stat>> { nf.Body };
            case GenFor gf: return new List<List<Stat>> { gf.Body };
            case If nif:
            {
                var r = new List<List<Stat>>(nif.Blocks);
                if (nif.Orelse is not null) r.Add(nif.Orelse);
                return r;
            }
            default: return new List<List<Stat>>();
        }
    }

    public static IEnumerable<Stat> IterStats(IEnumerable<Stat> stats)
    {
        var stack = new Stack<List<Stat>>();
        stack.Push(new List<Stat>(stats));
        while (stack.Count > 0)
        {
            var lst = stack.Pop();
            foreach (var st in lst)
            {
                yield return st;
                foreach (var b in SubBlocks(st)) stack.Push(b);
                foreach (var e in StatExprs(st))
                    foreach (var f in FuncsInExpr(e)) stack.Push(f.Body);
            }
        }
    }

    public static List<Function> FuncsInExpr(Expr e)
    {
        var outp = new List<Function>();
        var stack = new Stack<Expr>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Function f) { outp.Add(f); continue; }
            if (x is Name or Number or LStr or Nil or TrueE or FalseE or Vararg) continue;
            foreach (var k in ChildrenExpr(x)) stack.Push(k);
        }
        return outp;
    }

    public static Expr WalkExprPost(Expr e, Func<Node, Node?> fn)
    {
        switch (e)
        {
            case Index ix:
                ix.Obj = (Expr)WalkExprPost(ix.Obj, fn);
                ix.Key = (Expr)WalkExprPost(ix.Key, fn);
                break;
            case Call c:
                c.Func = (Expr)WalkExprPost(c.Func, fn);
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = (Expr)WalkExprPost(c.Args[i], fn);
                break;
            case Method m:
                m.Obj = (Expr)WalkExprPost(m.Obj, fn);
                for (int i = 0; i < m.Args.Count; i++) m.Args[i] = (Expr)WalkExprPost(m.Args[i], fn);
                break;
            case BinOp b:
                b.Left = (Expr)WalkExprPost(b.Left, fn);
                b.Right = (Expr)WalkExprPost(b.Right, fn);
                break;
            case UnOp u:
                u.Operand = (Expr)WalkExprPost(u.Operand, fn);
                break;
            case Paren p:
                p.Expr = (Expr)WalkExprPost(p.Expr, fn);
                break;
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = (Expr)WalkExprPost(ie.Conds[i], fn);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = (Expr)WalkExprPost(ie.Values[i], fn);
                ie.Orelse = (Expr)WalkExprPost(ie.Orelse, fn);
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var f = t.Fields[i];
                    t.Fields[i] = new TableField(f.Kind,
                        f.Kind == "expr" && f.Key is Expr k ? (Expr)WalkExprPost(k, fn) : f.Key,
                        (Expr)WalkExprPost((Expr)f.Value, fn));
                }
                break;
        }
        var r = fn(e);
        return r is null ? e : (Expr)r;
    }

    public static Expr Unparen(Expr e)
    {
        while (e is Paren p) e = p.Expr;
        return e;
    }

    public static Expr? NumValNode(Expr e)
    {
        switch (e)
        {
            case Number n: return n;
            case Paren p: return NumValNode(p.Expr);
            case UnOp u when u.Op == "-":
            {
                var v = NumValNode(u.Operand);
                if (v is Number nn) return new Number(-ToDouble(nn.Value));
                return null;
            }
            default: return null;
        }
    }

    public static double? NumVal(Expr e)
    {
        var n = NumValNode(e);
        return n is Number nn ? ToDouble(nn.Value) : null;
    }

    public static double ToDouble(object v)
    {
        if (v is double d) return d;
        if (v is float f) return f;
        if (v is long l) return l;
        if (v is int i) return i;
        return Convert.ToDouble(v, CultureInfo.InvariantCulture);
    }

    public static bool IsLiteral(Expr e)
    {
        return e is Number or LStr or TrueE or FalseE or Nil
            || (e is Table t && t.Fields.Count == 0)
            || (e is UnOp u && u.Op == "-" && u.Operand is Number);
    }

    public static bool IsGenericWord(string n)
    {
        return n is "v" or "fn" or "arg" or "tbl" or "str" or "num" || GenericWithDigits(n);
    }

    private static bool GenericWithDigits(string n)
    {
        int i = 0;
        while (i < n.Length && Nm.IsLe(n[i])) i++;
        string word = n[..i];
        if (word is not ("v" or "fn" or "arg" or "tbl" or "str" or "num")) return false;
        if (i == n.Length) return true;
        for (int j = i; j < n.Length; j++) if (!Nm.IsDi(n[j])) return false;
        return true;
    }

    public static string? Ident(object? value)
    {
        if (value is not string s) return null;
        var b = new StringBuilder();
        foreach (char c in s)
            if (Nm.IsAl(c) || c == '_') b.Append(c);
        string r = b.ToString();
        if (r.Length == 0) return null;
        if (Nm.IsDi(r[0])) r = "_" + r;
        if (r.Length > 30) r = r[..30];
        return r;
    }

    public static string? LowerIdent(string? k)
    {
        if (string.IsNullOrEmpty(k)) return k;
        if (k is "CFrame" or "CFrames") return "cframe" + k[6..];
        bool upperNumUnderscore = true;
        bool hasUpper = false;
        foreach (char c in k)
        {
            if (Nm.IsUp(c)) hasUpper = true;
            if (!(Nm.IsUp(c) || Nm.IsDi(c) || c == '_')) upperNumUnderscore = false;
        }
        if (upperNumUnderscore && hasUpper)
        {
            var parts = new List<string>();
            foreach (var p in k.ToLowerInvariant().Split('_')) if (p.Length > 0) parts.Add(p);
            if (parts.Count == 0) return null;
            var sb = new StringBuilder(parts[0]);
            for (int i = 1; i < parts.Count; i++)
                sb.Append(char.ToUpperInvariant(parts[i][0])).Append(parts[i][1..]);
            return sb.ToString();
        }
        if (k.Length > 1 && Nm.IsUp(k[0]) && Nm.IsUp(k[1]))
        {
            int n = 0;
            while (n < k.Length && Nm.IsUp(k[n])) n++;
            return k[..(n - 1)].ToLowerInvariant() + k[(n - 1)..];
        }
        return char.ToLowerInvariant(k[0]) + k[1..];
    }

    public static string LowerFirst(string? n)
    {
        if (string.IsNullOrEmpty(n)) return n!;
        bool all = true;
        bool hasUpper = false;
        foreach (char c in n)
        {
            if (Nm.IsUp(c)) hasUpper = true;
            if (!(Nm.IsUp(c) || Nm.IsDi(c) || c == '_')) all = false;
        }
        if (all && hasUpper && (n.Contains('_') || n.Length > 4)) return LowerIdent(n)!;
        if (n == "LocalPlayer") return n;
        if (n is "UI" or "GUI") return n.ToLowerInvariant();
        if (n == "UserId") return "userId";
        if (n == "CFrame") return "cFrame";
        if (n.Length > 1 && Nm.IsUp(n[0]) && Nm.IsUp(n[1]))
        {
            int k = 0;
            while (k < n.Length && Nm.IsUp(n[k])) k++;
            if (k == n.Length) return n.ToLowerInvariant();
            return n[..(k - 1)].ToLowerInvariant() + n[(k - 1)..];
        }
        return char.ToLowerInvariant(n[0]) + n[1..];
    }

    public static string? Camel(string text, int maxwords = 4)
    {
        var words = CamelWords(text);
        if (words.Count == 0) return null;
        if (words.Count > maxwords) words.RemoveRange(maxwords, words.Count - maxwords);
        var sb = new StringBuilder();
        sb.Append(words[0].ToLowerInvariant());
        for (int i = 1; i < words.Count; i++)
        {
            var w = words[i];
            sb.Append(char.ToUpperInvariant(w[0])).Append(w[1..].ToLowerInvariant());
        }
        string r = sb.ToString();
        if (Nm.IsDi(r[0])) r = "n" + r;
        return r.Length > 32 ? r[..32] : r;
    }

    private static List<string> CamelWords(string text)
    {
        var outp = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            if (Nm.IsUp(text[i]))
            {
                if (i + 1 < text.Length && Nm.IsLo(text[i + 1]))
                {
                    int w = i + 2;
                    while (w < text.Length && Nm.IsLo(text[w])) w++;
                    while (w < text.Length && Nm.IsDi(text[w])) w++;
                    outp.Add(text[i..w]);
                    i = w;
                    continue;
                }
                int j = i;
                while (j < text.Length && Nm.IsUp(text[j])) j++;
                int chosen = 0;
                for (int L = j - i; L >= 1; L--)
                {
                    int pos = i + L;
                    if (pos + 1 < text.Length && Nm.IsUp(text[pos]) && Nm.IsLo(text[pos + 1]))
                    {
                        chosen = L;
                        break;
                    }
                }
                if (chosen > 0)
                {
                    outp.Add(text.Substring(i, chosen));
                    i += chosen;
                    continue;
                }
                int e = j;
                while (e < text.Length && Nm.IsDi(text[e])) e++;
                outp.Add(text[i..e]);
                i = e;
                continue;
            }
            if (Nm.IsLo(text[i]))
            {
                int j = i + 1;
                while (j < text.Length && Nm.IsLo(text[j])) j++;
                while (j < text.Length && Nm.IsDi(text[j])) j++;
                outp.Add(text[i..j]);
                i = j;
                continue;
            }
            if (Nm.IsDi(text[i]))
            {
                int j = i;
                while (j < text.Length && Nm.IsDi(text[j])) j++;
                outp.Add(text[i..j]);
                i = j;
                continue;
            }
            i++;
        }
        return outp;
    }

    public static string TitleText(string text)
    {
        int pos = text.IndexOf(':');
        string head = pos < 0 ? text : text[..pos];
        return head.Trim().Length > 0 ? head : text;
    }

    public static string? SimpleName(Expr e)
    {
        if (e is Index ix && ix.Key is LStr k) return k.Value;
        if (e is Name n) return n.Text;
        return null;
    }

    public static string StripDigits(string s)
    {
        int i = s.Length;
        while (i > 0 && Nm.IsDi(s[i - 1])) i--;
        return s[..i];
    }

    public static string StripNonIdent(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s) if (Nm.IsAl(c) || c == '_') sb.Append(c);
        return sb.ToString();
    }

    public static string StripNonWord(string s)
    {
        var sb = new StringBuilder();
        foreach (char c in s) if (Nm.IsAl(c)) sb.Append(c);
        return sb.ToString();
    }

    public static string? EndpointName(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s, @"/api/(?:v[0-9]+/)?([a-z][A-Za-z]{2,24})/?$");
        return m.Success ? m.Groups[1].Value : null;
    }

    public static bool IsRequestName(string s)
    {
        return s.Contains("request", StringComparison.OrdinalIgnoreCase)
            || s.Contains("HttpPost", StringComparison.OrdinalIgnoreCase)
            || s.Contains("PostAsync", StringComparison.OrdinalIgnoreCase)
            || s.Contains("RequestAsync", StringComparison.OrdinalIgnoreCase)
            || s.Contains("HttpGet", StringComparison.OrdinalIgnoreCase);
    }

    public static bool StartsUpperClass(string s)
    {
        if (s.Length < 2 || !Nm.IsUp(s[0])) return false;
        for (int i = 1; i < s.Length; i++) if (!Nm.IsAl(s[i])) return false;
        return true;
    }
}
