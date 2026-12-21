#nullable enable
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Passes;

public sealed class Liveness
{
    private readonly HashSet<Var> _captured;
    private readonly Dictionary<Stat, HashSet<Var>> _after = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<List<Stat>, HashSet<Var>> _bin = new(ReferenceEqualityComparer.Instance);
    private Function? _cur;

    public Liveness(List<Stat> chunk, object? occ = null)
    {
        _captured = (HashSet<Var>?)occ?.GetType().GetField("Captured")?.GetValue(occ)
                    ?? new HashSet<Var>(ReferenceEqualityComparer.Instance);
        Func(chunk, null);
    }

    public HashSet<Var> After(Stat st) => _after.TryGetValue(st, out var s) ? new HashSet<Var>(s, ReferenceEqualityComparer.Instance) : new(ReferenceEqualityComparer.Instance);
    public HashSet<Var> BlockIn(List<Stat> b) => _bin.TryGetValue(b, out var s) ? new HashSet<Var>(s, ReferenceEqualityComparer.Instance) : new(ReferenceEqualityComparer.Instance);

    private void Func(List<Stat> body, Function? f)
    {
        var saved = _cur;
        _cur = f;
        Block(body, Empty(), null);
        _cur = saved;
    }

    private static HashSet<Var> Empty() => new(ReferenceEqualityComparer.Instance);

    private bool Tracked(Var v) => ReferenceEquals(v.Func, _cur) && !_captured.Contains(v);

    private HashSet<Var> Uses(List<Expr> exprs)
    {
        var o = Empty();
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
            foreach (var c in AstOps.ChildrenExprs(x)) stack.Push(c);
        }
        return o;
    }

    private static HashSet<Var> Minus(HashSet<Var> a, HashSet<Var> b)
    {
        var o = new HashSet<Var>(a, ReferenceEqualityComparer.Instance);
        o.ExceptWith(b);
        return o;
    }

    private static HashSet<Var> Union(HashSet<Var> a, HashSet<Var> b)
    {
        var o = new HashSet<Var>(a, ReferenceEqualityComparer.Instance);
        o.UnionWith(b);
        return o;
    }

    private static bool SetEq(HashSet<Var> a, HashSet<Var> b) => a.SetEquals(b);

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
                return ctx is null ? Empty() : ctx.Value.B;
            case Continue:
                return ctx is null ? Empty() : ctx.Value.C;
            case Local l:
            {
                var u = Uses(l.Exprs);
                var o = Minus(live, new HashSet<Var>(l.Vars.Where(v => v is not null), ReferenceEqualityComparer.Instance));
                o.UnionWith(u);
                return o;
            }
            case Assign a:
            {
                var u = Uses(a.Exprs);
                var kill = Empty();
                foreach (var t in a.Targets)
                {
                    if (t is Name nm)
                    {
                        if (nm.Var is not null) kill.Add(nm.Var);
                    }
                    else u.UnionWith(Uses(new List<Expr> { t }));
                }
                var o = Minus(live, kill);
                o.UnionWith(u);
                return o;
            }
            case CompoundAssign ca:
                return Union(live, Uses(new List<Expr> { ca.Target, ca.Expr }));
            case CallStat cs:
                return Union(live, Uses(new List<Expr> { cs.Call }));
            case LocalFunction lf:
                Func(lf.Func.Body, lf.Func);
                return Minus(live, new HashSet<Var>(lf.Vars.Where(v => v is not null), ReferenceEqualityComparer.Instance));
            case FunctionStat fs:
                Func(fs.Func.Body, fs.Func);
                if (fs.Target is Name ftn && ftn.Var is not null)
                    return Minus(live, new HashSet<Var> { ftn.Var });
                return Union(live, Uses(new List<Expr> { fs.Target }));
            case Do d:
                return Block(d.Body, live, ctx);
            case If nif:
            {
                var res = nif.Orelse is null ? live : Block(nif.Orelse, live, ctx);
                for (int i = nif.Blocks.Count - 1; i >= 0; i--)
                {
                    var u = i < nif.Tests.Count ? Uses(new List<Expr> { nif.Tests[i] }) : Empty();
                    res = Union(Union(u, Block(nif.Blocks[i], live, ctx)), res);
                }
                return res;
            }
            case While w:
            {
                var u = Uses(new List<Expr> { w.Cond });
                var head = Union(live, u);
                while (true)
                {
                    var bi = Block(w.Body, head, (live, head));
                    var nh = Union(Union(live, u), bi);
                    if (SetEq(nh, head)) return head;
                    head = nh;
                }
            }
            case Repeat rp:
            {
                var start = Empty();
                while (true)
                {
                    var condLive = Union(Union(live, Uses(new List<Expr> { rp.Cond })), start);
                    var bi = Block(rp.Body, condLive, (live, condLive));
                    if (SetEq(bi, start)) return bi;
                    start = bi;
                }
            }
            case NumFor nf:
            case GenFor gf:
            {
                var loopVars = st is NumFor n
                    ? new HashSet<Var>(n.Vars.Where(v => v is not null), ReferenceEqualityComparer.Instance)
                    : new HashSet<Var>(((GenFor)st).Vars.Where(v => v is not null), ReferenceEqualityComparer.Instance);
                var head = new HashSet<Var>(live, ReferenceEqualityComparer.Instance);
                var body = st is NumFor nn ? nn.Body : ((GenFor)st).Body;
                while (true)
                {
                    var bi = Block(body, head, (live, head));
                    var nh = Union(live, Minus(bi, loopVars));
                    if (SetEq(nh, head)) break;
                    head = nh;
                }
                var exprs = st is NumFor n2
                    ? new List<Expr> { n2.Start, n2.Stop }.Concat(n2.Step is null ? Array.Empty<Expr>() : new[] { n2.Step }).ToList()
                    : ((GenFor)st).Exprs;
                return Union(head, Uses(exprs));
            }
            default:
                return new HashSet<Var>(live, ReferenceEqualityComparer.Instance);
        }
    }
}
