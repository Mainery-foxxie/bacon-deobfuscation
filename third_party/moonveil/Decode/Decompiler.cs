#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Vm;

namespace MoonVeil.Core.Decode;

public sealed class DecompileError : Exception
{
    public DecompileError(string msg) : base(msg) { }
}

public sealed class UF
{
    private readonly int[] _p;
    public UF(int n) { _p = new int[n]; for (int i = 0; i < n; i++) _p[i] = i; }
    public int Find(int x)
    {
        while (_p[x] != x) { _p[x] = _p[_p[x]]; x = _p[x]; }
        return x;
    }
    public void Union(int a, int b)
    {
        a = Find(a);
        b = Find(b);
        if (a != b) _p[b] = a;
    }
}

public static partial class Decompiler
{
    public static List<Stat> Run(Proto p) => Run(p, new List<Var>());

    public static List<Stat> Run(Proto p, List<Var> upvars)
    {
        FuncDecompiler fd = new(p, upvars, null, null);
        (Function func, _) = fd.Run();
        return func.Body;
    }

    public static List<Stat> Run(PyMap p, VMSpec spec)
    {
        return Run(Decode.DecodeProto(spec, p, new List<object>()));
    }

    public static Expr IfExpr(Expr c, Expr t, Expr f) => new IfExpr(new List<Expr> { c }, new List<Expr> { t }, f);

    public static void RewriteStmtExprs(Stat st, Func<Expr, Expr?> fn)
    {
        switch (st)
        {
            case Assign a:
                for (int i = 0; i < a.Targets.Count; i++) a.Targets[i] = AstOps.WalkExpr(a.Targets[i], fn);
                for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = AstOps.WalkExpr(a.Exprs[i], fn);
                break;
            case Local l:
                for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = AstOps.WalkExpr(l.Exprs[i], fn);
                break;
            case MultiAssign ma: ma.Expr = AstOps.WalkExpr(ma.Expr, fn); break;
            case CallStat cs: cs.Call = (Call)AstOps.WalkExpr(cs.Call, fn); break;
            case SetList sl:
                sl.Table = AstOps.WalkExpr(sl.Table, fn);
                for (int i = 0; i < sl.Values.Count; i++) sl.Values[i] = AstOps.WalkExpr(sl.Values[i], fn);
                break;
            case ForNumPrep fp:
                fp.Start = AstOps.WalkExpr(fp.Start, fn);
                fp.Stop = AstOps.WalkExpr(fp.Stop, fn);
                fp.Step = AstOps.WalkExpr(fp.Step, fn);
                break;
            case ForInPrep fp:
                for (int i = 0; i < fp.Exprs.Count; i++) fp.Exprs[i] = AstOps.WalkExpr(fp.Exprs[i], fn);
                break;
        }
    }

    public static Term RewriteTerm(Term t, Func<Expr, Expr?> fn)
    {
        if (t.Kind == "cond") return Term.Branch(AstOps.WalkExpr(t.Cond!, fn), t.T!, t.F!);
        if (t.Kind == "ret") return Term.Ret(t.Vals.Select(e => AstOps.WalkExpr(e, fn)).ToList());
        return t;
    }

    public static Expr WalkClosures(Expr e, Func<Expr, Expr?> fn)
    {
        Expr Visit(Expr x)
        {
            if (x is Closure cl)
                for (int i = 0; i < cl.Captures.Count; i++)
                {
                    Cap cap = cl.Captures[i];
                    if ((cap.Kind == "val" || cap.Kind == "ref") && cap.Node is Expr nm)
                        if (fn(nm) is Expr rep) cap.Node = rep;
                }
            return fn(x) ?? x;
        }
        return AstOps.WalkExpr(e, Visit);
    }

    public static (Var, bool)? CondVar(Expr? c)
    {
        bool neg = false;
        while (c is UnOp u && u.Op == "not") { c = u.Operand; neg = !neg; }
        if (c is Name n && FlowOps.Tracked(n.Var)) return (n.Var!, neg);
        return null;
    }

    public static bool Mentions(Expr e, Var v)
    {
        foreach (Node x in AstOps.IterNodes(new List<Stat> { new Return(new List<Expr> { e }) }))
            if (x is Name n && ReferenceEquals(n.Var, v)) return true;
        Stack<object> stack = new();
        stack.Push(e);
        while (stack.Count > 0)
        {
            object x = stack.Pop();
            if (x is Closure cl)
            {
                foreach (Cap cap in cl.Captures)
                    if ((cap.Kind == "val" || cap.Kind == "ref") && cap.Node is Name nm && ReferenceEquals(nm.Var, v)) return true;
            }
            else if (x is Expr ex)
                foreach (Node c in AstOps.ChildrenExprs(ex)) stack.Push(c);
        }
        return false;
    }

    public static bool IsValueNode(Block x, Var? v)
    {
        if (x.Stats.Count != 1) return false;
        if (x.Stats[0] is not Assign a || a.Targets.Count != 1 || a.Targets[0] is not Name tn
            || !FlowOps.Tracked(tn.Var) || a.Exprs.Count != 1) return false;
        Var tv = tn.Var!;
        if (v is not null && !ReferenceEquals(tv, v)) return false;
        if (Mentions(a.Exprs[0], tv)) return false;
        Term? t = x.Term;
        if (t is null) return false;
        if (t.Kind == "goto") return true;
        if (t.Kind == "cond")
        {
            (Var, bool)? cv = Decompiler.CondVar(t.Cond);
            return cv is not null && ReferenceEquals(cv.Value.Item1, tv);
        }
        return false;
    }

    public static bool IsComparison(Expr c)
    {
        if (c is UnOp u && u.Op == "not") return IsComparison(u.Operand);
        return c is BinOp b && b.Op is "==" or "~=" or "<" or "<=" or ">" or ">=";
    }

    public static bool ContainsIfExpr(Expr e)
    {
        Stack<Expr> stack = new();
        stack.Push(e);
        while (stack.Count > 0)
        {
            Expr x = stack.Pop();
            if (x is IfExpr) return true;
            foreach (Expr c in AstOps.ChildrenExprs(x)) stack.Push(c);
        }
        return false;
    }

    public static List<Closure> ClosuresInStmt(Stat st)
    {
        List<Expr> exprs = new();
        switch (st)
        {
            case Assign a:
                exprs.AddRange(a.Exprs);
                foreach (Expr tg in a.Targets) if (tg is Index) exprs.Add(tg);
                break;
            case MultiAssign ma: exprs.Add(ma.Expr); break;
            case CallStat cs: exprs.Add(cs.Call); break;
            case SetList sl: exprs.AddRange(sl.Values); break;
            case ForInPrep fp: exprs.AddRange(fp.Exprs); break;
            case ForNumPrep fp: exprs.Add(fp.Start); exprs.Add(fp.Stop); exprs.Add(fp.Step); break;
        }
        List<Closure> outp = new();
        Stack<Expr> stack = new(exprs);
        while (stack.Count > 0)
        {
            Expr x = stack.Pop();
            if (x is Closure cl) { outp.Add(cl); continue; }
            foreach (Expr c in AstOps.ChildrenExprs(x)) stack.Push(c);
        }
        return outp;
    }

    public static Var? SelfTarget(Stat st, Closure cl)
    {
        if (st is Assign a && a.Targets.Count == 1 && a.Targets[0] is Name n
            && a.Exprs.Count > 0 && ReferenceEquals(a.Exprs[0], cl)) return n.Var;
        return null;
    }

    public static List<(string, object)> ExprEvents(Expr e)
    {
        List<(string, object)> outp = new();
        void Rec(Expr x)
        {
            switch (x)
            {
                case Name n:
                    outp.Add((FlowOps.Tracked(n.Var) ? "read" : n.Var is null ? "index" : "read", n));
                    return;
                case Index ix: Rec(ix.Obj); Rec(ix.Key); outp.Add(("index", ix)); break;
                case Call c: Rec(c.Func); foreach (Expr a in c.Args) Rec(a); outp.Add(("call", c)); break;
                case Method m: Rec(m.Obj); foreach (Expr a in m.Args) Rec(a); outp.Add(("call", m)); break;
                case BinOp b: Rec(b.Left); Rec(b.Right); break;
                case UnOp u: Rec(u.Operand); break;
                case Paren p: Rec(p.Expr); break;
                case IfExpr ie:
                    foreach (Expr c in ie.Conds) Rec(c);
                    foreach (Expr v in ie.Values) Rec(v);
                    if (ie.Orelse is not null) Rec(ie.Orelse);
                    break;
                case Table t:
                    foreach (TableField f in t.Fields)
                    {
                        if (f.Kind == "expr" && f.Key is Expr k) Rec(k);
                        Rec((Expr)f.Value);
                    }
                    break;
                case Closure cl:
                    foreach (Cap cap in cl.Captures)
                        if ((cap.Kind == "val" || cap.Kind == "ref") && cap.Node is Expr nm) outp.Add(("read", nm));
                    break;
            }
        }
        Rec(e);
        return outp;
    }

    public static List<(string, object)> StmtEvents(Stat? st, Term? term)
    {
        List<(string, object)> outp = new();
        if (st is null)
        {
            if (term is Term t)
            {
                if (t.Kind == "cond") outp.AddRange(ExprEvents(t.Cond!));
                else if (t.Kind == "ret") foreach (Expr e in t.Vals) outp.AddRange(ExprEvents(e));
            }
            return outp;
        }
        switch (st)
        {
            case Assign a:
                foreach (Expr tg in a.Targets)
                    if (tg is Index ix) { outp.AddRange(ExprEvents(ix.Obj)); outp.AddRange(ExprEvents(ix.Key)); }
                foreach (Expr e in a.Exprs) outp.AddRange(ExprEvents(e));
                if (a.Targets.Any(tg => tg is Index)) outp.Add(("call", st));
                break;
            case MultiAssign ma: outp.AddRange(ExprEvents(ma.Expr)); break;
            case CallStat cs: outp.AddRange(ExprEvents(cs.Call)); break;
            case SetList sl:
                outp.AddRange(ExprEvents(sl.Table));
                foreach (Expr e in sl.Values) outp.AddRange(ExprEvents(e));
                outp.Add(("call", st));
                break;
            case ForNumPrep fp:
                outp.AddRange(ExprEvents(fp.Start));
                outp.AddRange(ExprEvents(fp.Stop));
                outp.AddRange(ExprEvents(fp.Step));
                break;
            case ForInPrep fp:
                foreach (Expr e in fp.Exprs) outp.AddRange(ExprEvents(e));
                break;
        }
        return outp;
    }

    public static (bool, bool) ExprEffects(Expr e)
    {
        List<(string, object)> evs = ExprEvents(e);
        return (evs.Any(x => x.Item1 == "call"), evs.Any(x => x.Item1 == "index"));
    }
}

public sealed partial class FuncDecompiler
{
    public Proto P;
    public List<Var> Upvars;
    public object? Parent;
    public List<FuncDecompiler>? Ctx;
    public List<Var> WebVars = new();
    public bool AllowIfExpr;
    public Lifter? Lifter;
    public List<Var> ParamRegs = new();
    public List<Var> ParamWebs = new();
    public List<Var> EntryWebVars = new();
    public Block Entry = null!;
    public Dictionary<int, List<int>> CloseSites = new();
    public DF? Df;
    public HashSet<Var> RefCaptured = new();

    public FuncDecompiler(Proto p, List<Var> upvars, object? parent, List<FuncDecompiler>? ctx)
    {
        P = p;
        Upvars = upvars;
        Parent = parent;
        Ctx = ctx;
    }

    public (Function, Dictionary<int, HashSet<Var>>) Run()
    {
        object? saved = FlowOps.CurrentOwner;
        FlowOps.CurrentOwner = this;
        try { return RunCore(); }
        finally { FlowOps.CurrentOwner = saved; }
    }

    private (Function, Dictionary<int, HashSet<Var>>) RunCore()
    {
        Lifter lf = new(P, Upvars, this);
        Block entry = lf.Lift();
        Lifter = lf;
        entry = PrepareEntry(entry);
        for (long i = 0; i < P.NumParams; i++) ParamRegs.Add(lf.Reg(i));
        List<Var> entryVars = new(ParamRegs);
        foreach ((long r, Var v) in lf.Regs.OrderBy(x => x.Key))
            if (r >= P.NumParams) entryVars.Add(v);
        Entry = entry;
        MakeWebs(entry, entryVars);
        for (int iter = 0; iter < 1000; iter++)
        {
            bool changed = false;
            DF df = new(Entry, EntryWebVars);
            if (FoldAll(df)) changed = true;
            if (RecoverValues()) { changed = true; Entry = Cfg.Simplify(Entry); }
            if (MergeTables()) changed = true;
            if (!changed) break;
        }
        DF df2 = new(Entry, EntryWebVars);
        FoldForIn(df2);
        CloseSites = new();
        foreach (Block b in Cfg.Reachable(Entry))
            foreach (Stat st in b.Stats)
                if (st is Close cl)
                {
                    if (!CloseSites.TryGetValue(b.Id, out List<int>? ls))
                    {
                        ls = new List<int>();
                        CloseSites[b.Id] = ls;
                    }
                    ls.Add(cl.Base);
                }
        DropCloses();
        Df = new DF(Entry, EntryWebVars);
        Dictionary<int, HashSet<Var>> carried = LoopCarried(Df);
        DecompileChildren();
        (List<Stat> body, Structurer S) = Structurer.StructureIr(Entry);
        Function func = new(ParamWebs.Select(v => v.Name).ToList(), lf.Vararg, body, null, new List<Var>(ParamWebs));
        func.Name = null;
        Finish(func, carried, S);
        return (func, carried);
    }

    private static Block PrepareEntry(Block entry)
    {
        entry = Cfg.Simplify(entry);
        if (entry.Preds.Count > 0) entry = new Block(new List<Stat>(), Term.Goto(entry));
        Cfg.ComputePreds(entry);
        return entry;
    }

    private void Finish(Function func, Dictionary<int, HashSet<Var>> carried, Structurer S)
    {
        func.Body = MoonVeil.Core.Decode.Finalize.LowerBlock(func.Body);
        Dictionary<Var, HashSet<Stat>> cl = new(RefComparer<Var>.Instance);
        foreach ((int hid, HashSet<Var> vs) in carried)
        {
            if (!S.LoopStmt.TryGetValue(hid, out Stat? st)) continue;
            foreach (Var v in vs)
            {
                if (!cl.TryGetValue(v, out HashSet<Stat>? set))
                {
                    set = new HashSet<Stat>(RefComparer<Stat>.Instance);
                    cl[v] = set;
                }
                set.Add(st);
            }
        }
        MoonVeil.Core.Decode.Finalize.Declare(func.Body, ParamWebs.ToHashSet(), cl, WebVars.ToHashSet());
        MoonVeil.Core.Decode.Finalize.StripParensStats(func.Body);
    }

    private void MakeWebs(Block entry, List<Var> entryVars)
    {
        DF df = new(entry, entryVars);
        int n = df.Defs.Count;
        UF uf = new(n);
        foreach ((Expr _, HashSet<int> fs) in df.UseReach)
        {
            List<int> ids = FlowOps.PyOrder(fs);
            for (int i = 1; i < ids.Count; i++) uf.Union(ids[0], ids[i]);
        }
        List<(int, int)> chainPairs = new();
        foreach (Block b in df.Blocks)
        {
            Term? t = b.Term;
            if (t is null || t.Kind != "cond") continue;
            (Var, bool)? cv = Decompiler.CondVar(t.Cond);
            if (cv is null) continue;
            Var rv = cv.Value.Item1;
            Expr cn = t.Cond!;
            while (cn is UnOp u) cn = u.Operand;
            if (!df.UseReach.TryGetValue(cn, out HashSet<int>? reach) || reach.Count == 0) continue;
            int idsB = FlowOps.PyFirst(reach);
            int? reg = VarMeta.Info(rv).Reg >= 0 ? VarMeta.Info(rv).Reg : null;
            foreach (Block y in new[] { t.T!, t.F! })
            {
                if (y.Stats.Count == 0 || ReferenceEquals(y, b)) continue;
                Stat last = y.Stats[^1];
                if (!df.StmtDefs.TryGetValue(last, out List<int>? idsY) || idsY.Count != 1) continue;
                if (!ReferenceEquals(df.Defs[idsY[0]].Var, rv)) continue;
                bool ok = true;
                for (int i = 0; i < y.Stats.Count - 1; i++)
                {
                    if (!df.StmtDefs.TryGetValue(y.Stats[i], out List<int>? ds)) continue;
                    foreach (int d in ds)
                    {
                        int r2 = VarMeta.Info(df.Defs[d].Var).Reg;
                        if (r2 < 0 || reg is null || r2 <= reg.Value) ok = false;
                    }
                }
                if (y.Term is Term yt)
                {
                    if (yt.Kind == "cond")
                    {
                        (Var, bool)? cv2 = Decompiler.CondVar(yt.Cond);
                        if (cv2 is null || !ReferenceEquals(cv2.Value.Item1, rv)) ok = false;
                    }
                    else if (yt.Kind != "goto") ok = false;
                }
                else ok = false;
                if (ok) chainPairs.Add((idsB, idsY[0]));
            }
        }
        UF cuf = new(n);
        foreach ((int a, int b) in chainPairs) cuf.Union(a, b);
        HashSet<int> terminal = new();
        for (int d = 0; d < n; d++)
        {
            Def def = df.Defs[d];
            if (def.B is not null && def.Idx == def.B.Stats.Count - 1 && def.B.Term is Term bt && bt.Kind == "goto") terminal.Add(d);
        }
        HashSet<int> goodRoots = terminal.Select(cuf.Find).ToHashSet();
        foreach ((int a, int b) in chainPairs)
            if (goodRoots.Contains(cuf.Find(a))) uf.Union(a, b);
        foreach (Block b in df.Blocks)
            for (int i = 0; i < b.Stats.Count; i++)
                foreach (Closure cl in Decompiler.ClosuresInStmt(b.Stats[i]))
                    foreach (Cap cap in cl.Captures)
                    {
                        if (cap.Kind != "ref" || cap.Node is not Name nm) continue;
                        if (!df.UseReach.TryGetValue(nm, out HashSet<int>? reach) || reach.Count == 0) continue;
                        int root = FlowOps.PyFirst(reach);
                        foreach (int d in LaterDefs(df, b, i, nm.Var!)) uf.Union(root, d);
                    }
        Dictionary<int, Var> webs = new();
        Dictionary<Var, int> paramSet = new();
        for (int k = 0; k < ParamRegs.Count; k++) paramSet[ParamRegs[k]] = k;
        ParamWebs = new List<Var>(new Var?[ParamRegs.Count])!;
        EntryWebVars = new List<Var>();
        for (int d = 0; d < n; d++)
        {
            Def def = df.Defs[d];
            int r = uf.Find(d);
            if (!webs.TryGetValue(r, out Var? w))
            {
                w = new Var("w" + (WebVars.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "web");
                VarInfo wi = VarMeta.Info(w);
                wi.Reg = def.Var.Info is VarInfo vi && vi.Reg >= 0 ? vi.Reg : -1;
                wi.Owner = this;
                webs[r] = w;
                WebVars.Add(w);
            }
            if (def.Node is not null)
            {
                if (def.Node is Name nd) { nd.Var = w; nd.Text = w.Name; }
            }
            else
            {
                if (paramSet.TryGetValue(def.Var, out int pi))
                {
                    ParamWebs[pi] = w;
                    VarMeta.Info(w).Param = true;
                }
                if (!EntryWebVars.Contains(w)) EntryWebVars.Add(w);
            }
        }
        foreach ((Expr nid, HashSet<int> fs) in df.UseReach)
        {
            Expr n_ = df.UseNodes[nid];
            if (fs.Count == 0) continue;
            Var w = webs[uf.Find(FlowOps.PyFirst(fs))];
            if (n_ is Name nd) { nd.Var = w; nd.Text = w.Name; }
        }
        for (int k = 0; k < ParamWebs.Count; k++)
        {
            if (ParamWebs[k] is not null) continue;
            Var w = new("p" + (k + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "web");
            VarInfo wi = VarMeta.Info(w);
            wi.Reg = k;
            wi.Param = true;
            wi.Owner = this;
            ParamWebs[k] = w;
            WebVars.Add(w);
        }
        foreach (Block b in Cfg.Reachable(entry))
            foreach (Stat st in b.Stats)
                foreach (Closure cl in Decompiler.ClosuresInStmt(st))
                    foreach (Cap cap in cl.Captures)
                    {
                        if (cap.Kind == "ref" && cap.Node is Name nm) RefCaptured.Add(nm.Var!);
                        if ((cap.Kind == "val" || cap.Kind == "ref") && cap.Node is Name nm2 && nm2.Var is not null)
                            VarMeta.Info(nm2.Var).Captured = true;
                        if (cap.Kind == "self")
                        {
                            Var? tv = Decompiler.SelfTarget(st, cl);
                            if (tv is not null && tv.Info is not null) VarMeta.Info(tv).Captured = true;
                        }
                    }
    }

    private static List<int> LaterDefs(DF df, Block b0, int i0, Var regvar)
    {
        int reg = VarMeta.Info(regvar).Reg;
        List<int> outp = new();
        HashSet<(int, int)> seen = new();
        Stack<(Block, int)> work = new();
        work.Push((b0, i0 + 1));
        while (work.Count > 0)
        {
            (Block b, int i) = work.Pop();
            if (!seen.Add((b.Id, i))) continue;
            bool stop = false;
            for (int j = i; j < b.Stats.Count; j++)
            {
                if (b.Stats[j] is Close cl && reg >= 0 && cl.Base <= reg) { stop = true; break; }
                if (df.SiteDefs.TryGetValue(new Site(b.Id, j), out List<int>? ds))
                    foreach (int d in ds)
                        if (ReferenceEquals(df.Defs[d].Var, regvar)) outp.Add(d);
            }
            if (stop || b.Term is not Term bt || bt.Kind == "ret") continue;
            foreach (Block s in b.Succs()) work.Push((s, 0));
        }
        return outp;
    }

    private void DecompileChildren()
    {
        foreach (Block b in Cfg.Reachable(Entry))
        {
            List<Stat> sts = new(b.Stats);
            Term? t = b.Term;
            if (t is not null && t.Kind == "ret")
                sts.Add(new MultiAssign(new List<Expr>(), new Table(t.Vals.Select(e => new TableField("pos", null, e)).ToList())));
            else if (t is not null && t.Kind == "cond")
                sts.Add(new CallStat(new Call(new Name("_", null), new List<Expr> { t.Cond! })));
            foreach (Stat st in sts)
                foreach (Closure cl in Decompiler.ClosuresInStmt(st))
                {
                    if (cl.Func is not null) continue;
                    List<Var> upv = new();
                    foreach (Cap cap in cl.Captures)
                    {
                        if (cap.Kind is "val" or "ref") upv.Add(((Name)cap.Node).Var!);
                        else if (cap.Kind == "self") upv.Add(Decompiler.SelfTarget(st, cl) ?? ((Name)cap.Node).Var!);
                        else upv.Add((Var)cap.Node);
                    }
                    FuncDecompiler child = new((Proto)cl.Proto, upv, this, Ctx);
                    (Function fn, _) = child.Run();
                    fn.Body.Insert(0, new Comment("@proto " + ((Proto)cl.Proto).Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                    cl.Func = fn;
                    Ctx?.Add(child);
                }
        }
    }
}
