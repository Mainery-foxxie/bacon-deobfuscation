#nullable enable
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Ast;

public static partial class AstOps
{
    public static void MapExprs(List<Stat> stats, Func<Expr, Expr?> fn)
    {
        foreach (var st in stats)
        {
            switch (st)
            {
                case Local l:
                    for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = fn(l.Exprs[i]) ?? l.Exprs[i];
                    break;
                case Assign a:
                    for (int i = 0; i < a.Targets.Count; i++) a.Targets[i] = fn(a.Targets[i]) ?? a.Targets[i];
                    for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = fn(a.Exprs[i]) ?? a.Exprs[i];
                    break;
                case CompoundAssign ca:
                    ca.Target = fn(ca.Target) ?? ca.Target;
                    ca.Expr = fn(ca.Expr) ?? ca.Expr;
                    break;
                case CallStat cs:
                    cs.Call = (Call)(fn(cs.Call) ?? cs.Call);
                    break;
                case Return r:
                    for (int i = 0; i < r.Exprs.Count; i++) r.Exprs[i] = fn(r.Exprs[i]) ?? r.Exprs[i];
                    break;
                case While w:
                    w.Cond = fn(w.Cond) ?? w.Cond;
                    break;
                case Repeat rp:
                    rp.Cond = fn(rp.Cond) ?? rp.Cond;
                    break;
                case If nif:
                    for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = fn(nif.Tests[i]) ?? nif.Tests[i];
                    break;
                case NumFor nf:
                    nf.Start = fn(nf.Start) ?? nf.Start;
                    nf.Stop = fn(nf.Stop) ?? nf.Stop;
                    if (nf.Step is not null) nf.Step = fn(nf.Step) ?? nf.Step;
                    break;
                case GenFor gf:
                    for (int i = 0; i < gf.Exprs.Count; i++) gf.Exprs[i] = fn(gf.Exprs[i]) ?? gf.Exprs[i];
                    break;
                case LocalFunction lf:
                    MapExprs(lf.Func.Body, fn);
                    break;
                case FunctionStat fs:
                    fs.Target = fn(fs.Target) ?? fs.Target;
                    MapExprs(fs.Func.Body, fn);
                    break;
            }
            foreach (var b in SubBlocks(st)) MapExprs(b, fn);
        }
    }

    public static Func<Expr, Expr?> WithFunctions(Func<Expr, Expr?> fn)
    {
        Func<Expr, Expr?>? rec = null;
        rec = e => WalkExpr(e, x =>
        {
            if (x is Function f) MapExprs(f.Body, rec!);
            return fn(x);
        });
        return rec;
    }
}
