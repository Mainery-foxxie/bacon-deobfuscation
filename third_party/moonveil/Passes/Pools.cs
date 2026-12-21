#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Eval;

namespace MoonVeil.Core.Passes;

public static class Pools
{
    public static int Inline(List<Stat> chunk)
    {
        int count = 0;
        AstOps.MapExprs(chunk, AstOps.WithFunctions(x =>
        {
            if (x is not Call call) return null;
            var f = AstOps.Unparen(call.Func);
            if (f is not Function fn || fn.Params.Count == 0 || call.Args.Count == 0) return null;
            var tb = AstOps.Unparen(call.Args[0]);
            if (tb is not Table poolTable) return null;
            var P = fn.PVars.Count > 0 ? fn.PVars[0] : null!;
            var getters = new Dictionary<Var, double?>(ReferenceEqualityComparer.Instance);
            var order = new List<Var>();
            var gdefs = new Dictionary<Var, Stat>(ReferenceEqualityComparer.Instance);
            foreach (var st in fn.Body)
            {
                var (gv, gf) = GetterDef(st);
                if (gv is null || gf is null) continue;
                double? off = GetterOffset(gf, P);
                if (off is null) continue;
                if (getters.ContainsKey(gv)) getters[gv] = null;
                else
                {
                    getters[gv] = off;
                    order.Add(gv);
                    gdefs[gv] = st;
                }
            }
            foreach (var v in order.ToList()) if (getters[v] is null) getters.Remove(v);
            if (getters.Count == 0) return null;
            var reassigned = new HashSet<Var>(ReferenceEqualityComparer.Instance);
            foreach (var st in Fold.IterStats(fn.Body))
                if (st is Assign a)
                    foreach (var tg in a.Targets)
                        if (tg is Name nm && nm.Var is not null && getters.ContainsKey(nm.Var) && !ReferenceEquals(gdefs[nm.Var], st))
                            reassigned.Add(nm.Var);
            foreach (var v in reassigned) getters.Remove(v);
            if (getters.Count == 0) return null;
            Dictionary<object, object?> pool;
            try { pool = TableDict(FoldTable(poolTable)); }
            catch (NotConst) { return null; }
            AstOps.MapExprs(fn.Body, AstOps.WithFunctions(y =>
            {
                if (y is not Call c) return null;
                var g = AstOps.Unparen(c.Func);
                if (g is not Name gn || gn.Var is null || !getters.TryGetValue(gn.Var, out double? off) || c.Args.Count != 1) return null;
                var kv = AstOps.NumVal(Fold.ArithExpr(c.Args[0]) ?? c.Args[0]);
                if (kv is null) return null;
                object key = Fold.KeyVal(LuaValues.Arith("+", kv.Value, off!.Value));
                if (!PoolGet(pool, key, out object? pv)) return new Nil();
                count++;
                return Evaluator.ValueToExpr(pv);
            }));
            var newBody = new List<Stat>();
            foreach (var st in fn.Body)
            {
                var (gv, _) = GetterDef(st);
                if (gv is not null && getters.ContainsKey(gv) && ReferenceEquals(gdefs[gv], st))
                {
                    int refs = 0;
                    foreach (var other in fn.Body)
                        if (!ReferenceEquals(other, st)) refs += CountRefs(new List<Stat> { other }, gv);
                    if (refs <= 0) continue;
                }
                newBody.Add(st);
            }
            fn.Body = newBody;
            if (CountRefs(fn.Body, P) == 0)
            {
                fn.Params.RemoveAt(0);
                if (fn.PVars.Count > 0) fn.PVars.RemoveAt(0);
                call.Args.RemoveAt(0);
            }
            return null;
        }));
        InlineTrivialIife(chunk);
        return count;
    }

    private static object PoolKey(object key)
    {
        if (key is bool b) return b ? 1L : 0L;
        if (key is float f) key = (double)f;
        return Fold.KeyVal(key);
    }

    private static bool PoolGet(Dictionary<object, object?> pool, object key, out object? val)
    {
        key = PoolKey(key);
        if (pool.TryGetValue(key, out val)) return true;
        if (key is double d && double.IsFinite(d) && d == Math.Floor(d))
            return pool.TryGetValue((long)d, out val);
        if (key is long l)
            return pool.TryGetValue((double)l, out val);
        if (key is float f)
        {
            if (pool.TryGetValue((double)f, out val)) return true;
            if (double.IsFinite(f) && f == Math.Floor(f)) return pool.TryGetValue((long)f, out val);
        }
        val = null;
        return false;
    }

    private static (Var?, Function?) GetterDef(Stat st)
    {
        switch (st)
        {
            case LocalFunction lf:
                return (lf.Vars.Count > 0 ? lf.Vars[0] : null, lf.Func);
            case Local l when l.Vars.Count == 1 && l.Exprs.Count == 1 && AstOps.Unparen(l.Exprs[0]) is Function f:
                return (l.Vars[0], f);
            case Assign a when a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Targets[0] is Name nm && nm.Var is not null && AstOps.Unparen(a.Exprs[0]) is Function g:
                return (nm.Var, g);
            default:
                return (null, null);
        }
    }

    private static double? GetterOffset(object def, Var P)
    {
        var f = def as Function;
        if (f is null && def is LocalFunction lf) f = lf.Func;
        if (f is null || f.Params.Count != 1 || f.IsVararg || f.Body.Count != 1 || f.Body[0] is not Return ret) return null;
        if (ret.Exprs.Count != 1 || AstOps.Unparen(ret.Exprs[0]) is not Index ix) return null;
        if (AstOps.Unparen(ix.Obj) is not Name on || !ReferenceEquals(on.Var, P)) return null;
        var k = AstOps.Unparen(ix.Key);
        var pv = f.PVars.Count > 0 ? f.PVars[0] : null!;
        if (k is Name kn && ReferenceEquals(kn.Var, pv)) return 0;
        if (k is BinOp b && b.Op is "+" or "-" && AstOps.Unparen(b.Left) is Name ln && ReferenceEquals(ln.Var, pv))
        {
            var c = AstOps.NumVal(Fold.ArithExpr(b.Right) ?? b.Right);
            if (c is null) return null;
            return b.Op == "+" ? c.Value : -c.Value;
        }
        return null;
    }

    private static int CountRefs(List<Stat> stats, Var v)
    {
        int n = 0;
        foreach (var e in AstOps.IterNodes(stats)) if (e is Name nm && ReferenceEquals(nm.Var, v)) n++;
        return n;
    }

    private static Table FoldTable(Table tb)
    {
        for (int i = 0; i < tb.Fields.Count; i++)
        {
            var f = tb.Fields[i];
            tb.Fields[i] = new TableField(f.Kind,
                f.Kind == "expr" && f.Key is not null ? Fold.ArithExpr((Expr)f.Key) ?? (Expr)f.Key : f.Key,
                Fold.ArithExpr((Expr)f.Value) ?? (Expr)f.Value);
        }
        return tb;
    }

    private static Dictionary<object, object?> TableDict(Table tb)
    {
        var d = new Dictionary<object, object?>();
        long n = 1;
        foreach (var f in tb.Fields)
        {
            if (f.Kind == "pos")
            {
                d[n] = Fold.ConstValue((Expr)f.Value);
                n++;
            }
            else
            {
                object? kv = f.Kind == "expr" ? Fold.ConstValue((Expr)f.Key!) : ((Ast.String)f.Key!).Value;
                d[PoolKey(kv!)] = Fold.ConstValue((Expr)f.Value);
            }
        }
        return d;
    }

    public static void Rehome(List<Stat> stats, Function old, Function now)
    {
        void FixVar(Var? v) { if (v is not null && ReferenceEquals(v.Func, old)) v.Func = now; }
        foreach (var node in AstOps.IterNodes(stats))
        {
            if (node is Name n) FixVar(n.Var);
            else if (node is Function fn) foreach (var p in fn.PVars) FixVar(p);
        }
        foreach (var st in Fold.IterStats(stats))
        {
            switch (st)
            {
                case Local l: foreach (var v in l.Vars) FixVar(v); break;
                case NumFor nf: foreach (var v in nf.Vars) FixVar(v); break;
                case GenFor gf: foreach (var v in gf.Vars) FixVar(v); break;
                case LocalFunction lf: foreach (var v in lf.Vars) FixVar(v); break;
            }
        }
    }

    private static void InlineTrivialIife(List<Stat> chunk)
    {
        foreach (var st in Fold.IterStats(chunk))
        {
            foreach (var e in AstOps.StatExprs(st))
                foreach (var f in Fold.FuncsIn(e)) FixBody(f.Body, f);
            if (st is LocalFunction lf) FixBody(lf.Func.Body, lf.Func);
        }
    }

    private static void FixBody(List<Stat> body, Function owner)
    {
        while (body.Count == 1 && body[0] is Return ret && ret.Exprs.Count == 1)
        {
            var c = ret.Exprs[0];
            if (c is not Call call || call.Args.Count > 0) break;
            var g = AstOps.Unparen(call.Func);
            if (g is not Function fn || fn.Params.Count > 0 || fn.IsVararg) break;
            Rehome(fn.Body, fn, owner);
            body.Clear();
            body.AddRange(fn.Body);
        }
    }
}
