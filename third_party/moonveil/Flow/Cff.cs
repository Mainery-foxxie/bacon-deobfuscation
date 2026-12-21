using MoonVeil.Core.Ast;
using MoonVeil.Core.Eval;

namespace MoonVeil.Core.Flow;

public sealed class CffError : Exception
{
    public CffError(string msg) : base(msg) { }
}

public sealed class CffResult
{
    public int Count;
    public List<string> Failures = new();
}

public sealed class AssignCounter
{
    public readonly Dictionary<Var, int> Writes = new();
    public readonly Dictionary<Var, Expr?> Values = new();

    private void W(Var? v, Expr? val)
    {
        if (v is null) return;
        Writes[v] = Writes.TryGetValue(v, out var n) ? n + 1 : 1;
        Values[v] = val;
    }

    private static Var? At(List<Var> vs, int i) => i >= 0 && i < vs.Count ? vs[i] : null;

    public void Scan(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            switch (st)
            {
                case Local l:
                {
                    int ne = l.Exprs.Count;
                    bool mlast = ne > 0 && AstOps.Unparen(l.Exprs[^1]) is Call or Method or Vararg && l.Exprs[^1] is not Paren;
                    for (int i = 0; i < l.Names.Count; i++)
                    {
                        if (i < ne - 1 || i == ne - 1 && !(mlast && l.Names.Count > ne)) W(At(l.Vars, i), l.Exprs[i]);
                        else if (i >= ne - 1 && mlast) W(At(l.Vars, i), null);
                    }
                    break;
                }
                case Assign a:
                {
                    int ne = a.Exprs.Count;
                    bool mlast = ne > 0 && a.Exprs[^1] is Call or Method or Vararg;
                    for (int i = 0; i < a.Targets.Count; i++)
                    {
                        if (a.Targets[i] is not Name tg || tg.Var is null) continue;
                        W(tg.Var, i < ne - 1 || i == ne - 1 && !(mlast && a.Targets.Count > ne) ? a.Exprs[i] : null);
                    }
                    break;
                }
                case CompoundAssign ca:
                    if (ca.Target is Name cn && cn.Var is not null) W(cn.Var, null);
                    break;
                case LocalFunction lf:
                    W(At(lf.Vars, 0), lf.Func);
                    break;
                case NumFor nf:
                    W(At(nf.Vars, 0), null);
                    break;
                case GenFor gf:
                    for (int i = 0; i < gf.Names.Count; i++) W(At(gf.Vars, i), null);
                    break;
            }
            foreach (var b in AstOps.SubBlocks(st)) Scan(b);
            foreach (var e in AstOps.StatExprs(st)) ScanExpr(e);
        }
    }

    private void ScanExpr(Expr e)
    {
        foreach (var f in Cff.IterFuncs(e))
        {
            foreach (var p in f.PVars)
            {
                W(p, null);
                W(p, null);
            }
            Scan(f.Body);
        }
    }
}

internal readonly struct MemoInfo
{
    public readonly Var M;
    public readonly int K;
    public readonly Expr Ex;

    public MemoInfo(Var m, int k, Expr ex)
    {
        M = m;
        K = k;
        Ex = ex;
    }
}

internal sealed class Dispatcher
{
    public Var S;
    public Cff.VE Ev;
    public object? End;
    public List<Stat> Tree;
    public string Kind;

    public Dispatcher(Var s, Cff.VE ev, object? end, List<Stat> tree, string kind)
    {
        S = s;
        Ev = ev;
        End = end;
        Tree = tree;
        Kind = kind;
    }
}

internal readonly struct CondInfo
{
    public readonly bool Neg;
    public readonly string Op;
    public readonly bool StateLeft;
    public readonly double K;

    public CondInfo(bool neg, string op, bool stateLeft, double k)
    {
        Neg = neg;
        Op = op;
        StateLeft = stateLeft;
        K = k;
    }
}

internal sealed class Unflattener
{
    private readonly Dispatcher _d;
    private readonly Var _s;
    private readonly Dictionary<List<Stat>, Block> _cache = new();
    private readonly Dictionary<Stat, (bool, Stat)> _dispatchIf = new();
    private readonly Dictionary<Expr, CondInfo> _conds = new();

    public Block After { get; }
    public int NBlocks { get; private set; }

    public Unflattener(Dispatcher d, Block after)
    {
        _d = d;
        _s = d.S;
        After = after;
    }

    private object? StateValue(Expr e)
    {
        try { return _d.Ev.Eval(e); }
        catch (NotConst ex) { throw new CffError("non constant state: " + Cfg.Src(e) + " (" + ex.Message + ")"); }
    }

    private static double Num(object? v) => LuaValues.D(v!);

    private bool EvalCond(Expr c, object? v)
    {
        if (!_conds.TryGetValue(c, out var info))
        {
            bool neg = false;
            Expr c0 = AstOps.Unparen(c);
            while (c0 is UnOp u && u.Op == "not")
            {
                neg = !neg;
                c0 = AstOps.Unparen(u.Operand);
            }
            var b = (BinOp)c0;
            var l = AstOps.Unparen(b.Left);
            var r = AstOps.Unparen(b.Right);
            if (l is Name ln && ReferenceEquals(ln.Var, _s)) info = new CondInfo(neg, b.Op, true, Num(StateValue(r)));
            else info = new CondInfo(neg, b.Op, false, Num(StateValue(l)));
            _conds[c] = info;
        }
        double vv = Num(v);
        double a = info.StateLeft ? vv : info.K;
        double b2 = info.StateLeft ? info.K : vv;
        bool res = Cmp(info.Op, a, b2);
        return info.Neg ? !res : res;
    }

    private static bool Cmp(string op, double a, double b) => op switch
    {
        "<" => a < b,
        "<=" => a <= b,
        ">" => a > b,
        ">=" => a >= b,
        "==" => a == b,
        _ => a != b
    };

    private List<Stat> LeafFor(object? v)
    {
        var stats = _d.Tree;
        while (true)
        {
            bool isdisp = false;
            if (stats.Count == 1)
            {
                var st0 = stats[0];
                if (!_dispatchIf.TryGetValue(st0, out var d))
                {
                    d = (Cff.IsDispatchIf(st0, _s), st0);
                    _dispatchIf[st0] = d;
                }
                isdisp = d.Item1;
            }
            if (!isdisp) return stats;
            var st = (If)stats[0];
            List<Stat>? nxt = null;
            for (int i = 0; i < st.Tests.Count; i++)
                if (EvalCond(st.Tests[i], v))
                {
                    nxt = st.Blocks[i];
                    break;
                }
            if (nxt is null) nxt = st.Orelse ?? new List<Stat>();
            stats = nxt;
        }
    }

    public Block BlockFor(object? v)
    {
        if (LuaValues.LuaEq(v, _d.End)) return After;
        var leaf = LeafFor(v);
        if (_cache.TryGetValue(leaf, out var cached)) return cached;
        var b = new Block(null, null, "state");
        _cache[leaf] = b;
        NBlocks++;
        Lower(new List<Stat>(leaf), b, null);
        return b;
    }

    private static void Finish(Block blk, object? pending)
    {
        if (pending is null) throw new CffError("leaf without state transition");
        blk.Term = Term.Pend(pending);
    }

    private void Lower(List<Stat> stats, Block blk, object? pending)
    {
        int i = 0, n = stats.Count;
        while (i < n)
        {
            var st = stats[i];
            if (st is Assign a && a.Targets.Any(t => t is Name tn && ReferenceEquals(tn.Var, _s)))
            {
                if (a.Exprs.Count != a.Targets.Count) throw new CffError("state assignment arity");
                var tg2 = new List<Expr>();
                var ex2 = new List<Expr>();
                for (int j = 0; j < a.Targets.Count; j++)
                {
                    if (a.Targets[j] is Name tn && ReferenceEquals(tn.Var, _s)) pending = StateValue(a.Exprs[j]);
                    else
                    {
                        tg2.Add(a.Targets[j]);
                        ex2.Add(a.Exprs[j]);
                    }
                }
                if (tg2.Count > 0) blk.Stats.Add(new Assign(tg2, ex2));
                i++;
                continue;
            }
            if (st is Local l && l.Vars.Any(v => ReferenceEquals(v, _s))) throw new CffError("state redeclared");
            if (st is Continue)
            {
                Finish(blk, pending);
                return;
            }
            if (st is Return r)
            {
                blk.Term = Term.Ret(new List<Expr>(r.Exprs));
                return;
            }
            if (st is Break)
            {
                blk.Term = Term.Go(After);
                return;
            }
            if (st is If nif && Cff.ContainsCtrl(new List<Stat> { st }, _s))
            {
                var rest = stats.GetRange(i + 1, stats.Count - i - 1);
                var cur = blk;
                for (int ci = 0; ci < nif.Tests.Count; ci++)
                {
                    var tb = new Block();
                    var nb = new Block();
                    cur.Term = Term.Br(nif.Tests[ci], tb, nb);
                    var body = new List<Stat>(nif.Blocks[ci]);
                    body.AddRange(Cfg.CloneStats(rest));
                    Lower(body, tb, pending);
                    cur = nb;
                }
                var els = new List<Stat>(nif.Orelse ?? new List<Stat>());
                els.AddRange(Cfg.CloneStats(rest));
                Lower(els, cur, pending);
                return;
            }
            if (st is Do d && Cff.ContainsCtrl(new List<Stat> { st }, _s))
            {
                stats = new List<Stat>(d.Body);
                stats.AddRange(stats.GetRange(i + 1, stats.Count - i - 1));
                i = 0;
                n = stats.Count;
                continue;
            }
            if (st is While or Repeat or NumFor or GenFor && Cff.WritesState(Cff.BlockOf(st), _s))
                throw new CffError("state written inside a nested loop");
            blk.Stats.Add(st);
            i++;
        }
        Finish(blk, pending);
    }

    public void ResolvePending(Block entry)
    {
        var work = new Stack<Block>();
        work.Push(entry);
        var seen = new HashSet<int>();
        while (work.Count > 0)
        {
            var b = work.Pop();
            if (!seen.Add(b.Id)) continue;
            var t = b.Term;
            if (t is not null && t.K == Tk.Pending) b.Term = Term.Go(BlockFor(t.P));
            foreach (var s in b.Succs())
                if (!seen.Contains(s.Id)) work.Push(s);
        }
    }
}

public sealed class Cff
{
    private static readonly HashSet<string> BuiltinRoots = new()
    {
        "bit32", "string", "math", "table", "coroutine", "utf8", "buffer", "os", "debug"
    };

    private static readonly HashSet<string> BuiltinGlobals = new()
    {
        "type", "typeof", "pairs", "ipairs", "next", "select", "tostring", "tonumber", "getmetatable",
        "setmetatable", "rawget", "rawset", "rawequal", "rawlen", "unpack", "pcall", "xpcall", "error",
        "assert", "getfenv", "setfenv", "newproxy", "print", "require", "loadstring", "gcinfo"
    };

    public static readonly HashSet<Var> EnvVars = new();

    private static readonly string[] AllBuiltinNames =
    {
        "string.byte", "string.char", "string.sub", "string.rep", "string.len", "string.reverse",
        "string.lower", "string.upper", "table.concat", "table.insert", "table.remove", "table.unpack",
        "unpack", "table.pack", "table.create", "table.move", "math.floor", "math.ceil", "math.abs",
        "math.max", "math.min", "math.fmod", "math.modf", "math.sqrt", "select", "type", "typeof",
        "tostring", "tonumber", "error", "assert", "rawequal", "rawlen", "rawget", "rawset", "next",
        "pairs", "ipairs", "setmetatable", "getmetatable", "bit32.bxor", "bit32.band", "bit32.bor",
        "bit32.bnot", "bit32.lshift", "bit32.rshift", "bit32.arshift", "bit32.lrotate", "bit32.rrotate",
        "bit32.btest", "bit32.extract", "bit32.replace", "bit32.countlz", "bit32.countrz"
    };

    public static Expr Unparen(Expr e) => AstOps.Unparen(e);

    private static bool IsEnvRoot(Expr e) => AstOps.Unparen(e) is Name n && n.Var is not null && EnvVars.Contains(n.Var);

    public static string? BuiltinPath(Expr e)
    {
        e = AstOps.Unparen(e);
        if (e is Name n && n.Var is null && (BuiltinGlobals.Contains(n.Text) || BuiltinRoots.Contains(n.Text)))
            return n.Text;
        if (e is Index ix && ix.Key is String ks)
        {
            string k = ks.Value;
            Expr o = AstOps.Unparen(ix.Obj);
            if (IsEnvRoot(o) && (BuiltinGlobals.Contains(k) || BuiltinRoots.Contains(k))) return k;
            if (o is Name on && on.Var is null && BuiltinRoots.Contains(on.Text)) return on.Text + "." + k;
            if (o is Index oi && oi.Key is String oks && IsEnvRoot(oi.Obj))
            {
                string r = oks.Value;
                if (BuiltinRoots.Contains(r)) return r + "." + k;
            }
        }
        return null;
    }

    public static (Dictionary<Var, string> Aliases, AssignCounter Counter) FindAliases(List<Stat> stats)
    {
        var ac = new AssignCounter();
        ac.Scan(stats);
        foreach (var (v, n) in ac.Writes)
        {
            if (n != 1 || !ac.Values.TryGetValue(v, out var val) || val is null) continue;
            var c = AstOps.Unparen(val);
            if (c is Call call && call.Args.Count == 0 && AstOps.Unparen(call.Func) is Name fn &&
                fn.Var is null && fn.Text == "getfenv") EnvVars.Add(v);
        }
        var al = new Dictionary<Var, string>();
        foreach (var (v, n) in ac.Writes)
        {
            if (n != 1 || !ac.Values.TryGetValue(v, out var val) || val is null) continue;
            string? p = BuiltinPath(val);
            if (p is not null) al[v] = p;
        }
        return (al, ac);
    }

    internal static List<Function> IterFuncs(Expr e)
    {
        var result = new List<Function>();
        var stk = new Stack<Expr>();
        stk.Push(e);
        while (stk.Count > 0)
        {
            var x = stk.Pop();
            if (x is Function f)
            {
                result.Add(f);
                continue;
            }
            var kids = AstOps.ChildrenExprs(x);
            for (int i = kids.Count - 1; i >= 0; i--) stk.Push(kids[i]);
        }
        return result;
    }

    internal class VE
    {
        protected readonly Dictionary<Var, string> Aliases;
        private readonly Dictionary<Var, object?> _values;
        private readonly Dictionary<Var, Func<List<object?>, object?>> _funcs;

        public VE(Dictionary<Var, string> aliases,
            Dictionary<Var, Func<List<object?>, object?>>? funcs = null,
            Dictionary<Var, object?>? values = null)
        {
            Aliases = aliases;
            _funcs = funcs ?? new Dictionary<Var, Func<List<object?>, object?>>();
            _values = values ?? new Dictionary<Var, object?>();
        }

        public string? BuiltinOf(Expr e)
        {
            e = AstOps.Unparen(e);
            if (e is Name n)
            {
                if (n.Var is not null) return Aliases.TryGetValue(n.Var, out var a) ? a : null;
                return BuiltinGlobals.Contains(n.Text) ? n.Text : null;
            }
            return BuiltinPath(e);
        }

        public virtual object? Eval(Expr e)
        {
            var x = AstOps.Unparen(e);
            switch (x)
            {
                case Name n:
                    if (n.Var is not null && _values.TryGetValue(n.Var, out var nv)) return nv;
                    throw new NotConst(n.Text);
                case Call c:
                {
                    var f = AstOps.Unparen(c.Func);
                    if (f is Name fn && fn.Var is not null && _funcs.TryGetValue(fn.Var, out var ff))
                    {
                        var vals = new List<object?>(c.Args.Count);
                        foreach (var a in c.Args) vals.Add(Eval(a));
                        return ff(vals);
                    }
                    string? path = BuiltinOf(f);
                    if (path is not null && path.StartsWith("bit32.", StringComparison.Ordinal))
                    {
                        var vals = new List<object?>(c.Args.Count);
                        foreach (var a in c.Args)
                        {
                            object? av = Eval(a);
                            if (!LuaValues.IsNum(av)) throw new NotConst("bit32 arg");
                            vals.Add(av);
                        }
                        return LuaValues.Bit32Call(path.Substring(6), vals);
                    }
                    throw new NotConst("call");
                }
                case Number num:
                    return num.Value;
                case String str:
                    return str.Value;
                case TrueE:
                    return true;
                case FalseE:
                    return false;
                case Nil:
                    return null;
                case UnOp u:
                {
                    object? v = Eval(u.Operand);
                    if (u.Op == "-")
                    {
                        if (!LuaValues.IsNum(v)) throw new NotConst("neg");
                        return LuaValues.Num(-LuaValues.D(v!));
                    }
                    if (u.Op == "not") return LuaValues.FalseVal(v);
                    if (u.Op == "#" && v is string s) return (long)s.Length;
                    throw new NotConst(u.Op);
                }
                case BinOp b:
                {
                    if (b.Op == "and")
                    {
                        object? a = Eval(b.Left);
                        return LuaValues.FalseVal(a) ? a : Eval(b.Right);
                    }
                    if (b.Op == "or")
                    {
                        object? a = Eval(b.Left);
                        return LuaValues.FalseVal(a) ? Eval(b.Right) : a;
                    }
                    object? l = Eval(b.Left);
                    object? r = Eval(b.Right);
                    if (b.Op is "+" or "-" or "*" or "/" or "%" or "//" or "^") return LuaValues.Arith(b.Op, l!, r!);
                    if (b.Op == "..")
                    {
                        if (LuaValues.IsNum(l) || LuaValues.IsNum(r)) throw new NotConst("concat number");
                        if (l is string ls && r is string rs) return ls + rs;
                        throw new NotConst("..");
                    }
                    if (b.Op == "==") return LuaValues.LuaEq(l, r);
                    if (b.Op == "~=") return !LuaValues.LuaEq(l, r);
                    if (b.Op is "<" or "<=" or ">" or ">=")
                    {
                        if (l is bool || r is bool) throw new NotConst("cmp");
                        if (LuaValues.IsNum(l) && LuaValues.IsNum(r))
                        {
                            double a = LuaValues.D(l!), c = LuaValues.D(r!);
                            return b.Op switch { "<" => a < c, "<=" => a <= c, ">" => a > c, _ => a >= c };
                        }
                        if (l is string lstr && r is string rstr)
                        {
                            int a = string.CompareOrdinal(lstr, rstr);
                            return b.Op switch { "<" => a < 0, "<=" => a <= 0, ">" => a > 0, _ => a >= 0 };
                        }
                        throw new NotConst("cmp");
                    }
                    throw new NotConst(b.Op);
                }
                case IfExpr ie:
                {
                    for (int i = 0; i < ie.Conds.Count && i < ie.Values.Count; i++)
                        if (!LuaValues.FalseVal(Eval(ie.Conds[i]))) return Eval(ie.Values[i]);
                    return Eval(ie.Orelse);
                }
            }
            throw new NotConst(x.GetType().Name);
        }
    }

    private sealed class E2 : VE
    {
        private readonly HashSet<Var> _memo;
        private readonly Func<Var?, string?, object?> _free;

        public E2(Dictionary<Var, string> aliases, Dictionary<Var, Func<List<object?>, object?>> funcs,
            HashSet<Var> memo, Func<Var?, string?, object?> free) : base(aliases, funcs)
        {
            _memo = memo;
            _free = free;
        }

        public override object? Eval(Expr e)
        {
            var x = AstOps.Unparen(e);
            if (x is BinOp b && b.Op == "or")
            {
                var l = AstOps.Unparen(b.Left);
                if (l is Index ix && AstOps.Unparen(ix.Obj) is Name n && n.Var is not null && _memo.Contains(n.Var))
                    return Eval(b.Right);
            }
            if (x is Paren p) return Eval(p.Expr);
            try { return base.Eval(e); }
            catch (NotConst)
            {
                var interp = new LuaInterpreter(_free);
                interp.Run(new List<Stat>(), new Env(null, new List<object?>()), 200000);
                try { return interp.Eval(e, new Env(null, new List<object?>())); }
                catch (Exception ex) when (ex is LuaError or BudgetEx or KeyNotFoundException or
                                           ArgumentException or NullReferenceException or
                                           InvalidOperationException or OverflowException or FormatException)
                {
                    throw new NotConst("interp: " + ex.Message);
                }
            }
        }
    }

    private static object? VarOf(Expr e)
    {
        e = AstOps.Unparen(e);
        if (e is Name n) return n.Var is not null ? n.Var : (object)("G\u0000" + n.Text);
        return null;
    }

    private static MemoInfo? MemoShape(Expr f)
    {
        if (f is not Function fn || fn.Body.Count != 2) return null;
        var s0 = fn.Body[0];
        var s1 = fn.Body[1];
        if (s0 is not Assign a || a.Targets.Count != 1 || a.Exprs.Count != 1) return null;
        if (a.Targets[0] is not Index tg || AstOps.Unparen(tg.Obj) is not Name || tg.Key is not Name) return null;
        if (s1 is not Return r || r.Exprs.Count != 1) return null;
        if (r.Exprs[0] is not Index rr || !Equals(VarOf(rr.Obj), VarOf(tg.Obj)) ||
            !Equals(VarOf(rr.Key), VarOf(tg.Key))) return null;
        var kv = ((Name)tg.Key).Var;
        int ki = fn.PVars.IndexOf(kv!);
        if (ki < 0) return null;
        return new MemoInfo(((Name)AstOps.Unparen(tg.Obj)).Var!, ki, a.Exprs[0]);
    }

    private static Func<List<object?>, object?> MakeMemoCallable(Function f, Expr expr, Dictionary<Var, string> aliases)
    {
        var ps = f.PVars;
        return args =>
        {
            var vals = new Dictionary<Var, object?>();
            for (int i = 0; i < ps.Count; i++) vals[ps[i]] = i < args.Count ? args[i] : null;
            return new VE(aliases, values: vals).Eval(expr);
        };
    }

    internal static bool ContainsCtrl(List<Stat> stats, Var s, int depth = 0)
    {
        foreach (var st in stats)
        {
            switch (st)
            {
                case Assign a:
                    foreach (var tg in a.Targets)
                        if (tg is Name n && ReferenceEquals(n.Var, s)) return true;
                    break;
                case CompoundAssign ca:
                    if (ca.Target is Name cn && ReferenceEquals(cn.Var, s)) return true;
                    break;
                case Return:
                    return true;
                case Continue:
                case Break:
                    if (depth == 0) return true;
                    break;
                case If nif:
                    foreach (var b in nif.Blocks) if (ContainsCtrl(b, s, depth)) return true;
                    if (nif.Orelse is not null && ContainsCtrl(nif.Orelse, s, depth)) return true;
                    break;
                case Do d:
                    if (ContainsCtrl(d.Body, s, depth)) return true;
                    break;
                case While or Repeat or NumFor or GenFor:
                    foreach (var b in AstOps.SubBlocks(st)) if (ContainsCtrl(b, s, depth + 1)) return true;
                    break;
            }
        }
        return false;
    }

    internal static bool WritesState(List<Stat> stats, Var s)
    {
        foreach (var st in stats)
        {
            if (st is Assign a)
                foreach (var tg in a.Targets)
                    if (tg is Name n && ReferenceEquals(n.Var, s)) return true;
            foreach (var b in AstOps.SubBlocks(st)) if (WritesState(b, s)) return true;
        }
        return false;
    }

    internal static List<Stat> BlockOf(Stat st)
    {
        switch (st)
        {
            case While w: return w.Body;
            case Repeat rp: return rp.Body;
            case NumFor nf: return nf.Body;
            case GenFor gf: return gf.Body;
            default: return new List<Stat>();
        }
    }

    internal static bool IsDispatchCond(Expr c, Var s)
    {
        c = AstOps.Unparen(c);
        while (c is UnOp u && u.Op == "not") c = AstOps.Unparen(u.Operand);
        if (c is BinOp b && b.Op is "<" or "<=" or ">" or ">=" or "==" or "~=")
        {
            var l = AstOps.Unparen(b.Left);
            var r = AstOps.Unparen(b.Right);
            if (l is Name ln && ReferenceEquals(ln.Var, s)) return true;
            if (r is Name rn && ReferenceEquals(rn.Var, s)) return true;
        }
        return false;
    }

    internal static bool IsDispatchIf(Stat st, Var s) =>
        st is If nif && nif.Tests.All(c => IsDispatchCond(c, s));

    private readonly record struct LoopMatch(Var S, Expr? End, List<Stat> Tree, string Kind);

    private static LoopMatch? MatchLoop(Stat st)
    {
        if (st is While w)
        {
            if (AstOps.Unparen(w.Cond) is TrueE && w.Body.Count == 1 && w.Body[0] is If wi && wi.Tests.Count > 0)
            {
                var c0 = AstOps.Unparen(wi.Tests[0]);
                if (c0 is BinOp b0 && b0.Op is "==" or "<" or "<=" or ">" or ">=" or "~=")
                {
                    var l = AstOps.Unparen(b0.Left);
                    var r = AstOps.Unparen(b0.Right);
                    Var? s = l is Name ln && ln.Var is not null ? ln.Var : r is Name rn && rn.Var is not null ? rn.Var : null;
                    if (s is not null && IsDispatchIf(wi, s)) return new LoopMatch(s, null, w.Body, "forever");
                }
            }
            if (AstOps.Unparen(w.Cond) is BinOp bc && bc.Op == "~=")
            {
                var l = AstOps.Unparen(bc.Left);
                var r = AstOps.Unparen(bc.Right);
                if (l is Name ln && ln.Var is not null) return new LoopMatch(ln.Var, r, w.Body, "while");
                if (r is Name rn && rn.Var is not null) return new LoopMatch(rn.Var, l, w.Body, "while");
            }
        }
        if (st is Repeat rp && AstOps.Unparen(rp.Cond) is BinOp rc && rc.Op == "==")
        {
            var l = AstOps.Unparen(rc.Left);
            var r = AstOps.Unparen(rc.Right);
            if (l is Name ln && ln.Var is not null) return new LoopMatch(ln.Var, r, rp.Body, "repeat");
            if (r is Name rn && rn.Var is not null) return new LoopMatch(rn.Var, l, rp.Body, "repeat");
        }
        return null;
    }

    private static CfgEntry BuildCfg(Dispatcher d, object? init, List<Stat> afterStats)
    {
        var after = new Block(new List<Stat>(afterStats), Term.End(), "after");
        var u = new Unflattener(d, after);
        var entry = u.BlockFor(init);
        while (true)
        {
            int before = u.NBlocks;
            u.ResolvePending(entry);
            if (u.NBlocks == before) break;
        }
        return new CfgEntry(entry, after);
    }

    internal static IEnumerable<Stat> IterRet(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            if (st is Return) yield return st;
            foreach (var b in AstOps.SubBlocks(st))
                foreach (var x in IterRet(b)) yield return x;
        }
    }

    private sealed class Pass
    {
        private readonly List<Stat> _chunk;
        private readonly AssignCounter _ac;
        private readonly Dictionary<Var, string> _aliases;
        private readonly Dictionary<Var, Func<List<object?>, object?>> _memos = new();
        private readonly HashSet<Var> _memoTables = new();

        public int Count { get; private set; }
        public List<string> Failures { get; } = new();

        public Pass(List<Stat> chunk)
        {
            _chunk = chunk;
            (_aliases, _ac) = FindAliases(chunk);
            CollectMemos(chunk);
        }

        private void CollectMemos(List<Stat> stats)
        {
            foreach (var st in stats)
            {
                if (st is Assign a)
                    for (int i = 0; i < a.Targets.Count && i < a.Exprs.Count; i++)
                    {
                        if (a.Targets[i] is not Name tg || tg.Var is null || a.Exprs[i] is not Function f) continue;
                        var ms = MemoShape(f);
                        if (ms is null || !_ac.Writes.TryGetValue(tg.Var, out var n) || n != 1) continue;
                        _memos[tg.Var] = MakeMemoCallable(f, ms.Value.Ex, _aliases);
                        _memoTables.Add(ms.Value.M);
                    }
                foreach (var b in AstOps.SubBlocks(st)) CollectMemos(b);
                foreach (var e in AstOps.StatExprs(st))
                    foreach (var f in IterFuncs(e)) CollectMemos(f.Body);
            }
        }

        private object? Free(Var? v, string? name)
        {
            if (name is not null)
            {
                var b = LuaInterpreter.BuiltinNamed(name);
                if (b is not null) return b;
                if (BuiltinRoots.Contains(name))
                {
                    var t = new LTable();
                    foreach (var n in AllBuiltinNames)
                        if (n.StartsWith(name + ".", StringComparison.Ordinal))
                            t.Set(n.Substring(name.Length + 1), LuaInterpreter.BuiltinNamed(n));
                    return t;
                }
                throw new NotConst("global " + name);
            }
            if (v is not null)
            {
                if (_aliases.TryGetValue(v, out var p))
                {
                    var b = LuaInterpreter.BuiltinNamed(p);
                    if (b is not null) return b;
                    if (BuiltinRoots.Contains(p)) return Free(null, p);
                    throw new NotConst("alias " + p);
                }
                if (_memos.TryGetValue(v, out var f)) return new Builtin(v.Name, a => new List<object?> { f(a) });
                throw new NotConst("free var");
            }
            throw new NotConst("name");
        }

        private VE Evaluator() => new E2(_aliases, _memos, _memoTables, Free);

        public void Run() => ProcessBlock(_chunk);

        private void ProcessFunctionsIn(List<Expr> exprs)
        {
            foreach (var e in exprs)
                foreach (var f in IterFuncs(e)) ProcessBlock(f.Body);
        }

        private void ProcessBlock(List<Stat> stats)
        {
            foreach (var st in stats)
            {
                ProcessFunctionsIn(AstOps.StatExprs(st));
                foreach (var b in AstOps.SubBlocks(st)) ProcessBlock(b);
            }
            int i = 0;
            while (i < stats.Count)
            {
                var m = MatchLoop(stats[i]);
                if (m is null)
                {
                    i++;
                    continue;
                }
                var s = m.Value.S;
                Expr? endE = m.Value.End;
                var tree = m.Value.Tree;
                string kind = m.Value.Kind;
                if (kind == "repeat" && tree.Count == 1 && tree[0] is While inner &&
                    AstOps.Unparen(inner.Cond) is TrueE && inner.Body.Count == 1 &&
                    IsDispatchIf(inner.Body[0], s))
                {
                    var cloned = Cfg.CloneStats(inner.Body);
                    if (BreaksToContinue(cloned)) tree = cloned;
                }
                if (!(tree.Count == 1 && IsDispatchIf(tree[0], s)))
                {
                    var ft = ClosureTableTree(stats, i, s, tree, kind);
                    if (ft is null)
                    {
                        i++;
                        continue;
                    }
                    tree = ft;
                }
                List<Stat> replacement;
                try { replacement = Unflatten(stats, i, s, endE, tree, kind); }
                catch (Exception ex) when (ex is CffError or StructError or NotConst)
                {
                    Failures.Add(ex.Message);
                    i++;
                    continue;
                }
                stats.Clear();
                stats.AddRange(replacement);
                Count++;
                ProcessBlock(stats);
                return;
            }
        }

        private List<Stat>? ClosureTableTree(List<Stat> stats, int i, Var s, List<Stat> body, string kind)
        {
            if (kind != "repeat" || body.Count != 1 || body[0] is not While wb ||
                AstOps.Unparen(wb.Cond) is not TrueE) return null;
            var wbody = wb.Body;
            if (wbody.Count != 2 || wbody[0] is not Assign a || wbody[1] is not If iff) return null;
            if (a.Targets.Count != 1 || a.Targets[0] is not Name || a.Exprs.Count != 1) return null;
            var h = ((Name)a.Targets[0]).Var;
            var ix = AstOps.Unparen(a.Exprs[0]);
            if (ix is not Index ixi || AstOps.Unparen(ixi.Key) is not Name kn || !ReferenceEquals(kn.Var, s)) return null;
            var tbl = AstOps.Unparen(ixi.Obj);
            if (tbl is not Name tn || tn.Var is null) return null;
            if (iff.Tests.Count == 0) return null;
            var c0 = AstOps.Unparen(iff.Tests[0]);
            var b0 = iff.Blocks[0];
            if (!(c0 is BinOp cb && cb.Op == "~=" && AstOps.Unparen(cb.Left) is Name hn &&
                  ReferenceEquals(hn.Var, h) && AstOps.Unparen(cb.Right) is Nil)) return null;
            if (b0.Count != 1 || b0[0] is not If bi || bi.Tests.Count != 1 || bi.Orelse is not null) return null;
            Table? tval = null;
            for (int j = i - 1; j >= 0; j--)
            {
                if (stats[j] is not Assign sa) continue;
                for (int k = 0; k < sa.Targets.Count && k < sa.Exprs.Count; k++)
                {
                    if (sa.Targets[k] is Name stn && ReferenceEquals(stn.Var, tn.Var) &&
                        AstOps.Unparen(sa.Exprs[k]) is Table tv) tval = tv;
                }
                if (tval is not null) break;
            }
            if (tval is null) return null;
            var clauses = new List<Expr>();
            var blocks = new List<List<Stat>>();
            foreach (var fld in tval.Fields)
            {
                var f = AstOps.Unparen((Expr)fld.Value);
                if (fld.Kind != "expr" || f is not Function ff || ff.Params.Count != 0) return null;
                var body2 = Cfg.CloneStats(ff.Body);
                if (!ReturnsToContinue(body2)) return null;
                clauses.Add(new BinOp("==", new Name(s.Name, s), (Expr)fld.Key!));
                blocks.Add(body2);
            }
            for (int k = 1; k < iff.Tests.Count; k++)
            {
                var b2 = Cfg.CloneStats(iff.Blocks[k]);
                if (!BreaksToContinue(b2)) return null;
                clauses.Add(iff.Tests[k]);
                blocks.Add(b2);
            }
            if (iff.Orelse is not null) return null;
            return new List<Stat> { new If(clauses, blocks, null) };
        }

        private bool BreaksToContinue(List<Stat> body)
        {
            for (int k = 0; k < body.Count; k++)
            {
                switch (body[k])
                {
                    case Break:
                        body[k] = new Continue();
                        break;
                    case If nif:
                        foreach (var b in nif.Blocks) if (!BreaksToContinue(b)) return false;
                        if (nif.Orelse is not null && !BreaksToContinue(nif.Orelse)) return false;
                        break;
                    case Do d:
                        if (!BreaksToContinue(d.Body)) return false;
                        break;
                    case Continue:
                        return false;
                }
            }
            return true;
        }

        private bool ReturnsToContinue(List<Stat> body, bool inLoop = false)
        {
            for (int k = 0; k < body.Count; k++)
            {
                switch (body[k])
                {
                    case Return:
                        if (inLoop) return false;
                        body[k] = new Continue();
                        break;
                    case While or Repeat or NumFor or GenFor:
                        foreach (var x in IterRet(BlockOf(body[k]))) if (x is Return) return false;
                        break;
                    case If nif:
                        foreach (var b in nif.Blocks) if (!ReturnsToContinue(b, inLoop)) return false;
                        if (nif.Orelse is not null && !ReturnsToContinue(nif.Orelse, inLoop)) return false;
                        break;
                    case Do d:
                        if (!ReturnsToContinue(d.Body, inLoop)) return false;
                        break;
                }
            }
            return true;
        }

        private List<Stat> Unflatten(List<Stat> stats, int i, Var s, Expr? endE, List<Stat> tree, string kind)
        {
            var ev = Evaluator();
            object? endValue = endE is not null ? ev.Eval(endE) : double.NaN;
            int initIdx = -1;
            for (int j = i - 1; j >= 0; j--)
            {
                if (stats[j] is Assign a && a.Targets.Any(t => t is Name n && ReferenceEquals(n.Var, s)))
                {
                    initIdx = j;
                    break;
                }
            }
            if (initIdx < 0) throw new CffError("no initial state");
            var isa = (Assign)stats[initIdx];
            object? initValue = null;
            var tg2 = new List<Expr>();
            var ex2 = new List<Expr>();
            for (int j = 0; j < isa.Targets.Count && j < isa.Exprs.Count; j++)
            {
                if (isa.Targets[j] is Name n && ReferenceEquals(n.Var, s)) initValue = ev.Eval(isa.Exprs[j]);
                else
                {
                    tg2.Add(isa.Targets[j]);
                    ex2.Add(isa.Exprs[j]);
                }
            }
            var disp = new Dispatcher(s, ev, endValue, tree, kind);
            var cfg = BuildCfg(disp, initValue, stats.GetRange(i + 1, stats.Count - i - 1));
            var body = Structure.Structure(cfg);
            var prefix = new List<Stat>(stats.GetRange(0, initIdx));
            if (tg2.Count > 0) prefix.Add(new Assign(tg2, ex2));
            prefix.AddRange(stats.GetRange(initIdx + 1, i - initIdx - 1));
            prefix.AddRange(body);
            return prefix;
        }
    }

    public static CffResult UnflattenChunk(List<Stat> chunk)
    {
        var p = new Pass(chunk);
        p.Run();
        return new CffResult { Count = p.Count, Failures = p.Failures };
    }
}
