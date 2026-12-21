using MoonVeil.Core.Ast;
using LStr = MoonVeil.Core.Ast.String;

namespace MoonVeil.Core.Naming;

internal static class Roles
{
    private static readonly HashSet<string> TrivialMethods = new()
    {
        "Connect", "Wait", "GetService", "FindFirstChild", "WaitForChild", "IsA", "GetChildren",
        "GetDescendants", "Once"
    };
    private static readonly HashSet<string> ProtectedCalls = new() { "pcall", "xpcall", "spawn" };
    private static readonly HashSet<string> GenericRoles = new()
    {
        "value", "result", "object", "data", "text", "amount", "flag", "list", "map", "ok", "item",
        "instance", "callback", "mode", "found", "enabled", "count", "index", "options"
    };

    public static bool IsGeneric(string? name)
    {
        if (name is null) return false;
        string baseName = Nm.StripDigits(name);
        return Nm.IsGenericWord(baseName) || baseName.Length == 0;
    }

    private static string? Kind(Expr e)
    {
        switch (e)
        {
            case Paren p: return Kind(p.Expr);
            case Number: return "num";
            case UnOp u when u.Op is "-" or "#": return "num";
            case LStr: return "str";
            case TrueE:
            case FalseE: return "bool";
            case UnOp un when un.Op == "not": return "bool";
            case BinOp b:
                if (b.Op == "..") return "str";
                if (b.Op is "+" or "-" or "*" or "/" or "%" or "//" or "^") return "num";
                if (b.Op is "==" or "~=" or "<" or "<=" or ">" or ">=") return "bool";
                if (b.Op is "and" or "or")
                {
                    string? a = Kind(b.Left);
                    string? c = Kind(b.Right);
                    return a == c ? a : b.Op == "or" && a is null ? c : null;
                }
                return null;
            case Table: return "table";
            case Function: return "func";
            case Call call:
            {
                if (call.Func is Name fn && fn.Var is null)
                {
                    if (fn.Text is "tick" or "time" or "elapsedTime") return "time";
                    if (fn.Text == "tonumber") return "num";
                    if (fn.Text == "tostring") return "str";
                }
                if (call.Func is Index ix && ix.Obj is Name on && on.Var is null && ix.Key is LStr k)
                {
                    string root = on.Text;
                    string key = k.Value;
                    if (root == "math") return "num";
                    if (root == "string" && key is "sub" or "format" or "rep" or "lower" or "upper" or "char" or "reverse" or "gsub")
                        return "str";
                    if (root == "os" && key is "clock" or "time") return "time";
                    if (root == "table" && key == "concat") return "str";
                }
                return null;
            }
            case Method m when m.Name is "sub" or "format" or "rep" or "lower" or "upper" or "gsub" or "reverse":
                return "str";
            default: return null;
        }
    }

    public static string? VarRole(Var v, Usage usage, Dictionary<Var, List<Expr>> inits)
    {
        var vals = new List<Expr>();
        if (inits.TryGetValue(v, out var iv)) vals.AddRange(iv);
        if (usage.Writes.TryGetValue(v, out var wv)) vals.AddRange(wv);
        var kinds = new HashSet<string?>();
        foreach (var x in vals) if (x is not Nil) kinds.Add(Kind(x));
        if (kinds.Contains(null) && kinds.Count > 1) kinds.Remove(null);
        usage.Feat.TryGetValue(v, out var f);
        f ??= new Dictionary<string, int>();
        foreach (var x in vals)
            if (x is BinOp b && b.Op == "-" && b.Left is Index ix && ix.Key is LStr k
                && k.Value is "Position" or "AbsolutePosition" or "CFrame") return "delta";
        if (kinds.Count == 1 && kinds.Contains("func")) return null;
        if (usage.UiVar.TryGetValue(v, out var ui)) return ui;
        var sh = usage.SinkHint(v);
        if (sh is not null) return sh;
        if (kinds.Count == 1 && kinds.Contains("time")) return "lastTime";
        if (kinds.Count == 1 && kinds.Contains("str") || kinds.Count == 0 && (f.ContainsKey("concat") || f.ContainsKey("strmethod")))
            return "text";
        if (kinds.Count == 1 && kinds.Contains("bool")) return "flag";
        if (kinds.Count == 1 && kinds.Contains("num") || kinds.Count == 0 && f.ContainsKey("arith"))
        {
            if (f.ContainsKey("asindex")) return "index";
            if (f.ContainsKey("counter")) return "count";
            return "amount";
        }
        if (kinds.Count == 1 && kinds.Contains("table") || f.ContainsKey("dynkey") || f.ContainsKey("len") || f.ContainsKey("insert") || f.ContainsKey("iterated"))
        {
            if (f.ContainsKey("insert") || f.ContainsKey("len") || f.ContainsKey("iterated")) return "list";
            if (f.ContainsKey("dynkey")) return "map";
            return "data";
        }
        if (f.ContainsKey("called")) return "callback";
        if (f.ContainsKey("strcmp")) return "mode";
        foreach (var k in f.Keys) if (k.StartsWith("key:", StringComparison.Ordinal) || k.StartsWith("method:", StringComparison.Ordinal)) return "object";
        return "value";
    }

    private static IEnumerable<Stat> StatsPreorder(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            yield return st;
            if (st is CallStat cs && cs.Call is Call c && c.Func is Name fn && fn.Var is null
                && ProtectedCalls.Contains(fn.Text) && c.Args.Count > 0 && c.Args[0] is Function cf)
                foreach (var x in StatsPreorder(cf.Body)) yield return x;
            foreach (var b in Nm.SubBlocks(st))
                foreach (var x in StatsPreorder(b)) yield return x;
        }
    }

    private static string? ApiEndpoint(Function f)
    {
        bool calls = false;
        string? endpoint = null;
        foreach (var e in Nm.Nodes(f.Body))
        {
            switch (e)
            {
                case Call c:
                {
                    string nm = "";
                    if (c.Func is Name fn) nm = fn.Var is not null ? fn.Var.Name : fn.Text;
                    else if (c.Func is Index ix && ix.Key is LStr k) nm = k.Value;
                    if (Nm.IsRequestName(nm)) calls = true;
                    break;
                }
                case Method m when Nm.IsRequestName(m.Name): calls = true; break;
                case LStr s when endpoint is null: endpoint = Nm.EndpointName(s.Value); break;
            }
        }
        return calls ? endpoint : null;
    }

    private static string? ReturnedName(Expr e)
    {
        switch (e)
        {
            case Paren p: return ReturnedName(p.Expr);
            case Name n when n.Var is not null:
            {
                string b = Nm.StripDigits(n.Var.Name);
                return b.Length > 0 && !Nm.IsGenericWord(b) && !GenericRoles.Contains(b) ? b : null;
            }
            case Index ix when ix.Key is LStr k:
            {
                string key = Nm.StripNonWord(k.Value);
                return key.Length > 0 && !Nm.IsDi(key[0]) ? Nm.LowerIdent(key) : null;
            }
            case Method m when m.Name is "FindFirstChild" or "WaitForChild" or "FindFirstChildOfClass" or "FindFirstChildWhichIsA"
                && m.Args.Count > 0 && m.Args[0] is LStr arg0:
            {
                string key = Nm.StripNonWord(arg0.Value);
                return key.Length > 0 && !Nm.IsDi(key[0]) ? Nm.LowerIdent(key) : null;
            }
            case Call c when c.Args.Count > 0 && c.Args[0] is LStr a0 && Nm.StartsUpperClass(a0.Value):
            {
                if (c.Func is Name fn && fn.Var is not null) return "create" + a0.Value;
                if (c.Func is Index fi && fi.Obj is Name fo && fo.Text is "Instance" or "Drawing"
                    && fi.Key is LStr fk && fk.Value == "new") return "create" + a0.Value;
                return null;
            }
            default: return null;
        }
    }

    public static string FuncRole(Function f)
    {
        var ownTables = new HashSet<Var>();
        foreach (var st in StatsPreorder(f.Body))
            if (st is Local l)
                for (int i = 0; i < l.Names.Count && i < l.Exprs.Count; i++)
                    if (l.Exprs[i] is Table && i < l.Vars.Count && l.Vars[i] is not null) ownTables.Add(l.Vars[i]);
        foreach (var st in StatsPreorder(f.Body))
        {
            if (st is Assign a && a.Targets.Count == 1 && a.Targets[0] is Index ti
                && ti.Obj is Name on && on.Var is not null && ownTables.Contains(on.Var)) continue;
            Expr? conn = null;
            if (st is CallStat cs) conn = cs.Call.Func is Method cmw && cs.Call.Args.Count == 0 ? cmw : cs.Call;
            else if (st is Assign a2 && a2.Exprs.Count == 1) conn = a2.Exprs[0];
            else if (st is Local l2 && l2.Exprs.Count == 1) conn = l2.Exprs[0];
            if (conn is Method cm && cm.Name is "Connect" or "Once" && cm.Obj is Index cio && cio.Key is LStr cik)
            {
                string k = Nm.StripNonWord(cik.Value);
                if (k.Length > 0) return "connect" + char.ToUpperInvariant(k[0]) + k[1..];
            }
            if (st is Assign a3 && a3.Targets.Count == 1 && a3.Targets[0] is Index ai && ai.Key is LStr aik)
            {
                string k = Nm.StripNonWord(aik.Value);
                if (k.Length > 0) return "update" + char.ToUpperInvariant(k[0]) + k[1..];
            }
            if (st is CallStat cms && cms.Call.Func is Method mm && !TrivialMethods.Contains(mm.Name))
            {
                string m = Nm.StripNonWord(mm.Name);
                if (m.Length > 0) return char.ToLowerInvariant(m[0]) + m[1..];
            }
            if (st is CallStat cg && cg.Call is Call gc && gc.Func is Name gn && gn.Var is null)
            {
                if (gn.Text is "print" or "warn") return "log";
                if (gn.Text is "setclipboard" or "toclipboard") return "copyToClipboard";
                if (gn.Text is "writefile" or "appendfile") return "save";
            }
            if (st is CallStat ct && ct.Call is Call tc && tc.Func is Index tci && tci.Obj is Name tco
                && tco.Text == "table" && tci.Key is LStr tck && tck.Value == "insert" && tc.Args.Count > 0)
            {
                var lst = tc.Args[0];
                string? basename = null;
                if (lst is Name ln) basename = Nm.StripDigits(ln.Var is not null ? ln.Var.Name : ln.Text);
                else if (lst is Index li && li.Key is LStr lik) basename = Nm.StripNonWord(lik.Value);
                if (basename is not null && basename.Length > 0 && !Nm.IsGenericWord(basename))
                    return "addTo" + char.ToUpperInvariant(basename[0]) + basename[1..];
                return "add";
            }
            if (st is Assign a4 && a4.Targets.Count == 1 && a4.Targets[0] is Name an && an.Var is not null
                && a4.Exprs.Count == 1 && a4.Exprs[0] is TrueE or FalseE)
                return a4.Exprs[0] is TrueE ? "enable" : "disable";
        }
        string? api = ApiEndpoint(f);
        if (api is not null) return api;
        var cands = new List<string>();
        foreach (var st in StatsPreorder(f.Body))
            if (st is Return r && r.Exprs.Count > 0)
            {
                string? c = ReturnedName(r.Exprs[0]);
                if (c is not null && c.StartsWith("create", StringComparison.Ordinal)) return c;
                if (c is not null && !cands.Contains(c)) cands.Add(c);
            }
        if (cands.Count == 1) return "get" + char.ToUpperInvariant(cands[0][0]) + cands[0][1..];
        foreach (var st in f.Body)
            if (st is Return r2 && r2.Exprs.Count > 0)
            {
                string? k = Kind(r2.Exprs[0]);
                return k switch { "bool" => "check", "str" => "format", "num" => "compute", _ => "get" };
            }
        return "run";
    }

    public static string ParamRole(Var v, Usage usage)
    {
        usage.Feat.TryGetValue(v, out var f);
        f ??= new Dictionary<string, int>();
        var keys = new HashSet<string>();
        foreach (var k in f.Keys) if (k.StartsWith("key:", StringComparison.Ordinal)) keys.Add(k[4..]);
        if (f.ContainsKey("called")) return "callback";
        if (f.ContainsKey("concat") || f.ContainsKey("strmethod")) return "text";
        if (f.ContainsKey("iterated") || f.ContainsKey("len") || f.ContainsKey("insert")) return "list";
        if (f.ContainsKey("dynkey")) return "map";
        if (keys.Count > 0)
            return keys.All(k => k.Length > 0 && (Nm.IsUp(k[0]) || Nm.IsLo(k[0]))) ? "options" : "data";
        if (f.ContainsKey("arith")) return "amount";
        if (f.ContainsKey("strcmp")) return "mode";
        return "value";
    }
}
