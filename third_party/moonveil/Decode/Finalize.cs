#nullable enable
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Decode;

public sealed class FinalizeError : Exception
{
    public FinalizeError(string msg) : base(msg) { }
}

public static class Finalize
{
    private static readonly HashSet<string> SingleRetFuncs = new()
    {
        "tonumber", "tostring", "type", "typeof", "rawget", "rawequal", "rawlen", "setmetatable", "getmetatable",
        "tick", "time", "os.time", "os.clock", "math.floor", "math.ceil", "math.abs", "math.max", "math.min",
        "math.random", "math.sqrt", "math.clamp", "math.sign", "math.round", "math.rad", "math.deg", "math.sin",
        "math.cos", "math.tan", "math.atan2", "math.atan", "math.exp", "math.log", "math.pow", "math.noise",
        "string.len", "string.lower", "string.upper", "string.rep", "string.sub", "string.format",
        "string.reverse", "table.concat", "table.create", "table.find", "table.clone", "Instance.new",
        "Vector3.new", "Vector2.new", "CFrame.new", "Color3.new", "Color3.fromRGB", "Color3.fromHSV", "UDim2.new",
        "UDim2.fromOffset", "UDim2.fromScale", "UDim.new", "TweenInfo.new", "BrickColor.new", "NumberRange.new",
        "ColorSequence.new", "NumberSequence.new", "Ray.new", "Rect.new"
    };

    private static readonly HashSet<string> SingleRetMethods = new()
    {
        "GetService", "FindFirstChild", "FindFirstChildOfClass", "FindFirstChildWhichIsA", "FindFirstAncestor",
        "FindFirstAncestorOfClass", "FindFirstAncestorWhichIsA", "WaitForChild", "IsA", "Clone", "GetChildren",
        "GetDescendants", "GetPlayers", "GetAttribute", "GetMouse", "IsDescendantOf", "IsAncestorOf", "GetFullName"
    };

    public static List<Stat> Run(List<Stat> body)
    {
        List<Stat> lowered = LowerBlock(body);
        HashSet<Var> owned = new();
        foreach (Stat st in lowered)
            foreach (Node n in AstOps.IterNodes(new List<Stat> { st }))
                if (n is Name nm && nm.Var is Var v && v.Kind == "web") owned.Add(v);
        Declare(lowered, new HashSet<Var>(), new Dictionary<Var, HashSet<Stat>>(RefComparer<Var>.Instance), owned);
        StripParensStats(lowered);
        return lowered;
    }

    public static Expr LowerExpr(Expr e) => AstOps.WalkExpr(e, x => x is Closure cl ? cl.Func : null);

    public static List<Stat> LowerBlock(List<Stat> stats)
    {
        List<Stat> outp = new();
        foreach (Stat st0 in stats)
        {
            Stat st = st0;
            switch (st)
            {
                case MultiAssign ma:
                    st = new Assign(new List<Expr>(ma.Targets), new List<Expr> { ma.Expr });
                    break;
                case SetList sl:
                {
                    if (sl.Values.Count > 0 && sl.Values[^1] is Call or Method or Vararg)
                    {
                        for (int k = 0; k < sl.Values.Count - 1; k++)
                            outp.Add(new Assign(new List<Expr> { new Index(sl.Table, new Number(sl.Index + k)) },
                                new List<Expr> { sl.Values[k] }));
                        throw new FinalizeError("SETLIST with open tail outside a constructor");
                    }
                    if (sl.Values.Count == 0) continue;
                    List<Expr> tg = new();
                    List<Expr> vals = new();
                    for (int k = 0; k < sl.Values.Count; k++)
                    {
                        tg.Add(new Index(sl.Table, new Number(sl.Index + k)));
                        vals.Add(sl.Values[k]);
                    }
                    st = new Assign(tg, vals);
                    break;
                }
                case ForNumPrep:
                case ForInPrep:
                case LoopVars: throw new FinalizeError("stray loop IR node");
                case Close: continue;
            }
            switch (st)
            {
                case Assign a:
                    for (int i = 0; i < a.Targets.Count; i++) a.Targets[i] = AstOps.WalkExpr(a.Targets[i], ClosureFn);
                    for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = LowerExpr(a.Exprs[i]);
                    break;
                case Local l:
                    for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = LowerExpr(l.Exprs[i]);
                    break;
                case CallStat cs: cs.Call = (Call)LowerExpr(cs.Call); break;
                case Return ret:
                    for (int i = 0; i < ret.Exprs.Count; i++) ret.Exprs[i] = LowerExpr(ret.Exprs[i]);
                    break;
                case If nif:
                    for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = LowerExpr(nif.Tests[i]);
                    for (int i = 0; i < nif.Blocks.Count; i++) nif.Blocks[i] = LowerBlock(nif.Blocks[i]);
                    if (nif.Orelse is not null) nif.Orelse = LowerBlock(nif.Orelse);
                    break;
                case While w:
                    w.Cond = LowerExpr(w.Cond);
                    w.Body = LowerBlock(w.Body);
                    break;
                case Repeat rp:
                    rp.Cond = LowerExpr(rp.Cond);
                    rp.Body = LowerBlock(rp.Body);
                    break;
                case NumFor nf:
                    nf.Start = LowerExpr(nf.Start);
                    nf.Stop = LowerExpr(nf.Stop);
                    if (nf.Step is not null) nf.Step = LowerExpr(nf.Step);
                    nf.Body = LowerBlock(nf.Body);
                    break;
                case GenFor gf:
                    for (int i = 0; i < gf.Exprs.Count; i++) gf.Exprs[i] = LowerExpr(gf.Exprs[i]);
                    gf.Body = LowerBlock(gf.Body);
                    break;
                case Do d: d.Body = LowerBlock(d.Body); break;
            }
            outp.Add(st);
        }
        return outp;
    }

    private static Expr? ClosureFn(Node x) => x is Closure cl ? cl.Func : null;

    public static void OccExpr(Expr e, HashSet<Var> outp)
    {
        foreach (Node x in AstOps.IterNodes(new List<Stat> { new Return(new List<Expr> { e }) }))
            if (x is Name n && n.Var is Var v && VarMeta.Tracked(v, FlowOps.CurrentOwner)) outp.Add(v);
    }

    public static HashSet<Var> OccStat(Stat st, Dictionary<Stat, HashSet<Var>> cache)
    {
        if (cache.TryGetValue(st, out HashSet<Var>? cached)) return cached;
        HashSet<Var> outp = new();
        foreach (Expr e in AstOps.StatExprs(st)) OccExpr(e, outp);
        if (st is Local l)
            foreach (Var v in l.Vars)
                if (VarMeta.Tracked(v, FlowOps.CurrentOwner)) outp.Add(v);
        if (st is NumFor nf && nf.Vars.Count > 0) outp.Add(nf.Vars[0]);
        if (st is GenFor gf)
            foreach (Var v in gf.Vars) outp.Add(v);
        foreach (List<Stat> b in AstOps.SubBlocks(st))
            foreach (Stat s2 in b) outp.UnionWith(OccStat(s2, cache));
        cache[st] = outp;
        return outp;
    }

    private static HashSet<Var> OwnOcc(Stat st)
    {
        HashSet<Var> outp = new();
        switch (st)
        {
            case If nif:
                foreach (Expr c in nif.Tests) OccExpr(c, outp);
                break;
            case While w: OccExpr(w.Cond, outp); break;
            case Repeat rp: OccExpr(rp.Cond, outp); break;
            case NumFor nf:
                if (nf.Start is not null) OccExpr(nf.Start, outp);
                if (nf.Stop is not null) OccExpr(nf.Stop, outp);
                if (nf.Step is not null) OccExpr(nf.Step, outp);
                break;
            case GenFor gf:
                foreach (Expr e in gf.Exprs) OccExpr(e, outp);
                break;
            case Do:
                break;
            default:
                foreach (Expr e in AstOps.StatExprs(st)) OccExpr(e, outp);
                break;
        }
        return outp;
    }

    public static void Declare(List<Stat> body, HashSet<Var> @params, Dictionary<Var, HashSet<Stat>> carriedLoops, HashSet<Var>? owned = null)
    {
        Dictionary<Stat, HashSet<Var>> cache = new(RefComparer<Stat>.Instance);
        HashSet<Var> allv = new();
        foreach (Stat st in body) allv.UnionWith(OccStat(st, cache));
        HashSet<Var> loopvars = new();
        CollectLoopvars(body, loopvars);
        HashSet<Var> todo = new();
        foreach (Var v in allv)
            if (!@params.Contains(v) && !loopvars.Contains(v) && (owned is null || owned.Contains(v))) todo.Add(v);
        Place(body, todo, cache, carriedLoops);
    }

    private static void CollectLoopvars(List<Stat> stats, HashSet<Var> outp)
    {
        foreach (Stat st in stats)
        {
            if (st is NumFor nf && nf.Vars.Count > 0) outp.Add(nf.Vars[0]);
            if (st is GenFor gf)
                foreach (Var v in gf.Vars) outp.Add(v);
            foreach (List<Stat> b in AstOps.SubBlocks(st)) CollectLoopvars(b, outp);
            foreach (Expr e in AstOps.StatExprs(st))
                foreach (Function f in Funcs(e)) CollectLoopvars(f.Body, outp);
        }
    }

    private static List<Function> Funcs(Expr e)
    {
        List<Function> outp = new();
        Stack<Node> stack = new();
        stack.Push(e);
        while (stack.Count > 0)
        {
            Node x = stack.Pop();
            if (x is Function f) { outp.Add(f); continue; }
            if (x is Closure) continue;
            foreach (Node c in AstOps.ChildrenExprs((Expr)x)) stack.Push(c);
        }
        return outp;
    }

    private static Local MkLocal(List<Var> vs, List<Expr> exprs)
    {
        return new Local(vs.Select(v => v.Name).ToList(), exprs, new List<string?>(), new List<Var>(vs));
    }

    private static void Place(List<Stat> stats, HashSet<Var> todo, Dictionary<Stat, HashSet<Var>> cache, Dictionary<Var, HashSet<Stat>> carried)
    {
        Dictionary<List<Stat>, HashSet<Var>> push = new(RefComparer<List<Stat>>.Instance);
        Dictionary<int, List<Var>> declAt = new();
        foreach (Var v in todo.OrderBy(v => v.Id))
        {
            List<int> idxs = new();
            for (int i = 0; i < stats.Count; i++)
                if (OccStat(stats[i], cache).Contains(v)) idxs.Add(i);
            if (idxs.Count == 0) continue;
            int first = idxs[0];
            Stat st = stats[first];
            if (idxs.Count == 1 && AstOps.SubBlocks(st).Count > 0 && !OwnOcc(st).Contains(v) && st is not Repeat)
            {
                List<List<Stat>> blocks = AstOps.SubBlocks(st).Where(b => b.Any(s2 => OccStat(s2, cache).Contains(v))).ToList();
                bool isCarried = carried.TryGetValue(v, out HashSet<Stat>? set) && set.Contains(st);
                if (blocks.Count == 1 && !isCarried)
                {
                    if (!push.TryGetValue(blocks[0], out HashSet<Var>? ps))
                    {
                        ps = new HashSet<Var>();
                        push[blocks[0]] = ps;
                    }
                    ps.Add(v);
                    continue;
                }
            }
            if (idxs.Count == 1 && st is Repeat rp && !OwnOcc(st).Contains(v))
            {
                bool isCarried = carried.TryGetValue(v, out HashSet<Stat>? set2) && set2.Contains(st);
                if (!isCarried)
                {
                    if (!push.TryGetValue(rp.Body, out HashSet<Var>? ps))
                    {
                        ps = new HashSet<Var>();
                        push[rp.Body] = ps;
                    }
                    ps.Add(v);
                    continue;
                }
            }
            if (idxs.Count == 1 && st is Repeat rp2)
            {
                bool isCarried = carried.TryGetValue(v, out HashSet<Stat>? set3) && set3.Contains(st);
                if (!isCarried)
                {
                    if (!push.TryGetValue(rp2.Body, out HashSet<Var>? ps))
                    {
                        ps = new HashSet<Var>();
                        push[rp2.Body] = ps;
                    }
                    ps.Add(v);
                    continue;
                }
            }
            if (!declAt.TryGetValue(first, out List<Var>? vs))
            {
                vs = new List<Var>();
                declAt[first] = vs;
            }
            vs.Add(v);
        }
        foreach (Stat st in stats)
            foreach (List<Stat> b in AstOps.SubBlocks(st))
                if (push.TryGetValue(b, out HashSet<Var>? pv)) Place(b, pv, cache, carried);
        if (declAt.Count == 0) return;
        List<Stat> outp = new();
        for (int i = 0; i < stats.Count; i++)
        {
            Stat st = stats[i];
            if (declAt.TryGetValue(i, out List<Var>? vs))
            {
                List<Var> sorted = vs.OrderBy(v => v.Id).ToList();
                if (st is Assign a && a.Targets.All(t => t is Name))
                {
                    List<Var> tvars = a.Targets.Cast<Name>().Select(n => n.Var!).ToList();
                    HashSet<Var> rhs = new();
                    foreach (Expr e in a.Exprs) OccExpr(e, rhs);
                    HashSet<Var> tvset = tvars.ToHashSet();
                    if (tvset.IsSubsetOf(sorted) && !rhs.Overlaps(tvset) && tvset.Count == tvars.Count && sorted.ToHashSet().IsSupersetOf(tvset))
                    {
                        List<Var> rest = sorted.Where(v => !tvset.Contains(v)).ToList();
                        if (rest.Count > 0) outp.Add(MkLocal(rest, new List<Expr>()));
                        outp.Add(MkLocal(tvars, a.Exprs));
                        continue;
                    }
                }
                outp.Add(MkLocal(sorted, new List<Expr>()));
            }
            outp.Add(st);
        }
        stats.Clear();
        stats.AddRange(outp);
    }

    public static void StripParensStats(List<Stat> stats)
    {
        foreach (Stat st in stats)
        {
            switch (st)
            {
                case Assign a:
                {
                    bool multiOk = a.Targets.Count > a.Exprs.Count;
                    for (int k = 0; k < a.Exprs.Count; k++) a.Exprs[k] = Sp(a.Exprs[k], k == a.Exprs.Count - 1 && multiOk);
                    for (int k = 0; k < a.Targets.Count; k++) a.Targets[k] = Sp(a.Targets[k], false);
                    break;
                }
                case Local l:
                {
                    bool multiOk = l.Names.Count > l.Exprs.Count;
                    for (int k = 0; k < l.Exprs.Count; k++) l.Exprs[k] = Sp(l.Exprs[k], k == l.Exprs.Count - 1 && multiOk);
                    break;
                }
                case CallStat cs: cs.Call = (Call)SpInner(cs.Call); break;
                case Return ret:
                    for (int k = 0; k < ret.Exprs.Count; k++) ret.Exprs[k] = Sp(ret.Exprs[k], k == ret.Exprs.Count - 1);
                    break;
                case If nif:
                    for (int k = 0; k < nif.Tests.Count; k++) nif.Tests[k] = Sp(nif.Tests[k], false);
                    break;
                case While w: w.Cond = Sp(w.Cond, false); break;
                case Repeat rp: rp.Cond = Sp(rp.Cond, false); break;
                case NumFor nf:
                    nf.Start = Sp(nf.Start, false);
                    nf.Stop = Sp(nf.Stop, false);
                    if (nf.Step is not null) nf.Step = Sp(nf.Step, false);
                    break;
                case GenFor gf:
                    for (int k = 0; k < gf.Exprs.Count; k++) gf.Exprs[k] = Sp(gf.Exprs[k], k == gf.Exprs.Count - 1);
                    break;
                case LocalFunction lf: StripParensStats(lf.Func.Body); break;
                case FunctionStat fs: StripParensStats(fs.Func.Body); break;
                case CompoundAssign ca: ca.Expr = Sp(ca.Expr, false); break;
            }
            foreach (List<Stat> b in AstOps.SubBlocks(st)) StripParensStats(b);
        }
    }

    private static bool SingleRet(Expr c)
    {
        if (c is Method m) return SingleRetMethods.Contains(m.Name);
        if (c is Call call)
        {
            if (call.Func is Name n && n.Var is null) return SingleRetFuncs.Contains(n.Text);
            if (call.Func is Index ix && ix.Obj is Name obj && obj.Var is null && ix.Key is String key)
                return SingleRetFuncs.Contains(obj.Text + "." + key.Value);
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
                if (c.Func is Paren fp && fp.Expr is not Call and not Method) fp.Expr = SpInner(fp.Expr);
                else c.Func = Sp(c.Func, false);
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = Sp(c.Args[i], i == c.Args.Count - 1);
                return e;
            case Method m:
                m.Obj = m.Obj is Paren mp && mp.Expr is Call or Method ? Sp(mp.Expr, false) : SpInner(m.Obj);
                for (int i = 0; i < m.Args.Count; i++) m.Args[i] = Sp(m.Args[i], i == m.Args.Count - 1);
                return e;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    TableField f = t.Fields[i];
                    t.Fields[i] = new TableField(f.Kind, f.Kind == "expr" && f.Key is Expr k ? Sp(k, false) : f.Key,
                        Sp((Expr)f.Value, f.Kind == "pos" && i == t.Fields.Count - 1));
                }
                return e;
            case Ast.Index ix:
                ix.Obj = ix.Obj is Paren op && op.Expr is Call or Method ? Sp(op.Expr, false) : SpInner(ix.Obj);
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
                if (p.Expr is Call or Method or Vararg) { p.Expr = SpInner(p.Expr); return e; }
                return SpInner(p.Expr);
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = Sp(ie.Conds[i], false);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = Sp(ie.Values[i], false);
                if (ie.Orelse is not null) ie.Orelse = Sp(ie.Orelse, false);
                return e;
            default: return e;
        }
    }
}
