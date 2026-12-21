#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Eval;
using MoonVeil.Core.Flow;
using MoonVeil.Core.Passes;

namespace MoonVeil.Core.Source;

internal static class Sc
{
    public static List<Expr> Cx(Expr e)
    {
        var o = new List<Expr>();
        switch (e)
        {
            case Index ix:
                o.Add(ix.Obj);
                o.Add(ix.Key);
                break;
            case Call c:
                o.Add(c.Func);
                o.AddRange(c.Args);
                break;
            case Method m:
                o.Add(m.Obj);
                o.AddRange(m.Args);
                break;
            case BinOp b:
                o.Add(b.Left);
                o.Add(b.Right);
                break;
            case UnOp u:
                o.Add(u.Operand);
                break;
            case Paren p:
                o.Add(p.Expr);
                break;
            case Table t:
                foreach (var f in t.Fields)
                {
                    if (f.Kind == "expr" && f.Key is Expr k) o.Add(k);
                    o.Add((Expr)f.Value);
                }
                break;
            case IfExpr ie:
                o.AddRange(ie.Conds);
                o.AddRange(ie.Values);
                if (ie.Orelse is not null) o.Add(ie.Orelse);
                break;
        }
        return o;
    }

    public static Func<Expr, Expr?> Fns(Func<Expr, Expr?> fn) => AstOps.WithFunctions(fn);

    public static void Map(List<Stat> stats, Func<Expr, Expr?> fn) => AstOps.MapExprs(stats, Fns(fn));

    public static bool HasCall(List<Stat> stats)
    {
        foreach (var n in Su.Nod(stats))
            if (n is Call or Method) return true;
        return false;
    }

    public static bool IsIdent(string s)
    {
        if (s.Length == 0) return false;
        if (!(char.IsLetter(s[0]) || s[0] == '_')) return false;
        for (int i = 1; i < s.Length; i++)
            if (!(char.IsLetterOrDigit(s[i]) || s[i] == '_')) return false;
        return true;
    }

    public static bool SetEq(HashSet<Var> a, HashSet<Var> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var v in a) if (!b.Contains(v)) return false;
        return true;
    }

    public static HashSet<Var> Union(HashSet<Var> a, HashSet<Var> b)
    {
        var o = new HashSet<Var>(a);
        o.UnionWith(b);
        return o;
    }

    public static HashSet<Var> Minus(HashSet<Var> a, HashSet<Var> b)
    {
        var o = new HashSet<Var>(a);
        o.ExceptWith(b);
        return o;
    }

    public static Expr ParenIfNeeded(Expr e) =>
        e is Call or Method or Vararg ? new Paren(e) : e;
}

internal readonly record struct Ev(string Kind, Expr? Who, bool Cond);

internal sealed class VSet
{
    private readonly HashSet<Var>? _set;
    public VSet(HashSet<Var>? set) { _set = set; }
    public bool Contains(Var v) => _set is null || _set.Contains(v);
}

internal sealed class Occ
{
    public readonly Dictionary<Var, int> Reads = new();
    public readonly Dictionary<Var, int> Writes = new();
    public readonly HashSet<Var> Captured = new();

    public Occ(List<Stat> chunk) { Block(chunk, null); }

    private void Name(Name n, Function? fn, bool write)
    {
        if (n.Var is null) return;
        var d = write ? Writes : Reads;
        d[n.Var] = d.TryGetValue(n.Var, out int k) ? k + 1 : 1;
        if (!Su.Ref(n.Var.Func, fn)) Captured.Add(n.Var);
    }

    private void PV(Function f, int i) { Name(new Name(f.Params[i], f.PVars[i]), f, true); }

    private void Expr(Expr e, Function? fn)
    {
        var stack = new Stack<Expr>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            switch (x)
            {
                case Name nm:
                    Name(nm, fn, false);
                    break;
                case Function f:
                    Func(f);
                    break;
                default:
                    foreach (var c in Sc.Cx(x)) stack.Push(c);
                    break;
            }
        }
    }

    private void Func(Function f)
    {
        for (int i = 0; i < f.Params.Count; i++) PV(f, i);
        Block(f.Body, f);
    }

    private void Block(List<Stat> stats, Function? fn)
    {
        foreach (var st in stats)
        {
            switch (st)
            {
                case Local l:
                    foreach (var e in l.Exprs) Expr(e, fn);
                    for (int i = 0; i < l.Vars.Count; i++)
                    {
                        var n = new Name(l.Names[i], l.Vars[i]);
                        if (l.Exprs.Count > 0) Name(n, fn, true);
                        else if (l.Vars[i] is not null && !Su.Ref(l.Vars[i].Func, fn)) Captured.Add(l.Vars[i]);
                    }
                    break;
                case Assign a:
                    foreach (var e in a.Exprs) Expr(e, fn);
                    foreach (var t in a.Targets)
                    {
                        if (t is Name nm) Name(nm, fn, true);
                        else Expr(t, fn);
                    }
                    break;
                case CompoundAssign ca:
                    Expr(ca.Expr, fn);
                    if (ca.Target is Name ct)
                    {
                        Name(ct, fn, true);
                        Name(ct, fn, false);
                    }
                    else Expr(ca.Target, fn);
                    break;
                case LocalFunction lf:
                    Name(new Name(lf.Name, Su.LFV(lf)), fn, true);
                    Func(lf.Func);
                    break;
                case FunctionStat fs:
                    if (fs.Target is Name ft)
                    {
                        if (ft.Var is not null) Name(ft, fn, true);
                    }
                    else Expr(fs.Target, fn);
                    Func(fs.Func);
                    break;
                case NumFor nf:
                    if (nf.Start is not null) Expr(nf.Start, fn);
                    Expr(nf.Stop, fn);
                    if (nf.Step is not null) Expr(nf.Step, fn);
                    Name(new Name(nf.VarName, Su.NFV(nf)), fn, true);
                    Block(nf.Body, fn);
                    break;
                case GenFor g:
                    foreach (var e in g.Exprs) Expr(e, fn);
                    foreach (var v in g.Vars) Name(new Name(v.Name, v), fn, true);
                    Block(g.Body, fn);
                    break;
                default:
                    foreach (var e in Su.Tex(st)) Expr(e, fn);
                    foreach (var b in Su.Blo(st)) Block(b, fn);
                    break;
            }
        }
    }

    public int NReads(Var v) => Reads.TryGetValue(v, out int n) ? n : 0;
    public int NWrites(Var v) => Writes.TryGetValue(v, out int n) ? n : 0;
}

internal static class Clean
{
    public const string Mark = "__mv_unpack";
    public static readonly HashSet<string> PureBuiltins = new()
    {
        "bit32.band", "bit32.bor", "bit32.bxor", "bit32.bnot", "bit32.lshift", "bit32.rshift",
        "bit32.arshift", "bit32.extract", "bit32.replace", "bit32.lrotate", "bit32.rrotate",
        "bit32.btest", "bit32.countlz", "bit32.countrz", "math.floor", "math.ceil", "math.abs",
        "math.max", "math.min", "math.sqrt", "math.fmod", "math.modf", "math.clamp", "math.sign",
        "string.byte", "string.char", "string.sub", "string.len", "string.lower", "string.upper",
        "string.rep", "string.reverse", "select", "type", "typeof", "tonumber", "rawequal",
        "rawlen", "rawget"
    };

    public static Dictionary<Var, string> Aliases = new();
    public static HashSet<Var> EnvVars = new();
    public static bool PureCallsOk;
    public static bool LaddersOk;

    public static bool PureCall(Expr e)
    {
        if (!PureCallsOk) return false;
        var f = Su.Un(e is Call c ? c.Func : e);
        if (f is Name nm && nm.Var is not null)
            return Aliases.TryGetValue(nm.Var, out string? p) && PureBuiltins.Contains(p);
        var q = Cff.BuiltinPath(f);
        return q is not null && PureBuiltins.Contains(q);
    }

    public static bool SafeValue(Expr e)
    {
        e = Su.Un(e);
        switch (e)
        {
            case Number or String or Nil or TrueE or FalseE or Function or Vararg:
                return true;
            case Name nm:
                return nm.Var is not null;
            case UnOp u when u.Op == "-" && Su.Un(u.Operand) is Number:
                return true;
            case UnOp u when u.Op == "not":
                return SafeValue(u.Operand);
            case Table t:
                foreach (var f in t.Fields)
                {
                    if (f.Kind == "expr" && f.Key is Expr k && !SafeValue(k)) return false;
                    if (!SafeValue((Expr)f.Value)) return false;
                }
                return true;
            default:
                return false;
        }
    }

    public static bool PureValue(Expr e)
    {
        e = Su.Un(e);
        switch (e)
        {
            case Number or String or Nil or TrueE or FalseE or Function or Vararg:
                return true;
            case Name:
                return true;
            case UnOp u when u.Op == "-" && Su.Un(u.Operand) is Number:
                return true;
            case Table t:
                foreach (var f in t.Fields)
                {
                    if (f.Kind == "expr" && f.Key is Expr k && !PureValue(k)) return false;
                    if (!PureValue((Expr)f.Value)) return false;
                }
                return true;
            case Index ix when Su.Un(ix.Obj) is Name n && n.Var is not null && EnvVars.Contains(n.Var):
                return true;
            case Call c:
            {
                var f = Su.Un(c.Func);
                if (f is Name nm && nm.Var is null && nm.Text == "getfenv" && c.Args.Count == 0) return true;
                return f is Function fn && c.Args.Count == 0 && PureBody(fn.Body);
            }
            default:
                return Cff.BuiltinPath(e) is not null;
        }
    }

    public static bool PureBody(List<Stat> body)
    {
        foreach (var st in body)
        {
            if (st is LocalFunction) continue;
            if (st is Local l && l.Exprs.All(PureValue)) continue;
            if (st is Return r && r.Exprs.All(PureValue)) continue;
            return false;
        }
        return true;
    }

    public static object? Effect(Expr e)
    {
        var x = Su.Un(e);
        if (PureValue(x)) return null;
        if (x is Method m) return new CallStat(new Call(m, new List<Expr>()));
        if (x is Call) return new CallStat((Call)x);
        return false;
    }

    public static int CountReadsIn(List<Stat> stats, Var v)
    {
        int n = 0;
        foreach (var e in Su.Nod(stats))
            if (e is Name nm && Su.Eq(nm.Var, v)) n++;
        foreach (var st in Su.Its(stats))
            if (st is Assign a)
                foreach (var t in a.Targets)
                    if (t is Name nm && Su.Eq(nm.Var, v)) n--;
        return n;
    }

    public static bool Ment(List<Stat> stats, Var v) => Su.Ment(stats, v, true);

    public static bool HasEscape(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            if (st is Break or Continue) return true;
            if (Su.IsLoop(st)) continue;
            foreach (var b in Su.Blo(st))
                if (HasEscape(b)) return true;
        }
        return false;
    }

    public static bool Defines(Stat st, Var v) =>
        st is Assign a && a.Targets.Any(t => t is Name nm && Su.Eq(nm.Var, v));

    public static bool IsPackFunc(Expr e)
    {
        e = Su.Un(e);
        if (e is not Function f || !f.IsVararg || f.Params.Count != 0 || f.Body.Count != 1
            || f.Body[0] is not Return ret || ret.Exprs.Count != 1
            || Su.Un(ret.Exprs[0]) is not Table t || t.Fields.Count != 2) return false;
        var flds = new Dictionary<double, Expr>();
        int pos = 1;
        foreach (var fld in t.Fields)
        {
            double kv = fld.Kind == "pos" ? pos++ : AstOps.NumVal((Expr)fld.Key!) ?? -1;
            flds[kv] = Su.Un((Expr)fld.Value);
        }
        if (!flds.TryGetValue(1, out var a) || !flds.TryGetValue(2, out var b)) return false;
        if (a is not Table at || at.Fields.Count != 1 || Su.Un((Expr)at.Fields[0].Value) is not Vararg) return false;
        return b is Call bc && bc.Args.Count == 2 && bc.Args[0] is String s && s.Value == "#"
            && bc.Args[1] is Vararg;
    }

    public static bool IsUnpackFunc(Expr e)
    {
        e = Su.Un(e);
        if (e is not Function f || f.Params.Count != 3 || f.Body.Count != 2) return false;
        var t = f.PVars.Count > 0 ? f.PVars[0] : null;
        if (f.Body[0] is not If || f.Body[1] is not Return r || r.Exprs.Count != 2) return false;
        var a = Su.Un(r.Exprs[0]);
        if (a is not Index ix || Su.Un(ix.Obj) is not Name nm || !Su.Eq(nm.Var, t)) return false;
        return Su.Un(r.Exprs[1]) is Call c && c.Args.Count == 3;
    }

    public static bool IsUnpackValue(Expr e)
    {
        e = Su.Un(e);
        if (e is Function f) return IsUnpackFunc(f);
        if (e is Call c && c.Args.Count == 0 && Su.Un(c.Func) is Function g
            && g.Body.Count == 2 && g.Body[0] is LocalFunction lf && g.Body[1] is Return r
            && r.Exprs.Count == 1 && Su.Un(r.Exprs[0]) is Name nm
            && Su.Eq(nm.Var, Su.LFV(lf)) && IsUnpackFunc(lf.Func)) return true;
        return false;
    }

    public static (HashSet<Var> Pack, HashSet<Var> Unpack) FindHelpers(List<Stat> chunk, Occ occ)
    {
        var pack = new HashSet<Var>();
        var unpack = new HashSet<Var>();
        foreach (var st in Su.Its(chunk))
        {
            var pairs = new List<(Var?, Expr)>();
            switch (st)
            {
                case Local l:
                    for (int i = 0; i < l.Vars.Count && i < l.Exprs.Count; i++)
                        pairs.Add((l.Vars[i], l.Exprs[i]));
                    break;
                case Assign a:
                    for (int i = 0; i < a.Exprs.Count && i < a.Targets.Count; i++)
                        if (a.Targets[i] is Name nm && nm.Var is not null) pairs.Add((nm.Var, a.Exprs[i]));
                    break;
                case LocalFunction lf:
                    pairs.Add((Su.LFV(lf), lf.Func));
                    break;
            }
            foreach (var (v, e) in pairs)
            {
                if (v is null || occ.NWrites(v) != 1) continue;
                if (IsPackFunc(e)) pack.Add(v);
                else if (IsUnpackValue(e)) unpack.Add(v);
            }
        }
        return (pack, unpack);
    }

    public static bool CallOf(Expr e, HashSet<Var> vars)
    {
        e = Su.Un(e);
        return e is Call c && Su.Un(c.Func) is Name nm && nm.Var is not null && vars.Contains(nm.Var);
    }

    public static bool IsMark(Expr e) =>
        e is Call c && c.Func is Name nm && nm.Text == Mark && c.Args.Count == 1;

    public static void MarkUnpacks(List<Stat> chunk, HashSet<Var> unpack)
    {
        Sc.Map(chunk, x =>
        {
            if (x is Call c && c.Args.Count == 3 && CallOf(c, unpack))
            {
                var a0 = Su.Un(c.Args[0]);
                var a1 = Su.Un(c.Args[1]);
                var a2 = Su.Un(c.Args[2]);
                if (a0 is Index i0 && a2 is Index i2 && AstOps.NumVal(i0.Key) == 1
                    && AstOps.NumVal(a1) == 1 && AstOps.NumVal(i2.Key) == 2
                    && Su.Un(i0.Obj) is Name n0 && Su.Un(i2.Obj) is Name n2
                    && Su.Eq(n0.Var, n2.Var) && n0.Var is not null)
                    return new Call(new Name(Mark, Su.V(c.Func)), new List<Expr> { n0 });
            }
            return null;
        });
    }

    public static (bool Calls, bool Mem, HashSet<object> Names) ExprFlags(Expr e)
    {
        bool calls = false, mem = false;
        var names = new HashSet<object>();
        var stack = new Stack<Expr>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Call c && IsMark(c))
            {
                stack.Push(c.Args[0]);
                continue;
            }
            if (x is Call pc && PureCall(pc))
            {
                foreach (var a in pc.Args) stack.Push(a);
                continue;
            }
            if (x is Call or Method) calls = true;
            else if (x is Index) mem = true;
            else if (x is Name nm)
            {
                if (nm.Var is null) names.Add(("global", nm.Text));
                else names.Add(nm.Var);
            }
            else if (x is Function) continue;
            foreach (var c2 in Sc.Cx(x)) stack.Push(c2);
        }
        return (calls, mem, names);
    }

    public static List<Ev> Events(Expr e, List<Ev> o, bool cond = false)
    {
        switch (e)
        {
            case Name nm:
                o.Add(nm.Var is null ? new Ev("gread", null, cond) : new Ev("read", nm, cond));
                break;
            case Index ix:
                Events(ix.Obj, o, cond);
                Events(ix.Key, o, cond);
                o.Add(new Ev("mem", null, cond));
                break;
            case Call c:
                if (IsMark(c))
                {
                    Events(c.Args[0], o, cond);
                    break;
                }
                if (PureCall(c))
                {
                    foreach (var a in c.Args) Events(a, o, cond);
                    break;
                }
                Events(c.Func, o, cond);
                foreach (var a in c.Args) Events(a, o, cond);
                o.Add(new Ev("call", null, cond));
                break;
            case Method m:
                Events(m.Obj, o, cond);
                foreach (var a in m.Args) Events(a, o, cond);
                o.Add(new Ev("call", null, cond));
                break;
            case BinOp b:
                Events(b.Left, o, cond);
                Events(b.Right, o, cond || b.Op is "and" or "or");
                break;
            case UnOp u:
                Events(u.Operand, o, cond);
                break;
            case Paren p:
                Events(p.Expr, o, cond);
                break;
            case IfExpr ie:
                Events(ie.Conds[0], o, cond);
                if (ie.Values.Count > 0) Events(ie.Values[0], o, true);
                if (ie.Orelse is not null) Events(ie.Orelse, o, true);
                break;
            case Table t:
                foreach (var f in t.Fields)
                {
                    if (f.Kind == "expr" && f.Key is Expr k) Events(k, o, cond);
                    Events((Expr)f.Value, o, cond);
                }
                break;
        }
        return o;
    }

    public static List<Ev> StmtEvents(Stat st)
    {
        var o = new List<Ev>();
        switch (st)
        {
            case Assign a:
                foreach (var t in a.Targets)
                    if (t is Index ix)
                    {
                        Events(ix.Obj, o);
                        Events(ix.Key, o);
                    }
                foreach (var e in a.Exprs) Events(e, o);
                if (a.Targets.Any(t => t is Index)) o.Add(new Ev("call", null, false));
                break;
            case CompoundAssign ca:
                if (ca.Target is Index ci)
                {
                    Events(ci.Obj, o);
                    Events(ci.Key, o);
                    o.Add(new Ev("mem", null, false));
                }
                else Events(ca.Target, o);
                Events(ca.Expr, o);
                break;
            case If nif:
                if (nif.Tests.Count > 0) Events(nif.Tests[0], o);
                break;
            case NumFor nf:
                Events(nf.Start, o);
                Events(nf.Stop, o);
                if (nf.Step is not null) Events(nf.Step, o);
                break;
            case GenFor g:
            case Local l:
            case Return r:
                foreach (var e in Su.Tex(st)) Events(e, o);
                break;
            case CallStat cs:
                Events(cs.Call, o);
                break;
        }
        return o;
    }

    public static bool AssignedIn(Stat x, HashSet<object> names)
    {
        foreach (var v in Su.Assigned(new List<Stat> { x }, true))
            if (names.Contains(v)) return true;
        return false;
    }
}

internal sealed class MarkResolver
{
    private readonly HashSet<Var> _pack;
    public MarkResolver(HashSet<Var> pack) { _pack = pack; }

    private Expr Inner(Call m) => R(m.Args[0]);

    private Expr Single(Call m)
    {
        var a = Inner(m);
        if (Clean.CallOf(a, _pack))
        {
            var c = (Call)Su.Un(a);
            if (c.Args.Count == 0) return new Nil();
            if (c.Args.Count == 1) return Sc.ParenIfNeeded(c.Args[0]);
            var args = new List<Expr> { new Number(1) };
            args.AddRange(c.Args);
            return new Paren(new Call(new Name("select", null), args));
        }
        return Restore(m, a);
    }

    private Expr Restore(Call m, Expr a)
    {
        var h = (m.Func as Name)?.Var;
        if (h is null) throw new InvalidOperationException("unresolvable unpack");
        if (a is Name nm)
            return new Call(new Name(h.Name, h), new List<Expr>
            {
                new Index(nm, new Number(1)), new Number(1), new Index(nm, new Number(2))
            });
        throw new InvalidOperationException("unresolvable unpack");
    }

    private Expr R(Expr e)
    {
        if (Clean.IsMark(e)) return Single((Call)e);
        switch (e)
        {
            case Call c:
                c.Func = R(c.Func);
                c.Args = RL(c.Args);
                break;
            case Method m:
                m.Obj = R(m.Obj);
                m.Args = RL(m.Args);
                break;
            case Index ix:
                ix.Obj = R(ix.Obj);
                ix.Key = R(ix.Key);
                break;
            case BinOp b:
                b.Left = R(b.Left);
                b.Right = R(b.Right);
                break;
            case UnOp u:
                u.Operand = R(u.Operand);
                break;
            case Paren p:
                p.Expr = R(p.Expr);
                break;
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = R(ie.Conds[i]);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = R(ie.Values[i]);
                if (ie.Orelse is not null) ie.Orelse = R(ie.Orelse);
                break;
            case Table t:
            {
                var fields = new List<TableField>();
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var f = t.Fields[i];
                    if (i == t.Fields.Count - 1 && f.Kind == "pos" && Clean.IsMark((Expr)f.Value))
                    {
                        var a = Inner((Call)f.Value);
                        if (Clean.CallOf(a, _pack))
                        {
                            foreach (var x in ((Call)Su.Un(a)).Args) fields.Add(new TableField("pos", null, x));
                            continue;
                        }
                        fields.Add(new TableField("pos", null, Restore((Call)f.Value, a)));
                        continue;
                    }
                    fields.Add(new TableField(f.Kind,
                        f.Kind == "expr" && f.Key is Expr k ? R(k) : f.Key, R((Expr)f.Value)));
                }
                t.Fields = fields;
                break;
            }
            case Function f:
                Block(f.Body);
                break;
        }
        return e;
    }

    private List<Expr> RL(List<Expr> lst)
    {
        var o = new List<Expr>();
        for (int i = 0; i < lst.Count - 1; i++) o.Add(R(lst[i]));
        if (lst.Count > 0)
        {
            var last = lst[^1];
            if (Clean.IsMark(last))
            {
                var a = Inner((Call)last);
                if (Clean.CallOf(a, _pack)) o.AddRange(((Call)Su.Un(a)).Args);
                else o.Add(Restore((Call)last, a));
            }
            else o.Add(R(last));
        }
        return o;
    }

    public void Block(List<Stat> stats)
    {
        foreach (var st in stats.ToList())
        {
            switch (st)
            {
                case Local l:
                    l.Exprs = RL(l.Exprs);
                    break;
                case Assign a:
                    a.Targets = a.Targets.Select(R).ToList();
                    a.Exprs = RL(a.Exprs);
                    break;
                case Return r:
                    r.Exprs = RL(r.Exprs);
                    break;
                case GenFor g:
                    g.Exprs = RL(g.Exprs);
                    break;
                case CallStat cs:
                    cs.Call = (Call)R(cs.Call);
                    break;
                case CompoundAssign ca:
                    ca.Target = R(ca.Target);
                    ca.Expr = R(ca.Expr);
                    break;
                case If nif:
                    for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = R(nif.Tests[i]);
                    break;
                case While w:
                    w.Cond = R(w.Cond);
                    break;
                case Repeat rp:
                    rp.Cond = R(rp.Cond);
                    break;
                case NumFor nf:
                    nf.Start = R(nf.Start);
                    nf.Stop = R(nf.Stop);
                    if (nf.Step is not null) nf.Step = R(nf.Step);
                    break;
                case LocalFunction lf:
                    Block(lf.Func.Body);
                    break;
                case FunctionStat fs:
                    Block(fs.Func.Body);
                    break;
            }
            foreach (var b in Su.Blo(st)) Block(b);
        }
    }
}

internal sealed class Folder
{
    private readonly List<Stat> _chunk;
    private readonly Occ _occ;
    private readonly Liveness _live;
    private readonly bool _relaxed;
    private int _count;

    public Folder(List<Stat> chunk, bool relaxed = false)
    {
        _chunk = chunk;
        _occ = new Occ(chunk);
        _live = new Liveness(chunk, _occ);
        _relaxed = relaxed;
    }

    public int Run()
    {
        Block(_chunk);
        return _count;
    }

    private void Block(List<Stat> lst)
    {
        foreach (var st in lst.ToList())
        {
            foreach (var b in Su.Blo(st)) Block(b);
            foreach (var e in Su.Tex(st))
                foreach (var f in Su.Fns(e)) Block(f.Body);
        }
        int i = 0;
        while (i < lst.Count)
        {
            int n = FoldInto(lst, i);
            i = i - n + 1;
        }
    }

    private (Var, Expr)? DefInfo(Stat d)
    {
        Var? v;
        Expr? e;
        if (d is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Targets[0] is Name tn)
        {
            v = tn.Var;
            e = a.Exprs[0];
        }
        else if (d is Local l && l.Names.Count == 1 && l.Exprs.Count == 1 && !Su.HasAtt(l))
        {
            v = Su.LV(l, 0);
            e = l.Exprs[0];
        }
        else return null;
        if (v is null || v.Kind is not ("local" or "web") || _occ.Captured.Contains(v)) return null;
        return (v, e);
    }

    private bool TransparentStmt(Stat st)
    {
        List<Var?> targets;
        List<Expr> exprs;
        switch (st)
        {
            case Local l:
                if (Su.HasAtt(l) || l.Exprs.Count == 0)
                    return st is Local && l.Exprs.Count == 0 && !Su.HasAtt(l);
                targets = l.Vars.Cast<Var?>().ToList();
                exprs = l.Exprs;
                break;
            case Assign a:
                if (!a.Targets.All(t => t is Name nm && nm.Var is not null)) return false;
                targets = a.Targets.OfType<Name>().Select(t => t.Var).ToList();
                exprs = a.Exprs;
                break;
            default:
                return false;
        }
        return exprs.All(e => Clean.SafeValue(e) && Su.Un(e) is not Vararg) && !targets.Contains(null);
    }

    private bool Transparent(Stat x, (Var V, Expr E) di)
    {
        if (Clean.Ment(new List<Stat> { x }, di.V)) return false;
        var (calls, mem, names) = Clean.ExprFlags(di.E);
        if (_relaxed && Clean.SafeValue(di.E))
        {
            if (Clean.AssignedIn(x, names)) return false;
            if (names.OfType<Var>().Any(_occ.Captured.Contains) && Sc.HasCall(new List<Stat> { x }))
                return false;
            return true;
        }
        if (!TransparentStmt(x)) return false;
        var targets = x is Local xl ? xl.Vars.Cast<Var?>().ToList()
            : x is Assign xa ? xa.Targets.OfType<Name>().Select(t => t.Var).ToList() : new List<Var?>();
        if (targets.Any(t => t is not null && names.Contains(t))) return false;
        if (calls)
        {
            if (targets.Any(t => t is not null && _occ.Captured.Contains(t))) return false;
            foreach (var e in Su.Tex(x))
                if (Clean.ExprFlags(e).Names.OfType<Var>().Any(_occ.Captured.Contains)) return false;
        }
        return true;
    }

    private bool SingleUse(List<Stat> lst, int j, int i, Var v)
    {
        for (int k = j + 1; k < i; k++)
            if (Clean.Ment(new List<Stat> { lst[k] }, v)) return false;
        if (Clean.HasEscape(lst.GetRange(j + 1, i - j - 1))) return false;
        var s = lst[i];
        if (Clean.CountReadsIn(new List<Stat> { s }, v) != 1) return false;
        foreach (var b in Su.Blo(s))
            if (_live.BlockIn(b).Contains(v)) return false;
        if (Clean.Defines(s, v)) return true;
        return !_live.After(s).Contains(v);
    }

    private int FoldInto(List<Stat> lst, int i)
    {
        var s = lst[i];
        if (s is not (Assign or Local or Return or CallStat or If or NumFor or GenFor or CompoundAssign))
            return 0;
        var cands = new List<(int J, Var V, Expr E)>();
        var skipped = new List<Stat>();
        int j = i - 1;
        while (j >= 0 && skipped.Count <= 8)
        {
            var st = lst[j];
            var di = DefInfo(st);
            if (di is not null && SingleUse(lst, j, i, di.Value.Item1)
                && skipped.All(x => Transparent(x, (di.Value.Item1, di.Value.Item2))))
            {
                cands.Insert(0, (j, di.Value.Item1, di.Value.Item2));
                j--;
                continue;
            }
            if (_relaxed || TransparentStmt(st))
            {
                skipped.Add(st);
                j--;
                continue;
            }
            break;
        }
        if (cands.Count == 0) return 0;
        var evs = Clean.StmtEvents(s);
        var cvars = cands.Select(c => c.V).ToHashSet();
        var pos = new Dictionary<Var, int>();
        for (int k = 0; k < evs.Count; k++)
        {
            var ev = evs[k];
            if (ev.Kind == "read" && (ev.Who as Name)?.Var is Var v && cvars.Contains(v))
            {
                if (pos.ContainsKey(v)) return 0;
                pos[v] = k;
            }
        }
        List<(int J, Var V, Expr E)>? best = null;
        for (int start = 0; start < cands.Count; start++)
        {
            var sub = cands.Skip(start).ToList();
            bool ok = true;
            int last = -1;
            foreach (var (j2, v, e) in sub)
            {
                if (!pos.TryGetValue(v, out int p) || p < last)
                {
                    ok = false;
                    break;
                }
                last = p;
                var (calls, mem, names) = Clean.ExprFlags(e);
                if (evs[p].Cond && !Clean.SafeValue(e))
                {
                    ok = false;
                    break;
                }
                bool greads = names.Any(n => n is ValueTuple<string, string>);
                if (greads && !calls && !mem && evs.Take(p).Any(x => x.Kind == "call"))
                {
                    ok = false;
                    break;
                }
                if (calls || mem)
                {
                    foreach (var ev in evs.Take(p))
                        if (ev.Kind == "call" || (ev.Kind == "mem" && (calls || _relaxed)))
                        {
                            ok = false;
                            break;
                        }
                    if (!ok) break;
                }
            }
            if (ok)
            {
                best = sub;
                break;
            }
        }
        if (best is null) return 0;
        var repl = new Dictionary<Var, Expr>();
        foreach (var c in best) repl[c.V] = c.E;
        Expr? Fn(Expr x)
        {
            if (x is Name nm && nm.Var is not null && repl.TryGetValue(nm.Var, out var e))
            {
                repl.Remove(nm.Var);
                return Sc.ParenIfNeeded(e);
            }
            return null;
        }
        Su.RwTop(s, Fn);
        if (repl.Count > 0) throw new InvalidOperationException("fold lost a use");
        var drop = new List<int>();
        foreach (var (j2, v, _) in best)
        {
            var d = lst[j2];
            if (d is Local dl && _occ.NWrites(v) > 1) dl.Exprs = new List<Expr>();
            else drop.Add(j2);
            _occ.Reads[v] = Math.Max(0, _occ.Reads.GetValueOrDefault(v) - 1);
        }
        for (int k = drop.Count - 1; k >= 0; k--) lst.RemoveAt(drop[k]);
        _count += best.Count;
        return drop.Count;
    }

    internal bool SingleUseIn(List<Stat> lst, int j, int i, Var v) => SingleUse(lst, j, i, v);
    internal (Var, Expr)? DefIn(Stat d) => DefInfo(d);
    internal Occ OccRef => _occ;
}

internal sealed class Liveness
{
    private readonly Occ _occ;
    private readonly Dictionary<Stat, HashSet<Var>> _after = new();
    private readonly Dictionary<List<Stat>, HashSet<Var>> _bin = new();
    private Function? _cur;

    public Liveness(List<Stat> chunk, Occ occ)
    {
        _occ = occ;
        Func(chunk, null);
    }

    public VSet After(Stat st) => new(_after.GetValueOrDefault(st));
    public VSet BlockIn(List<Stat> b) => new(_bin.GetValueOrDefault(b));

    private void Func(List<Stat> body, Function? f)
    {
        var saved = _cur;
        _cur = f;
        Block(body, new HashSet<Var>(), null);
        _cur = saved;
    }

    private bool Tracked(Var v) => Su.Ref(v.Func, _cur) && !_occ.Captured.Contains(v);

    private HashSet<Var> Uses(List<Expr> exprs)
    {
        var o = new HashSet<Var>();
        var stack = new Stack<Expr>();
        foreach (var e in exprs) stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Name nm)
            {
                if (nm.Var is not null && Tracked(nm.Var)) o.Add(nm.Var);
                continue;
            }
            if (x is Function f)
            {
                Func(f.Body, f);
                continue;
            }
            foreach (var c in Sc.Cx(x)) stack.Push(c);
        }
        return o;
    }

    private HashSet<Var> Block(List<Stat> stats, HashSet<Var> live, (HashSet<Var> B, HashSet<Var> C)? ctx)
    {
        for (int i = stats.Count - 1; i >= 0; i--)
        {
            var st = stats[i];
            _after[st] = live;
            live = Stmt(st, live, ctx);
        }
        _bin[stats] = live;
        return live;
    }

    private HashSet<Var> Stmt(Stat st, HashSet<Var> live, (HashSet<Var> B, HashSet<Var> C)? ctx)
    {
        switch (st)
        {
            case Return r:
                return Uses(r.Exprs);
            case Break:
                return ctx is null ? new HashSet<Var>() : ctx.Value.B;
            case Continue:
                return ctx is null ? new HashSet<Var>() : ctx.Value.C;
            case Local l:
            {
                var u = Uses(l.Exprs);
                var o = Sc.Minus(live, l.Vars.ToHashSet());
                o.UnionWith(u);
                return o;
            }
            case Assign a:
            {
                var u = Uses(a.Exprs);
                var kill = new HashSet<Var>();
                foreach (var t in a.Targets)
                {
                    if (t is Name nm)
                    {
                        if (nm.Var is not null) kill.Add(nm.Var);
                    }
                    else u.UnionWith(Uses(new List<Expr> { t }));
                }
                var o = Sc.Minus(live, kill);
                o.UnionWith(u);
                return o;
            }
            case CompoundAssign ca:
                return Sc.Union(live, Uses(new List<Expr> { ca.Target, ca.Expr }));
            case CallStat cs:
                return Sc.Union(live, Uses(new List<Expr> { cs.Call }));
            case LocalFunction lf:
                Func(lf.Func.Body, lf.Func);
                return Sc.Minus(live, new HashSet<Var> { Su.LFV(lf)! });
            case FunctionStat fs:
                Func(fs.Func.Body, fs.Func);
                if (fs.Target is Name ftn && ftn.Var is not null)
                    return Sc.Minus(live, new HashSet<Var> { ftn.Var });
                return Sc.Union(live, Uses(new List<Expr> { fs.Target }));
            case Do d:
                return Block(d.Body, live, ctx);
            case If nif:
            {
                var res = nif.Orelse is null ? live : Block(nif.Orelse, live, ctx);
                for (int i = nif.Blocks.Count - 1; i >= 0; i--)
                {
                    var u = i < nif.Tests.Count ? Uses(new List<Expr> { nif.Tests[i] }) : new HashSet<Var>();
                    res = Sc.Union(Sc.Union(u, Block(nif.Blocks[i], live, ctx)), res);
                }
                return res;
            }
            case While w:
            {
                var head = Sc.Union(live, Uses(new List<Expr> { w.Cond }));
                while (true)
                {
                    var bi = Block(w.Body, head, (live, head));
                    var nh = Sc.Union(Sc.Union(live, Uses(new List<Expr> { w.Cond })), bi);
                    if (Sc.SetEq(nh, head)) return head;
                    head = nh;
                }
            }
            case Repeat rp:
            {
                var start = new HashSet<Var>();
                while (true)
                {
                    var condLive = Sc.Union(Sc.Union(live, Uses(new List<Expr> { rp.Cond })), start);
                    var bi = Block(rp.Body, condLive, (live, condLive));
                    if (Sc.SetEq(bi, start)) return bi;
                    start = bi;
                }
            }
            case NumFor nf:
            case GenFor gf:
            {
                var loopVars = st is NumFor n ? new HashSet<Var> { Su.NFV(n)! }
                    : new HashSet<Var>(((GenFor)st).Vars.Where(v => v is not null));
                var head = new HashSet<Var>(live);
                while (true)
                {
                    var b = st is NumFor nn ? nn.Body : ((GenFor)st).Body;
                    var bi = Block(b, head, (live, head));
                    var nh = Sc.Union(live, Sc.Minus(bi, loopVars));
                    if (Sc.SetEq(nh, head)) break;
                    head = nh;
                }
                var exprs = st is NumFor n2
                    ? new List<Expr> { n2.Start, n2.Stop }.Concat(n2.Step is null ? Array.Empty<Expr>() : new[] { n2.Step }).ToList()
                    : ((GenFor)st).Exprs;
                return Sc.Union(head, Uses(exprs));
            }
            default:
                return new HashSet<Var>(live);
        }
    }
}

public static partial class SrcClean
{
    private static object? Eff(Expr e) => Clean.Effect(e);

    private static HashSet<Var> EnvScan(List<Stat> chunk)
    {
        var writes = new Dictionary<Var, int>();
        var values = new Dictionary<Var, Expr?>();
        void Pair(Var? v, Expr? e)
        {
            if (v is null) return;
            writes[v] = writes.GetValueOrDefault(v) + 1;
            values[v] = e;
        }
        foreach (var st in Su.Its(chunk))
        {
            switch (st)
            {
                case Local l:
                    for (int i = 0; i < l.Vars.Count && i < l.Exprs.Count; i++)
                        Pair(l.Vars[i], l.Exprs[i]);
                    break;
                case Assign a:
                    for (int i = 0; i < a.Targets.Count && i < a.Exprs.Count; i++)
                        if (a.Targets[i] is Name nm && nm.Var is not null) Pair(nm.Var, a.Exprs[i]);
                    break;
                case LocalFunction lf:
                    Pair(Su.LFV(lf), lf.Func);
                    break;
            }
        }
        var o = new HashSet<Var>();
        foreach (var (v, n) in writes)
        {
            if (n != 1 || !values.TryGetValue(v, out var e) || e is null) continue;
            if (Su.Un(e) is Call c && c.Func is Name nm && nm.Var is null && nm.Text == "getfenv" && c.Args.Count == 0)
                o.Add(v);
        }
        return o;
    }

    private static void RefreshAliases(List<Stat> ast)
    {
        var al = Cff.FindAliases(ast).Aliases;
        Clean.Aliases.Clear();
        foreach (var (v, p) in al) Clean.Aliases[v] = p;
        Clean.EnvVars.UnionWith(EnvScan(ast));
    }

    private static void FixOwners(List<Stat> stats, Function? fn = null)
    {
        foreach (var st in stats)
        {
            switch (st)
            {
                case Local l:
                    foreach (var v in l.Vars) if (v is not null) v.Func = fn;
                    break;
                case LocalFunction lf:
                    if (Su.LFV(lf) is Var a) a.Func = fn;
                    break;
                case NumFor nf:
                    if (Su.NFV(nf) is Var b) b.Func = fn;
                    break;
                case GenFor g:
                    foreach (var v in g.Vars) if (v is not null) v.Func = fn;
                    break;
            }
            foreach (var e in Su.Tex(st))
                foreach (var f in Su.Fns(e))
                {
                    for (int i = 0; i < f.PVars.Count; i++) if (f.PVars[i] is not null) f.PVars[i].Func = f;
                    FixOwners(f.Body, f);
                }
            foreach (var b in Su.Blo(st)) FixOwners(b, fn);
        }
    }

    private static int RemoveDead(List<Stat> chunk)
    {
        var occ = new Occ(chunk);
        int changed = 0;

        bool Dead(Var? v) => v is not null && occ.NReads(v) == 0;

        void Fix(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Fix(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Fix(f.Body);
            }
            var o = new List<Stat>();
            foreach (var st in lst)
            {
                if (st is Local l && !Su.HasAtt(l) && l.Vars.Any(Dead))
                {
                    if (l.Exprs.Count == 0)
                    {
                        var keep = l.Vars.Where(v => !Dead(v) || occ.NWrites(v) > 0).ToList();
                        if (keep.Count != l.Vars.Count)
                        {
                            changed++;
                            if (keep.Count > 0)
                            {
                                Su.DropNames(l, l.Vars.Where(v => !keep.Contains(v)).ToHashSet());
                                o.Add(l);
                            }
                            continue;
                        }
                    }
                    else if (l.Exprs.Count == l.Vars.Count && !l.Vars.Where(Dead).Any(v => occ.NWrites(v) > 1))
                    {
                        var keep = new List<Var>();
                        var keepE = new List<Expr>();
                        var effects = new List<Stat>();
                        bool bad = false;
                        for (int k = 0; k < l.Vars.Count; k++)
                        {
                            var v = l.Vars[k];
                            if (!Dead(v)) { keep.Add(v); keepE.Add(l.Exprs[k]); continue; }
                            var eff = Eff(l.Exprs[k]);
                            if (eff is bool) { bad = true; break; }
                            if (eff is Stat es) effects.Add(es);
                        }
                        if (!bad && keep.Count != l.Vars.Count && (effects.Count == 0 || keep.Count == 0))
                        {
                            changed++;
                            o.AddRange(effects);
                            if (keep.Count > 0)
                            {
                                l.Vars = keep;
                                l.Names = keep.Select(v => v.Name).ToList();
                                l.Exprs = keepE;
                                o.Add(l);
                            }
                            continue;
                        }
                    }
                    else if (l.Exprs.Count == 1 && l.Vars.Count > 1 && l.Vars.All(Dead)
                             && !l.Vars.Any(v => occ.NWrites(v) > 1))
                    {
                        var eff = Eff(l.Exprs[0]);
                        if (!(eff is bool))
                        {
                            changed++;
                            if (eff is Stat es) o.Add(es);
                            continue;
                        }
                    }
                }
                else if (st is Assign a && a.Targets.Any(t => t is Name nm && Dead(nm.Var)))
                {
                    if (a.Targets.Count == a.Exprs.Count)
                    {
                        var keepT = new List<Expr>();
                        var keepE = new List<Expr>();
                        var effects = new List<Stat>();
                        bool bad = false;
                        for (int k = 0; k < a.Targets.Count; k++)
                        {
                            if (!(a.Targets[k] is Name nm && Dead(nm.Var)))
                            {
                                keepT.Add(a.Targets[k]);
                                keepE.Add(a.Exprs[k]);
                                continue;
                            }
                            var eff = Eff(a.Exprs[k]);
                            if (eff is bool) { bad = true; break; }
                            if (eff is Stat es) effects.Add(es);
                        }
                        if (!bad && keepT.Count != a.Targets.Count && (effects.Count == 0 || keepT.Count == 0))
                        {
                            changed++;
                            o.AddRange(effects);
                            if (keepT.Count > 0)
                            {
                                a.Targets = keepT;
                                a.Exprs = keepE;
                                o.Add(a);
                            }
                            continue;
                        }
                    }
                    else if (a.Exprs.Count == 1 && a.Targets.All(t => t is Name nm && Dead(nm.Var)))
                    {
                        var eff = Eff(a.Exprs[0]);
                        if (!(eff is bool))
                        {
                            changed++;
                            if (eff is Stat es) o.Add(es);
                            continue;
                        }
                    }
                }
                else if (st is LocalFunction lf && Dead(Su.LFV(lf)))
                {
                    changed++;
                    continue;
                }
                if (st is Assign ax && ax.Exprs.Count < ax.Targets.Count)
                {
                    while (ax.Targets.Count > Math.Max(1, ax.Exprs.Count)
                           && ax.Targets[^1] is Name last && Dead(last.Var))
                    {
                        ax.Targets.RemoveAt(ax.Targets.Count - 1);
                        changed++;
                    }
                }
                o.Add(st);
            }
            lst.Clear();
            lst.AddRange(o);
        }

        Fix(chunk);
        return changed;
    }

    private static int RemoveOverwritten(List<Stat> chunk)
    {
        var occ = new Occ(chunk);
        int removed = 0;

        void Fix(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Fix(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Fix(f.Body);
            }
            int i = 0;
            while (i < lst.Count)
            {
                var st = lst[i];
                if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Targets[0] is Name tn)
                {
                    var v = tn.Var;
                    if (v is not null && !occ.Captured.Contains(v))
                    {
                        int k = i + 1;
                        while (k < lst.Count)
                        {
                            var s2 = lst[k];
                            if (Clean.Ment(new List<Stat> { s2 }, v) || s2 is Break or Continue or Return
                                || Clean.HasEscape(new List<Stat> { s2 })) break;
                            k++;
                        }
                        if (k < lst.Count && lst[k] is Assign s3)
                        {
                            if (Clean.Defines(s3, v) && Clean.CountReadsIn(new List<Stat> { s3 }, v) == 0
                                && s3.Targets.Count == 1)
                            {
                                var eff = Eff(a.Exprs[0]);
                                if (eff is null)
                                {
                                    lst.RemoveAt(i);
                                    removed++;
                                    continue;
                                }
                                if (eff is Stat es)
                                {
                                    lst[i] = es;
                                    removed++;
                                }
                            }
                        }
                    }
                }
                i++;
            }
        }

        Fix(chunk);
        return removed;
    }

    private static int SinkDeclarations(List<Stat> chunk)
    {
        var occ = new Occ(chunk);
        int changed = 0;

        void Fix(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Fix(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Fix(f.Body);
            }
            List<HashSet<Var>>? ment = null;
            int i = 0;
            while (i < lst.Count)
            {
                var st = lst[i];
                if (st is Local l && (l.Exprs.Count == 0 || l.Exprs.All(x => x is Nil)) && !Su.HasAtt(l))
                {
                    ment ??= lst.Select(x => Su.MentionedSet(x, true)).ToList();
                    var keep = new List<Var>();
                    foreach (var v in l.Vars)
                    {
                        bool moved = false;
                        int k = i + 1;
                        while (k < lst.Count && !ment[k].Contains(v)) k++;
                        if (k < lst.Count && lst[k] is Assign a && a.Targets.Count == 1
                            && a.Targets[0] is Name at && Su.Eq(at.Var, v)
                            && Clean.CountReadsIn(new List<Stat> { a }, v) == 0
                            && !(occ.Captured.Contains(v) && a.Exprs.Any(e => Su.Fns(e).Count > 0)))
                        {
                            lst[k] = new Local(new List<string> { at.Text }, new List<Expr>(a.Exprs),
                                new List<string?>(), new List<Var> { v });
                            moved = true;
                        }
                        if (!moved) keep.Add(v);
                    }
                    if (keep.Count != l.Vars.Count)
                    {
                        changed++;
                        if (keep.Count == 0)
                        {
                            lst.RemoveAt(i);
                            ment.RemoveAt(i);
                            continue;
                        }
                        l.Vars = keep;
                        l.Names = keep.Select(v => v.Name).ToList();
                        l.Exprs = new List<Expr>();
                    }
                }
                i++;
            }
        }

        Fix(chunk);
        return changed;
    }

    private static int RemoveDeadStoresLive(List<Stat> chunk)
    {
        var occ = new Occ(chunk);
        var live = new Liveness(chunk, occ);
        int n = 0;

        void Fix(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Fix(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Fix(f.Body);
            }
            int i = 0;
            while (i < lst.Count)
            {
                var st = lst[i];
                if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Targets[0] is Name tn)
                {
                    var v = tn.Var;
                    if (v is not null && !occ.Captured.Contains(v) && !live.After(st).Contains(v))
                    {
                        var eff = Eff(a.Exprs[0]);
                        if (eff is null)
                        {
                            lst.RemoveAt(i);
                            n++;
                            continue;
                        }
                        if (eff is Stat es)
                        {
                            lst[i] = es;
                            n++;
                        }
                    }
                }
                else if (st is Local l && l.Names.Count == 1 && l.Exprs.Count == 1 && !Su.HasAtt(l))
                {
                    var v = Su.LV(l, 0);
                    if (v is not null && !occ.Captured.Contains(v) && !live.After(st).Contains(v))
                    {
                        var eff = Eff(l.Exprs[0]);
                        if (!(eff is bool))
                        {
                            n++;
                            if (occ.NWrites(v) > 1)
                            {
                                l.Exprs = new List<Expr>();
                                if (eff is Stat es) lst.Insert(i + 1, es);
                            }
                            else
                            {
                                if (eff is null)
                                {
                                    lst.RemoveAt(i);
                                    continue;
                                }
                                lst[i] = (Stat)eff;
                            }
                        }
                    }
                }
                i++;
            }
        }

        Fix(chunk);
        return n;
    }

    private static bool? Truth(Expr e)
    {
        e = Su.Un(e);
        switch (e)
        {
            case Number or String or TrueE or Function or Table:
                return true;
            case Nil or FalseE:
                return false;
            case UnOp u when u.Op == "not":
            {
                var r = Truth(u.Operand);
                return r is null ? null : !r;
            }
            case UnOp u when u.Op == "-" && Su.Un(u.Operand) is Number:
                return true;
            default:
                return null;
        }
    }

    private static Expr Neg(Expr c)
    {
        if (c is UnOp u && u.Op == "not") return u.Operand;
        if (c is Paren p) return Neg(p.Expr);
        if (c is BinOp b)
        {
            if (b.Op == "==") return new BinOp("~=", b.Left, b.Right);
            if (b.Op == "~=") return new BinOp("==", b.Left, b.Right);
            if (b.Op == "and") return new BinOp("or", Neg(b.Left), Neg(b.Right));
            if (b.Op == "or") return new BinOp("and", Neg(b.Left), Neg(b.Right));
        }
        if (c is TrueE) return new FalseE();
        if (c is FalseE or Nil) return new TrueE();
        return new UnOp("not", c);
    }

    private static Expr SimplifyCond(Expr c)
    {
        var c0 = c;
        c = Su.Un(c);
        if (c is UnOp u && u.Op == "not")
        {
            var inner = Su.Un(u.Operand);
            if (inner is UnOp iu && iu.Op == "not") return SimplifyCond(iu.Operand);
            return c0;
        }
        if (c is BinOp b && b.Op == "and") return new BinOp("and", b.Left, SimplifyCond(b.Right));
        return c0;
    }

    private static bool HasLocals(List<Stat> stats) => stats.Any(x => x is Local or LocalFunction);

    private static bool HasEffectCond(Expr c)
    {
        var f = Clean.ExprFlags(c);
        return f.Calls || f.Mem;
    }

    private static int SimplifyIfs(List<Stat> stats)
    {
        int changed = 0;
        var o = new List<Stat>();

        void Walk(List<Stat> lst, List<Stat> dst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st))
                {
                    var tmp = new List<Stat>();
                    Walk(b, tmp);
                    b.Clear();
                    b.AddRange(tmp);
                }
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e))
                    {
                        var tmp = new List<Stat>();
                        Walk(f.Body, tmp);
                        f.Body.Clear();
                        f.Body.AddRange(tmp);
                    }
                if (st is If nif)
                {
                    var clauses = new List<(Expr C, List<Stat> B)>();
                    var else_ = nif.Orelse;
                    foreach (var (c, b) in nif.Tests.Zip(nif.Blocks))
                    {
                        var tv = Truth(c);
                        if (tv is false)
                        {
                            changed++;
                            continue;
                        }
                        if (tv is true)
                        {
                            else_ = b;
                            changed++;
                            break;
                        }
                        var c2 = SimplifyCond(c);
                        if (!ReferenceEquals(c2, c)) changed++;
                        clauses.Add((c2, b));
                    }
                    if (clauses.Count == 0)
                    {
                        if (else_ is not null)
                        {
                            if (HasLocals(else_)) dst.Add(new Do(else_));
                            else dst.AddRange(else_);
                        }
                        continue;
                    }
                    nif.Tests = clauses.Select(x => x.C).ToList();
                    nif.Blocks = clauses.Select(x => x.B).ToList();
                    nif.Orelse = else_?.Count > 0 ? else_ : null;
                    if (nif.Tests.Count == 1 && nif.Blocks[0].Count == 0 && nif.Orelse is not null)
                    {
                        nif.Tests = new List<Expr> { SimplifyCond(Neg(nif.Tests[0])) };
                        nif.Blocks = new List<List<Stat>> { nif.Orelse };
                        nif.Orelse = null;
                        changed++;
                    }
                    if (nif.Orelse is not null && nif.Orelse.Count == 1 && nif.Orelse[0] is If inner)
                    {
                        nif.Tests.AddRange(inner.Tests);
                        nif.Blocks.AddRange(inner.Blocks);
                        nif.Orelse = inner.Orelse;
                        changed++;
                    }
                    if (Clean.LaddersOk && nif.Orelse is not null
                        && !(nif.Orelse.Count == 1 && nif.Orelse[0] is If))
                    {
                        int last = nif.Tests.Count - 1;
                        var b0 = nif.Blocks[last];
                        if (b0.Count == 1 && b0[0] is If nested)
                        {
                            var c = nif.Tests[last];
                            nif.Tests.RemoveAt(last);
                            nif.Blocks.RemoveAt(last);
                            nif.Tests.Add(SimplifyCond(Neg(c)));
                            nif.Blocks.Add(nif.Orelse);
                            nif.Tests.AddRange(nested.Tests);
                            nif.Blocks.AddRange(nested.Blocks);
                            nif.Orelse = nested.Orelse;
                            changed++;
                        }
                    }
                    if (Clean.LaddersOk && nif.Tests.Count == 1 && nif.Orelse is not null
                        && nif.Orelse.Count == 1 && nif.Orelse[0] is Return or Break or Continue
                        && nif.Blocks[0].Count > 0)
                    {
                        dst.Add(new If(new List<Expr> { SimplifyCond(Neg(nif.Tests[0])) },
                            new List<List<Stat>> { nif.Orelse }, null));
                        dst.AddRange(nif.Blocks[0]);
                        changed++;
                        continue;
                    }
                    dst.Add(nif);
                    continue;
                }
                if (st is While w && Truth(w.Cond) is false)
                {
                    changed++;
                    continue;
                }
                if (st is Do d && d.Body.Count == 0)
                {
                    changed++;
                    continue;
                }
                dst.Add(st);
            }
        }

        Walk(stats, o);
        stats.Clear();
        stats.AddRange(o);
        return changed;
    }

    private static int EnvGlobals(List<Stat> chunk)
    {
        int n = 0;
        Sc.Map(chunk, x =>
        {
            if (x is Index ix && ix.Key is String ks && Su.Un(ix.Obj) is Name nm
                && nm.Var is not null && Clean.EnvVars.Contains(nm.Var) && Sc.IsIdent(ks.Value))
            {
                n++;
                return new Name(ks.Value, null);
            }
            return null;
        });
        return n;
    }

    private static bool SameExpr(Expr a, Expr b)
    {
        if (a is Paren pa)
            return SameExpr(pa.Expr, b is Paren pb ? pb.Expr : b);
        if (b is Paren pb2) return SameExpr(a, pb2.Expr);
        if (a.GetType() != b.GetType()) return false;
        switch (a)
        {
            case Name na:
                return Su.Eq(na.Var, ((Name)b).Var) && (na.Var is not null || na.Text == ((Name)b).Text);
            case Number nra:
                return Equals(nra.Value, ((Number)b).Value);
            case String sa:
                return sa.Value == ((String)b).Value;
            case Nil or TrueE or FalseE or Vararg:
                return true;
            case Index ia:
                return SameExpr(ia.Obj, ((Index)b).Obj) && SameExpr(ia.Key, ((Index)b).Key);
            case Call ca:
            {
                var cb = (Call)b;
                return SameExpr(ca.Func, cb.Func) && ca.Args.Count == cb.Args.Count
                    && ca.Args.Zip(cb.Args).All(p => SameExpr(p.First, p.Second));
            }
            case Method ma:
            {
                var mb = (Method)b;
                return ma.Name == mb.Name && SameExpr(ma.Obj, mb.Obj) && ma.Args.Count == mb.Args.Count
                    && ma.Args.Zip(mb.Args).All(p => SameExpr(p.First, p.Second));
            }
            case BinOp ba:
                return ba.Op == ((BinOp)b).Op && SameExpr(ba.Left, ((BinOp)b).Left)
                    && SameExpr(ba.Right, ((BinOp)b).Right);
            case UnOp ua:
                return ua.Op == ((UnOp)b).Op && SameExpr(ua.Operand, ((UnOp)b).Operand);
            case Table ta:
            {
                var tb = (Table)b;
                if (ta.Fields.Count != tb.Fields.Count) return false;
                for (int i = 0; i < ta.Fields.Count; i++)
                {
                    var x = ta.Fields[i];
                    var y = tb.Fields[i];
                    if (x.Kind != y.Kind) return false;
                    if (x.Kind == "expr" && !SameExpr((Expr)x.Key!, (Expr)y.Key!)) return false;
                    if (x.Kind == "name" && !Equals(x.Key, y.Key)) return false;
                    if (!SameExpr((Expr)x.Value, (Expr)y.Value)) return false;
                }
                return true;
            }
            case IfExpr ia:
            {
                var ib = (IfExpr)b;
                return SameExpr(ia.Conds[0], ib.Conds[0]) && SameExpr(ia.Values[0], ib.Values[0])
                    && (ia.Orelse is null || ib.Orelse is null
                        ? ia.Orelse is null && ib.Orelse is null
                        : SameExpr(ia.Orelse, ib.Orelse));
            }
            case Function:
                return ReferenceEquals(a, b);
            default:
                return false;
        }
    }

    private static void MethodCalls(List<Stat> chunk)
    {
        var stmtCalls = new HashSet<Call>(ReferenceEqualityComparer.Instance);
        foreach (var st in Su.Its(chunk))
            if (st is CallStat cs) stmtCalls.Add(cs.Call);
        Sc.Map(chunk, x =>
        {
            if (x is Call c && c.Func is Index ix && ix.Key is String ks && c.Args.Count > 0
                && Sc.IsIdent(ks.Value) && SameExpr(ix.Obj, c.Args[0]))
            {
                var m = new Method(ix.Obj, ks.Value, c.Args.Skip(1).ToList());
                return stmtCalls.Contains(c) ? new Call(m, new List<Expr>()) : m;
            }
            return null;
        });
    }

    private static int InlineMainIife(List<Stat> stats)
    {
        int changed = 0;
        while (stats.Count > 0 && stats[^1] is Return r && r.Exprs.Count == 1)
        {
            var c = Su.Un(r.Exprs[0]);
            if (c is not Call call || call.Args.Count != 1 || call.Args[0] is not Vararg) break;
            var f = Su.Un(call.Func);
            if (f is not Function fn || fn.Params.Count > 0 || !fn.IsVararg) break;
            Pools.Rehome(fn.Body, fn, null!);
            stats.RemoveAt(stats.Count - 1);
            stats.AddRange(fn.Body);
            changed++;
        }
        return changed;
    }

    private static (Var?, Expr?) SingleDef(Stat st)
    {
        if (st is Local l && l.Vars.Count == 1 && l.Exprs.Count == 1 && !Su.HasAtt(l))
            return (Su.LV(l, 0), l.Exprs[0]);
        if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Targets[0] is Name nm)
            return (nm.Var, a.Exprs[0]);
        return (null, null);
    }

    private static int RecoverAndor(List<Stat> stats)
    {
        int n = 0;

        void Walk(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Walk(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Walk(f.Body);
            }
            int i = 0;
            while (i + 1 < lst.Count)
            {
                var (v, a) = SingleDef(lst[i]);
                var nx = lst[i + 1];
                if (v is not null && nx is If nif && nif.Tests.Count == 1 && nif.Orelse is null)
                {
                    var c = Su.Un(nif.Tests[0]);
                    string op = "and";
                    if (c is UnOp u && u.Op == "not")
                    {
                        c = Su.Un(u.Operand);
                        op = "or";
                    }
                    var b = nif.Blocks[0];
                    if (c is Name cn && Su.Eq(cn.Var, v) && b.Count == 1)
                    {
                        var (w, e2) = SingleDef(b[0]);
                        if (Su.Eq(w, v) && b[0] is Assign
                            && !Clean.Ment(new List<Stat> { new Return(new List<Expr> { e2! }) }, v))
                        {
                            var val = new BinOp(op, Sc.ParenIfNeeded(a!), Sc.ParenIfNeeded(e2!));
                            if (lst[i] is Local dl) dl.Exprs = new List<Expr> { val };
                            else ((Assign)lst[i]).Exprs = new List<Expr> { val };
                            lst.RemoveAt(i + 1);
                            n++;
                            continue;
                        }
                    }
                }
                i++;
            }
        }

        Walk(stats);
        return n;
    }

    private static bool FreshSinceDecl(List<Stat> prev, Var v)
    {
        for (int k = prev.Count - 1; k >= 0; k--)
        {
            var st = prev[k];
            if (st is Local l && l.Vars.Contains(v))
                return !l.Exprs.Any(e => Clean.Ment(new List<Stat> { new Return(new List<Expr> { e }) }, v));
            if (Clean.Ment(new List<Stat> { st }, v)) return false;
        }
        return false;
    }

    private static int SplitDeclarations(List<Stat> stats, Occ occ)
    {
        int n = 0;
        var o = new List<Stat>();

        void Walk(List<Stat> lst, List<Stat> dst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st))
                {
                    var tmp = new List<Stat>();
                    Walk(b, tmp);
                    b.Clear();
                    b.AddRange(tmp);
                }
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e))
                    {
                        var tmp = new List<Stat>();
                        Walk(f.Body, tmp);
                        f.Body.Clear();
                        f.Body.AddRange(tmp);
                    }
                if (st is Local l && l.Vars.Count > 1 && l.Exprs.Count > 0 && !Su.HasAtt(l))
                {
                    var names = l.Vars.ToList();
                    var exprs = l.Exprs;
                    int m = exprs.Count;
                    if (m > names.Count) { dst.Add(st); continue; }
                    for (int k = 0; k < m - 1; k++) dst.Add(Su.MkLocal(names[k], new List<Expr> { exprs[k] }));
                    var last = exprs[^1];
                    var rest = names.GetRange(m - 1, names.Count - m + 1);
                    if (rest.Count > 1 && Su.Un(last) is not (Call or Method or Vararg))
                    {
                        dst.Add(Su.MkLocal(rest[0], new List<Expr> { last }));
                        dst.Add(Su.MkLocal(rest.Skip(1).ToList()));
                    }
                    else dst.Add(Su.MkLocal(rest, new List<Expr> { last }));
                    n++;
                    continue;
                }
                if (st is Assign a && a.Targets.Count > 1 && a.Targets.Count == a.Exprs.Count
                    && a.Targets.All(t => t is Name nm && nm.Var is not null))
                {
                    var tv = a.Targets.OfType<Name>().Select(t => t.Var!).ToHashSet();
                    if (tv.Count == a.Targets.Count)
                    {
                        bool ok = !a.Exprs.Any(e => Su.Nod(new List<Stat> { new Return(new List<Expr> { e }) })
                            .Any(x => x is Name nm2 && nm2.Var is not null && tv.Contains(nm2.Var)));
                        if (ok && a.Targets.OfType<Name>().Any(t => t.Var is not null && occ.Captured.Contains(t.Var))
                            && a.Exprs.Any(e => Clean.ExprFlags(e).Calls))
                            ok = a.Targets.OfType<Name>().All(t => t.Var is null || !occ.Captured.Contains(t.Var) || FreshSinceDecl(dst, t.Var));
                        if (ok)
                        {
                            for (int k = 0; k < a.Targets.Count; k++)
                                dst.Add(new Assign(new List<Expr> { a.Targets[k] }, new List<Expr> { a.Exprs[k] }));
                            n++;
                            continue;
                        }
                    }
                }
                dst.Add(st);
            }
        }

        Walk(stats, o);
        stats.Clear();
        stats.AddRange(o);
        return n;
    }

    private static int MergeDeclarations(List<Stat> stats)
    {
        void Walk(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Walk(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Walk(f.Body);
            }
            var o = new List<Stat>();
            foreach (var st in lst)
            {
                if (st is Local l && l.Exprs.Count > 0 && l.Exprs.All(x => x is Nil) && l.Exprs.Count <= l.Names.Count)
                    l.Exprs = new List<Expr>();
                if (st is Local l2 && l2.Exprs.Count == 0 && !Su.HasAtt(l2) && o.Count > 0
                    && o[^1] is Local pl && pl.Exprs.Count == 0 && !Su.HasAtt(pl))
                {
                    pl.Names.AddRange(l2.Names);
                    pl.Vars.AddRange(l2.Vars);
                    continue;
                }
                o.Add(st);
            }
            lst.Clear();
            lst.AddRange(o);
        }

        Walk(stats);
        return 0;
    }

    private static readonly Dictionary<string, Func<double, double, bool>> Cmp = new()
    {
        ["<"] = (a, b) => a < b,
        ["<="] = (a, b) => a <= b,
        [">"] = (a, b) => a > b,
        [">="] = (a, b) => a >= b,
        ["=="] = (a, b) => a == b,
        ["~="] = (a, b) => a != b
    };

    private static double? LitNum(Expr e) => AstOps.NumVal(e);

    private static bool? LitTruth(Expr e) => e switch
    {
        TrueE => true,
        FalseE or Nil => false,
        Number or String => true,
        _ => null
    };

    private static int FoldConditions(List<Stat> chunk)
    {
        int n = 0;
        Sc.Map(chunk, x =>
        {
            if (x is BinOp b && Cmp.TryGetValue(b.Op, out var cmp))
            {
                var a = LitNum(b.Left);
                var c = LitNum(b.Right);
                if (a is not null && c is not null)
                {
                    n++;
                    return cmp(a.Value, c.Value) ? new TrueE() : new FalseE();
                }
            }
            if (x is UnOp u && u.Op == "not")
            {
                var v = LitTruth(Su.Un(u.Operand));
                if (v is not null)
                {
                    n++;
                    return v.Value ? new FalseE() : new TrueE();
                }
            }
            if (x is BinOp lb && lb.Op is "and" or "or")
            {
                var lv = LitTruth(Su.Un(lb.Left));
                if (lv is not null)
                {
                    n++;
                    if (lb.Op == "and") return lv.Value ? lb.Right : lb.Left;
                    return lv.Value ? lb.Left : lb.Right;
                }
            }
            if (x is Paren p && p.Expr is TrueE or FalseE) return p.Expr;
            return null;
        });
        return n;
    }

    private static bool CondSafe(Expr e)
    {
        e = Su.Un(e);
        switch (e)
        {
            case Number or String or Nil or TrueE or FalseE:
                return true;
            case Name nm:
                return nm.Var is not null;
            case UnOp u when u.Op == "not":
                return CondSafe(u.Operand);
            case BinOp b when b.Op is "==" or "~=" or "and" or "or":
                return CondSafe(b.Left) && CondSafe(b.Right);
            default:
                return false;
        }
    }

    private static int DropEmptyIfs(List<Stat> stats)
    {
        int n = 0;

        void Walk(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Walk(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Walk(f.Body);
            }
            var o = new List<Stat>();
            foreach (var st in lst)
            {
                if (st is If nif && nif.Blocks.All(b => b.Count == 0) && nif.Orelse is null
                    && nif.Tests.All(CondSafe))
                {
                    n++;
                    continue;
                }
                o.Add(st);
            }
            lst.Clear();
            lst.AddRange(o);
        }

        Walk(stats);
        return n;
    }

    private static int DropUnreachable(List<Stat> stats)
    {
        int n = 0;

        void Walk(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Walk(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Walk(f.Body);
            }
            for (int k = 0; k < lst.Count; k++)
            {
                if (lst[k] is Return or Break or Continue && k + 1 < lst.Count)
                {
                    n += lst.Count - k - 1;
                    lst.RemoveRange(k + 1, lst.Count - k - 1);
                    break;
                }
            }
        }

        Walk(stats);
        return n;
    }

    private static int CopyPropagate(List<Stat> chunk)
    {
        var occ = new Occ(chunk);
        var repl = new Dictionary<Var, Var>();
        var drop = new HashSet<Stat>();
        foreach (var st in Su.Its(chunk))
        {
            if (st is Local l && l.Names.Count == 1 && l.Exprs.Count == 1 && !Su.HasAtt(l))
            {
                var a = Su.LV(l, 0);
                var b = Su.Un(l.Exprs[0]);
                if (b is Name bn && bn.Var is not null && a is not null && !Su.Eq(bn.Var, a)
                    && occ.NWrites(a) == 1 && occ.NWrites(bn.Var) == 1
                    && bn.Var.Kind is "local" or "web" or "param")
                {
                    repl[a] = bn.Var;
                    drop.Add(l);
                }
            }
        }
        if (repl.Count == 0) return 0;

        Var Root(Var v)
        {
            var seen = new HashSet<Var>();
            while (repl.TryGetValue(v, out var nv) && !seen.Contains(v))
            {
                seen.Add(v);
                v = nv;
            }
            return v;
        }

        Sc.Map(chunk, x =>
        {
            if (x is Name nm && nm.Var is not null && repl.TryGetValue(nm.Var, out var rv))
            {
                var r = Root(nm.Var);
                return new Name(r.Name, r);
            }
            return null;
        });

        void Fix(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Fix(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Fix(f.Body);
            }
            lst.RemoveAll(drop.Contains);
        }

        Fix(chunk);
        return repl.Count;
    }

    private static List<Call> SingleMarks(Stat st)
    {
        var o = new List<Call>();

        void Ex(Expr e, bool single)
        {
            if (Clean.IsMark(e))
            {
                if (single) o.Add((Call)e);
                return;
            }
            switch (e)
            {
                case Call c:
                    Ex(c.Func, true);
                    for (int k = 0; k < c.Args.Count; k++) Ex(c.Args[k], k < c.Args.Count - 1);
                    break;
                case Method m:
                    Ex(m.Obj, true);
                    for (int k = 0; k < m.Args.Count; k++) Ex(m.Args[k], k < m.Args.Count - 1);
                    break;
                case Table t:
                    for (int k = 0; k < t.Fields.Count; k++)
                    {
                        var f = t.Fields[k];
                        if (f.Kind == "expr" && f.Key is Expr key) Ex(key, true);
                        Ex((Expr)f.Value, !(f.Kind == "pos" && k == t.Fields.Count - 1));
                    }
                    break;
                case Function:
                    break;
                default:
                    foreach (var c2 in Sc.Cx(e)) Ex(c2, true);
                    break;
            }
        }

        switch (st)
        {
            case Assign a:
                foreach (var t in a.Targets) if (t is Index) Ex(t, true);
                for (int k = 0; k < a.Exprs.Count; k++)
                    Ex(a.Exprs[k], !(k == a.Exprs.Count - 1 && a.Targets.Count > a.Exprs.Count));
                break;
            case Local l:
                for (int k = 0; k < l.Exprs.Count; k++)
                    Ex(l.Exprs[k], !(k == l.Exprs.Count - 1 && l.Vars.Count > l.Exprs.Count));
                break;
            case Return r:
                for (int k = 0; k < r.Exprs.Count; k++) Ex(r.Exprs[k], k < r.Exprs.Count - 1);
                break;
            case CallStat cs:
                Ex(cs.Call, true);
                break;
            case If nif:
                if (nif.Tests.Count > 0) Ex(nif.Tests[0], true);
                break;
        }
        return o;
    }

    private static int UnpackInPlace(List<Stat> chunk)
    {
        var f = new Folder(chunk);
        int n = 0;
        var pack = Clean.FindHelpers(chunk, f.OccRef).Pack;

        void Fix(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Fix(b);
                foreach (var e in Su.Tex(st))
                    foreach (var fn in Su.Fns(e)) Fix(fn.Body);
            }
            for (int i = 0; i < lst.Count; i++)
            {
                foreach (var m in SingleMarks(lst[i]))
                {
                    if (Su.Un(m.Args[0]) is not Name nx || nx.Var is null) continue;
                    var v = nx.Var;
                    for (int j = i - 1; j >= 0; j--)
                    {
                        var d = lst[j];
                        var di = f.DefIn(d);
                        if (di is not null && Su.Eq(di.Value.Item1, v))
                        {
                            var val = Su.Un(di.Value.Item2);
                            if (Clean.CallOf(val, pack) && val is Call vc && vc.Args.Count == 1
                                && f.SingleUseIn(lst, j, i, v))
                            {
                                if (d is Local dl) dl.Exprs = new List<Expr> { vc.Args[0] };
                                else ((Assign)d).Exprs = new List<Expr> { vc.Args[0] };
                                m.Func = new Name("__mv_id", null);
                                n++;
                            }
                            break;
                        }
                        if (Clean.Ment(new List<Stat> { d }, v)) break;
                    }
                }
            }
        }

        Fix(chunk);
        if (n > 0)
            Sc.Map(chunk, x =>
                x is Call c && c.Func is Name nm && nm.Text == "__mv_id" && c.Args.Count == 1
                    ? c.Args[0] : null);
        return n;
    }

    private static int SplitLiveRanges(List<Stat> chunk)
    {
        var occ = new Occ(chunk);
        var live = new Liveness(chunk, occ);
        int n = 0;

        bool DefsOf(Stat st, Var v) => st is Assign a && a.Targets.Count == 1
            && a.Targets[0] is Name nm && Su.Eq(nm.Var, v) && a.Exprs.Count == 1;

        void Fix(List<Stat> lst)
        {
            foreach (var st in lst.ToList())
            {
                foreach (var b in Su.Blo(st)) Fix(b);
                foreach (var e in Su.Tex(st))
                    foreach (var f in Su.Fns(e)) Fix(f.Body);
            }
            var cands = new Dictionary<Var, List<int>>();
            for (int i = 0; i < lst.Count; i++)
                if (lst[i] is Assign a && a.Targets.Count == 1 && a.Targets[0] is Name nm)
                {
                    var v = nm.Var;
                    if (v is not null && v.Kind is "local" or "web" && !occ.Captured.Contains(v))
                    {
                        if (!cands.TryGetValue(v, out var idxs)) cands[v] = idxs = new List<int>();
                        idxs.Add(i);
                    }
                }
            foreach (var (v, idxs) in cands)
            {
                if (idxs.Count < 2 && occ.NWrites(v) < 2) continue;
                for (int a = 0; a < idxs.Count; a++)
                {
                    int j = idxs[a];
                    int end = a + 1 < idxs.Count ? idxs[a + 1] : lst.Count;
                    var seg = lst.GetRange(j + 1, end - j - 1);
                    var st = lst[j];
                    if (!DefsOf(st, v) || Clean.CountReadsIn(new List<Stat> { st }, v) != 0) continue;
                    if (Su.Assigned(seg, true).Contains(v) || Clean.HasEscape(seg)) continue;
                    if (end < lst.Count)
                    {
                        if (Clean.CountReadsIn(new List<Stat> { lst[end] }, v) != 0) continue;
                    }
                    else
                    {
                        var last = lst.Count > 0 ? lst[^1] : st;
                        if (live.After(last).Contains(v)) continue;
                    }
                    if (!Clean.Ment(seg, v) && end == lst.Count) continue;
                    var nv = new Var(v.Name, "local", v.Func);
                    foreach (var node in Su.Nod(seg))
                        if (node is Name name && Su.Eq(name.Var, v)) name.Var = nv;
                    lst[j] = new Local(new List<string> { nv.Name }, new List<Expr>(((Assign)st).Exprs),
                        new List<string?>(), new List<Var> { nv });
                    n++;
                }
            }
        }

        Fix(chunk);
        return n;
    }

    private static readonly HashSet<string> SingleRetFuncs = new()
    {
        "tonumber", "tostring", "type", "typeof", "rawget", "rawequal", "rawlen", "setmetatable",
        "getmetatable", "tick", "time", "os.time", "os.clock", "math.floor", "math.ceil", "math.abs",
        "math.max", "math.min", "math.random", "math.sqrt", "math.clamp", "math.sign", "math.round",
        "math.rad", "math.deg", "math.sin", "math.cos", "math.tan", "math.atan2", "math.atan",
        "math.exp", "math.log", "math.pow", "math.noise", "string.len", "string.lower", "string.upper",
        "string.rep", "string.sub", "string.format", "string.reverse", "table.concat", "table.create",
        "table.find", "table.clone", "Instance.new", "Vector3.new", "Vector2.new", "CFrame.new",
        "Color3.new", "Color3.fromRGB", "Color3.fromHSV", "UDim2.new", "UDim2.fromOffset",
        "UDim2.fromScale", "UDim.new", "TweenInfo.new", "BrickColor.new", "NumberRange.new",
        "ColorSequence.new", "NumberSequence.new", "Ray.new", "Rect.new"
    };

    private static readonly HashSet<string> SingleRetMethods = new()
    {
        "GetService", "FindFirstChild", "FindFirstChildOfClass", "FindFirstChildWhichIsA",
        "FindFirstAncestor", "FindFirstAncestorOfClass", "FindFirstAncestorWhichIsA", "WaitForChild",
        "IsA", "Clone", "GetChildren", "GetDescendants", "GetPlayers", "GetAttribute", "GetMouse",
        "IsDescendantOf", "IsAncestorOf", "GetFullName"
    };

    private static bool SingleRet(Expr c)
    {
        if (c is Method m) return SingleRetMethods.Contains(m.Name);
        if (c is Call ca)
        {
            if (ca.Func is Name nm && nm.Var is null) return SingleRetFuncs.Contains(nm.Text);
            if (ca.Func is Index ix && Su.Un(ix.Obj) is Name on && on.Var is null && ix.Key is String ks)
                return SingleRetFuncs.Contains(on.Text + "." + ks.Value);
        }
        return false;
    }

    private static Expr Sp(Expr e, bool lastMulti)
    {
        if (e is Paren p && p.Expr is Call or Method or Vararg && (!lastMulti || SingleRet(p.Expr)))
            return SpInner(p.Expr);
        return SpInner(e);
    }

    private static Expr SpInner(Expr e)
    {
        switch (e)
        {
            case Function f:
                StripParensStats(f.Body);
                return e;
            case Call c:
                if (c.Func is Paren fp && fp.Expr is not (Call or Method)) fp.Expr = SpInner(fp.Expr);
                else c.Func = Sp(c.Func, false);
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = Sp(c.Args[i], i == c.Args.Count - 1);
                return e;
            case Method m:
                m.Obj = m.Obj is Paren mp && mp.Expr is Call or Method ? Sp(m.Obj, false) : SpInner(m.Obj);
                for (int i = 0; i < m.Args.Count; i++) m.Args[i] = Sp(m.Args[i], i == m.Args.Count - 1);
                return e;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var fld = t.Fields[i];
                    t.Fields[i] = new TableField(fld.Kind,
                        fld.Kind == "expr" && fld.Key is Expr k ? Sp(k, false) : fld.Key,
                        Sp((Expr)fld.Value, fld.Kind == "pos" && i == t.Fields.Count - 1));
                }
                return e;
            case Index ix:
                ix.Obj = ix.Obj is Paren ip && ip.Expr is Call or Method ? Sp(ix.Obj, false) : SpInner(ix.Obj);
                ix.Key = Sp(ix.Key, false);
                return e;
            case BinOp b:
                b.Left = Sp(b.Left, false);
                b.Right = Sp(b.Right, false);
                return e;
            case UnOp u:
                u.Operand = Sp(u.Operand, false);
                return e;
            case Paren p:
                if (p.Expr is Call or Method or Vararg)
                {
                    p.Expr = SpInner(p.Expr);
                    return e;
                }
                return SpInner(p.Expr);
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = Sp(ie.Conds[i], false);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = Sp(ie.Values[i], false);
                if (ie.Orelse is not null) ie.Orelse = Sp(ie.Orelse, false);
                return e;
            default:
                return e;
        }
    }

    private static void StripParensStats(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            switch (st)
            {
                case Assign a:
                {
                    bool multi = a.Targets.Count > a.Exprs.Count;
                    for (int i = 0; i < a.Exprs.Count; i++)
                        a.Exprs[i] = Sp(a.Exprs[i], i == a.Exprs.Count - 1 && multi);
                    for (int i = 0; i < a.Targets.Count; i++) a.Targets[i] = Sp(a.Targets[i], false);
                    break;
                }
                case Local l:
                {
                    bool multi = l.Vars.Count > l.Exprs.Count;
                    for (int i = 0; i < l.Exprs.Count; i++)
                        l.Exprs[i] = Sp(l.Exprs[i], i == l.Exprs.Count - 1 && multi);
                    break;
                }
                case CallStat cs:
                    cs.Call = (Call)SpInner(cs.Call);
                    break;
                case Return r:
                    for (int i = 0; i < r.Exprs.Count; i++) r.Exprs[i] = Sp(r.Exprs[i], i == r.Exprs.Count - 1);
                    break;
                case If nif:
                    for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = Sp(nif.Tests[i], false);
                    break;
                case While w:
                    w.Cond = Sp(w.Cond, false);
                    break;
                case Repeat rp:
                    rp.Cond = Sp(rp.Cond, false);
                    break;
                case NumFor nf:
                    nf.Start = Sp(nf.Start, false);
                    nf.Stop = Sp(nf.Stop, false);
                    if (nf.Step is not null) nf.Step = Sp(nf.Step, false);
                    break;
                case GenFor g:
                    for (int i = 0; i < g.Exprs.Count; i++) g.Exprs[i] = Sp(g.Exprs[i], i == g.Exprs.Count - 1);
                    break;
                case LocalFunction lf:
                    StripParensStats(lf.Func.Body);
                    break;
                case FunctionStat fs:
                    StripParensStats(fs.Func.Body);
                    break;
                case CompoundAssign ca:
                    ca.Expr = Sp(ca.Expr, false);
                    break;
            }
            foreach (var b in Su.Blo(st)) StripParensStats(b);
        }
    }

    public static List<Stat> CleanChunk(List<Stat> ast, bool relaxed = true)
    {
        Clean.PureCallsOk = !relaxed;
        Clean.LaddersOk = false;
        FixOwners(ast);
        for (int round = 0; round < 40; round++)
        {
            RefreshAliases(ast);
            int changed = 0;
            Fold.Arith(ast);
            var occ = new Occ(ast);
            var (pack, unpack) = Clean.FindHelpers(ast, occ);
            Clean.MarkUnpacks(ast, unpack);
            changed += new Folder(ast, relaxed).Run();
            changed += UnpackInPlace(ast);
            new MarkResolver(pack).Block(ast);
            changed += Pools.Inline(ast);
            changed += Propagate.ConstPropagate(ast);
            var pf = new PureFolder(ast);
            pf.Run();
            changed += pf.Folded;
            changed += SimplifyIfs(ast);
            changed += DropUnreachable(ast);
            changed += RemoveDeadStoresLive(ast);
            changed += RemoveDead(ast);
            changed += SinkDeclarations(ast);
            occ = new Occ(ast);
            var live = new Liveness(ast, occ);
            changed += SrcLoops.ResugarGenFor(ast, occ, live);
            occ = new Occ(ast);
            live = new Liveness(ast, occ);
            changed += SrcLoops.PushDown(ast, occ, live);
            changed += InlineMainIife(ast);
            changed += EnvGlobals(ast);
            changed += RecoverAndor(ast);
            changed += LuauFolder.Run(ast);
            changed += SplitDeclarations(ast, new Occ(ast));
            if (changed == 0) break;
        }
        MethodCalls(ast);
        RemoveDead(ast);
        MergeDeclarations(ast);
        StripParensStats(ast);
        return ast;
    }

    public static List<Stat> Polish(List<Stat> ast, int rounds = 12)
    {
        Clean.PureCallsOk = false;
        Clean.LaddersOk = true;
        Propagate.PromoteTableRegisters(ast);
        FixOwners(ast);
        MethodCalls(ast);
        for (int round = 0; round < rounds; round++)
        {
            RefreshAliases(ast);
            int changed = 0;
            Fold.Arith(ast);
            changed += Propagate.ConstPropagate(ast);
            changed += CopyPropagate(ast);
            changed += FoldConditions(ast);
            changed += SimplifyIfs(ast);
            changed += DropUnreachable(ast);
            changed += SrcLoops.ResugarNext(ast);
            changed += DropEmptyIfs(ast);
            changed += SplitDeclarations(ast, new Occ(ast));
            changed += SplitLiveRanges(ast);
            changed += new Folder(ast, true).Run();
            changed += RemoveDeadStoresLive(ast);
            changed += RemoveDead(ast);
            changed += SinkDeclarations(ast);
            var occ = new Occ(ast);
            var live = new Liveness(ast, occ);
            changed += SrcLoops.PushDown(ast, occ, live);
            changed += RecoverAndor(ast);
            if (changed == 0) break;
        }
        MergeDeclarations(ast);
        StripParensStats(ast);
        return ast;
    }
}
