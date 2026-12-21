#nullable enable
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Decode;

public sealed class FoldCand
{
    public int J;
    public int Did;
    public Expr Use;
    public Expr Expr;
    public FoldCand(int j, int did, Expr use, Expr expr) { J = j; Did = did; Use = use; Expr = expr; }
}

public sealed class RegionKind
{
    public string Kind;
    public Block Block;
    public Expr? Cond;
    public RegionKind(string kind, Block block, Expr? cond) { Kind = kind; Block = block; Cond = cond; }
}

public sealed class MergeSignal : Exception { }

public sealed partial class FuncDecompiler
{
    private bool FoldAll(DF df)
    {
        bool changed = false;
        foreach (Block b in df.Blocks)
            if (FoldBlock(b, df)) changed = true;
        return changed;
    }

    private bool FoldBlock(Block b, DF df)
    {
        bool changed = false;
        int i = 0;
        while (i <= b.Stats.Count)
        {
            Stat? S;
            List<Expr> uses;
            if (i < b.Stats.Count)
            {
                S = b.Stats[i];
                try { uses = FlowOps.StmtDu(S).Uses; }
                catch (Exception) { i++; continue; }
            }
            else { S = null; uses = FlowOps.TermUses(b.Term); }
            Dictionary<Expr, int> pos = new(RefComparer<Expr>.Instance);
            for (int k = 0; k < uses.Count; k++) pos[uses[k]] = k;
            List<FoldCand> cand = new();
            for (int j = i - 1; j >= 0; j--)
            {
                FoldCand? c = FoldCandidate(b, j, b.Stats[j], df, pos);
                if (c is null) break;
                cand.Insert(0, c);
            }
            while (cand.Count > 0)
            {
                List<int> ps = cand.Select(c => pos[c.Use]).ToList();
                bool ascending = true;
                for (int k = 0; k + 1 < ps.Count; k++) if (ps[k] >= ps[k + 1]) { ascending = false; break; }
                if (ascending) break;
                cand.RemoveAt(0);
            }
            if (cand.Count > 0) cand = OrderSafe(S, b, cand);
            if (cand.Count > 0)
            {
                Dictionary<Expr, Expr> repl = new(RefComparer<Expr>.Instance);
                foreach (FoldCand c in cand) repl[c.Use] = c.Expr;
                Expr? Fn(Expr x)
                {
                    if (x is Name nm && repl.TryGetValue(nm, out Expr? e))
                        return e is Call or Method or Vararg ? new Paren(e) : e;
                    return null;
                }
                if (S is not null) Decompiler.RewriteStmtExprs(S, Fn);
                else b.Term = Decompiler.RewriteTerm(b.Term!, Fn);
                for (int k = cand.Count - 1; k >= 0; k--) b.Stats.RemoveAt(cand[k].J);
                i -= cand.Count;
                changed = true;
            }
            i++;
        }
        return changed;
    }

    private List<FoldCand> OrderSafe(Stat? S, Block b, List<FoldCand> cand)
    {
        List<(string, object)> evs = Decompiler.StmtEvents(S, S is null ? b.Term : null);
        HashSet<Expr> candIds = cand.Select(c => c.Use).ToHashSet(RefComparer<Expr>.Instance);
        Dictionary<Expr, int> where = new(RefComparer<Expr>.Instance);
        for (int k = 0; k < evs.Count; k++)
            if (evs[k].Item1 == "read" && evs[k].Item2 is Expr e && candIds.Contains(e)) where[e] = k;
        int start = 0;
        for (int idx = 0; idx < cand.Count; idx++)
        {
            FoldCand c = cand[idx];
            if (!where.TryGetValue(c.Use, out int k)) { start = idx + 1; continue; }
            (bool calls, bool reads) = Decompiler.ExprEffects(c.Expr);
            bool ok = true;
            if (calls || reads)
            {
                for (int q = 0; q < k; q++)
                {
                    (string kind, object node) = evs[q];
                    if (kind == "call" && (calls || reads)) { ok = false; break; }
                    if (kind == "index" && calls) { ok = false; break; }
                    if (kind == "read" && calls && node is Name n && n.Var is not null && RefCaptured.Contains(n.Var)) { ok = false; break; }
                }
            }
            if (!ok) start = idx + 1;
        }
        return cand.Skip(start).ToList();
    }

    private FoldCand? FoldCandidate(Block b, int j, Stat d, DF df, Dictionary<Expr, int> pos)
    {
        if (d is not Assign a || a.Targets.Count != 1 || a.Exprs.Count != 1) return null;
        if (a.Targets[0] is not Name tg || !FlowOps.Tracked(tg.Var)) return null;
        Var v = tg.Var!;
        if (RefCaptured.Contains(v) || VarMeta.Info(v).Captured) return null;
        int defCount = 0;
        if (df.VarDefs.TryGetValue(v, out List<int>? vd))
            foreach (int x in vd) if (df.Defs[x].B is not null) defCount++;
        if (defCount != 1) return null;
        if (!df.StmtDefs.TryGetValue(d, out List<int>? ids) || ids.Count != 1) return null;
        int did = ids[0];
        List<Expr> us = df.DefUses[did];
        if (us.Count != 1) return null;
        Expr u = us[0];
        if (!pos.ContainsKey(u)) return null;
        if (!df.UseReach.TryGetValue(u, out HashSet<int>? reach) || reach.Count != 1 || !reach.Contains(did)) return null;
        return new FoldCand(j, did, u, a.Exprs[0]);
    }

    private bool RecoverValues()
    {
        bool changed = false;
        foreach (Block b in Cfg.ComputePreds(Entry))
        {
            Term? t = b.Term;
            if (t is null || t.Kind != "cond") continue;
            DF df = new(Entry, EntryWebVars);
            if (MatchValueRegion(b, df))
            {
                changed = true;
                Cfg.ComputePreds(Entry);
                continue;
            }
            if (MatchBoolDiamond(b, t.Cond!, t.T!, t.F!)) changed = true;
        }
        if (changed) Cfg.ComputePreds(Entry);
        return changed;
    }

    private Expr? CondOf(Block x, DF df, Var? v)
    {
        Term? t = x.Term;
        if (t is null || t.Kind != "cond") return null;
        if (x.Stats.Count == 0)
        {
            if (v is not null && Decompiler.Mentions(t.Cond!, v)) return null;
            return t.Cond;
        }
        if (x.Stats.Count != 1) return null;
        if (x.Stats[0] is not Assign a || a.Targets.Count != 1 || a.Targets[0] is not Name tn
            || !FlowOps.Tracked(tn.Var) || a.Exprs.Count != 1) return null;
        Var T = tn.Var!;
        if (ReferenceEquals(T, v)) return null;
        (Var, bool)? cv = Decompiler.CondVar(t.Cond);
        if (cv is null || !ReferenceEquals(cv.Value.Item1, T)) return null;
        if (!df.StmtDefs.TryGetValue(a, out List<int>? ids) || ids.Count != 1) return null;
        List<Expr> us = df.DefUses[ids[0]];
        Expr cn = t.Cond!;
        while (cn is UnOp u) cn = u.Operand;
        if (us.Count != 1 || !ReferenceEquals(us[0], cn)) return null;
        Expr e = a.Exprs[0];
        return cv.Value.Item2 ? new UnOp("not", e) : e;
    }

    private bool MatchValueRegion(Block C, DF df)
    {
        Term t = C.Term ?? throw new DecompileError("missing term");
        if (t.Kind != "cond") return false;
        Assign? startVal = null;
        Var? v = null;
        bool absorbLast = false;
        (Var, bool)? cv = Decompiler.CondVar(t.Cond);
        bool deadTemp = C.Stats.Count > 0 && CondOf(new Block(new List<Stat> { C.Stats[^1] }, t), df, null) is not null;
        if (C.Stats.Count > 0 && cv is not null && !deadTemp)
        {
            Stat last = C.Stats[^1];
            if (last is Assign a && a.Targets.Count == 1 && a.Targets[0] is Name n
                && ReferenceEquals(n.Var, cv.Value.Item1) && a.Exprs.Count == 1)
            {
                startVal = a;
                v = cv.Value.Item1;
            }
        }
        Expr? c0 = null;
        if (v is null)
        {
            if (C.Stats.Count > 0)
            {
                c0 = CondOf(new Block(new List<Stat> { C.Stats[^1] }, t), df, null);
                if (c0 is not null) absorbLast = true;
            }
            if (c0 is null)
            {
                if (cv is not null && C.Stats.Count > 0) return false;
                c0 = t.Cond;
            }
            HashSet<int> seen = new();
            List<Block> work = C.Succs();
            while (work.Count > 0 && v is null)
            {
                Block x = work[0];
                work.RemoveAt(0);
                if (!seen.Add(x.Id)) continue;
                if (Decompiler.IsValueNode(x, null)) v = ((Assign)x.Stats[0]).Targets[0] is Name tn ? tn.Var : null;
                else if (CondOf(x, df, null) is not null) work.AddRange(x.Succs());
            }
            if (v is null) return false;
            if (Decompiler.Mentions(c0!, v)) return false;
        }
        Dictionary<int, RegionKind> kinds = new();
        Dictionary<int, Block> exits = new();
        Stack<Block> stack = new(C.Succs());
        while (stack.Count > 0)
        {
            Block x = stack.Pop();
            if (ReferenceEquals(x, C)) return false;
            if (kinds.ContainsKey(x.Id) || exits.ContainsKey(x.Id)) continue;
            if (Decompiler.IsValueNode(x, v)) { kinds[x.Id] = new RegionKind("val", x, null); foreach (Block s in x.Succs()) stack.Push(s); continue; }
            Expr? c = CondOf(x, df, v);
            if (c is not null) { kinds[x.Id] = new RegionKind("cond", x, c); foreach (Block s in x.Succs()) stack.Push(s); continue; }
            exits[x.Id] = x;
        }
        if (exits.Count != 1 || kinds.Count == 0) return false;
        Block M = exits.Values.First();
        HashSet<int> okPreds = kinds.Keys.ToHashSet();
        okPreds.Add(C.Id);
        foreach (RegionKind k in kinds.Values)
        {
            Block x = k.Block;
            if (x.Preds.Any(p => !okPreds.Contains(p.Id))) return false;
            if (k.Kind == "cond" && x.Term is Term xt && (xt.Kind != "cond" || ReferenceEquals(xt.T, M) || ReferenceEquals(xt.F, M))) return false;
        }
        if (startVal is null && (ReferenceEquals(t.T, M) || ReferenceEquals(t.F, M))) return false;
        if (!kinds.Values.Any(k => k.Kind == "val")) return false;
        Dictionary<int, Expr> memo = new();
        Expr Combine(Expr cond, Expr vt, Expr vf)
        {
            if (vt is BinOp bo && bo.Op == "or" && ReferenceEquals(bo.Right, vf))
                return new BinOp("or", new BinOp("and", cond, bo.Left), vf);
            if (vf is BinOp bo2 && bo2.Op == "or" && ReferenceEquals(bo2.Right, vt))
                return new BinOp("or", new BinOp("and", Structure.Negate(cond), bo2.Left), vt);
            return Decompiler.IfExpr(cond, vt, vf);
        }
        Expr NodeVal(Block B)
        {
            if (ReferenceEquals(B, M)) throw new MergeSignal();
            if (memo.TryGetValue(B.Id, out Expr? r)) return r;
            RegionKind k = kinds[B.Id];
            if (k.Kind == "val") r = ValOfValue(((Assign)B.Stats[0]).Exprs[0], B.Term!);
            else r = Combine(k.Cond!, NodeVal(B.Term!.T!), NodeVal(B.Term!.F!));
            memo[B.Id] = r;
            return r;
        }
        Expr ValOfValue(Expr e, Term term)
        {
            if (term.Kind == "goto") return e;
            (Var, bool)? cc = Decompiler.CondVar(term.Cond);
            if (cc is null) throw new MergeSignal();
            bool ng = cc.Value.Item2;
            Block ts = ng ? term.F! : term.T!;
            Block fs = ng ? term.T! : term.F!;
            if (ReferenceEquals(ts, M) && ReferenceEquals(fs, M)) return e;
            if (ReferenceEquals(ts, M)) return new BinOp("or", e, NodeVal(fs));
            if (ReferenceEquals(fs, M)) return new BinOp("and", e, NodeVal(ts));
            Expr vt = NodeVal(ts);
            Expr vf = NodeVal(fs);
            if (vt is BinOp bo && bo.Op == "or" && ReferenceEquals(bo.Right, vf))
                return new BinOp("or", new BinOp("and", e, bo.Left), vf);
            return Decompiler.IfExpr(e, vt, vf);
        }
        Expr newe;
        try
        {
            newe = startVal is not null ? ValOfValue(startVal.Exprs[0], t)
                : Combine(c0!, NodeVal(t.T!), NodeVal(t.F!));
        }
        catch (Exception) { return false; }
        if (Decompiler.ContainsIfExpr(newe) && !AllowIfExpr) return false;
        if (startVal is not null) startVal.Exprs[0] = newe;
        else
        {
            if (absorbLast) C.Stats.RemoveAt(C.Stats.Count - 1);
            C.Stats.Add(new Assign(new List<Expr> { new Name(v.Name!, v) }, new List<Expr> { newe }));
        }
        C.Term = Term.Goto(M);
        foreach (RegionKind k in kinds.Values) { k.Block.Stats.Clear(); k.Block.Term = Term.Ret(new List<Expr>()); }
        return true;
    }

    private bool MatchAndOr(Block b, Expr c, Block T, Block F)
    {
        Expr c0 = c;
        bool neg = false;
        if (c0 is UnOp u && u.Op == "not") { c0 = u.Operand; neg = true; }
        if (c0 is not Name nm || !FlowOps.Tracked(nm.Var)) return false;
        Var v = nm.Var!;
        Block ts = neg ? F : T;
        Block fs = neg ? T : F;
        foreach ((Block X, Block M, string op) in new[] { (ts, fs, "and"), (fs, ts, "or") })
        {
            if (ReferenceEquals(X, M) || ReferenceEquals(X, b)) continue;
            if (X.Preds.Count != 1 || X.Term is not Term xt || xt.Kind != "goto" || !ReferenceEquals(xt.B, M)) continue;
            if (X.Stats.Count != 1) continue;
            if (X.Stats[0] is not Assign a || a.Targets.Count != 1 || a.Exprs.Count != 1) continue;
            if (a.Targets[0] is not Name tn || !ReferenceEquals(tn.Var, v)) continue;
            b.Stats.Add(new Assign(new List<Expr> { new Name(v.Name, v) },
                new List<Expr> { new BinOp(op, new Name(v.Name, v), a.Exprs[0]) }));
            b.Term = Term.Goto(M);
            X.Stats.Clear();
            X.Term = Term.Ret(new List<Expr>());
            return true;
        }
        return false;
    }

    private bool MatchBoolDiamond(Block b, Expr c, Block T, Block F)
    {
        if (ReferenceEquals(T, F)) return false;
        if (!Decompiler.IsComparison(c)) return false;
        (Var, bool, Block)? Single(Block X)
        {
            if (X.Preds.Count != 1 || X.Term is not Term xt || xt.Kind != "goto" || X.Stats.Count != 1) return null;
            if (X.Stats[0] is Assign a && a.Targets.Count == 1 && a.Targets[0] is Name n
                && FlowOps.Tracked(n.Var) && a.Exprs.Count == 1)
                if (a.Exprs[0] is TrueE or FalseE) return (n.Var!, a.Exprs[0] is TrueE, xt.B!);
            return null;
        }
        (Var, bool, Block)? st = Single(T);
        (Var, bool, Block)? sf = Single(F);
        if (st is null || sf is null) return false;
        if (!ReferenceEquals(st.Value.Item1, sf.Value.Item1) || !ReferenceEquals(st.Value.Item3, sf.Value.Item3)
            || st.Value.Item2 == sf.Value.Item2) return false;
        Var v = st.Value.Item1;
        Expr e = st.Value.Item2 ? c : Structure.Negate(c);
        b.Stats.Add(new Assign(new List<Expr> { new Name(v.Name, v) }, new List<Expr> { e }));
        b.Term = Term.Goto(st.Value.Item3);
        foreach (Block X in new[] { T, F }) { X.Stats.Clear(); X.Term = Term.Ret(new List<Expr>()); }
        return true;
    }

    private bool MergeTables()
    {
        bool changed = false;
        foreach (Block b in Cfg.Reachable(Entry))
        {
            List<Stat> S = b.Stats;
            int i = 0;
            while (i < S.Count)
            {
                if (S[i] is Assign a && a.Targets.Count == 1 && a.Targets[0] is Name tn && FlowOps.Tracked(tn.Var)
                    && a.Exprs.Count == 1 && a.Exprs[0] is Table tb)
                {
                    Var v = tn.Var!;
                    int j = i + 1;
                    bool closed = tb.Fields.Count > 0 && tb.Fields[^1].Kind == "pos" && tb.Fields[^1].Value is Call or Method or Vararg;
                    while (j < S.Count && !closed)
                    {
                        Stat s2 = S[j];
                        int npos = tb.Fields.Count(f => f.Kind == "pos");
                        if (s2 is SetList sl && sl.Table is Name sln && ReferenceEquals(sln.Var, v) && sl.Index == npos + 1
                            && !sl.Values.Any(x => Decompiler.Mentions(x, v)))
                        {
                            foreach (Expr x in sl.Values) tb.Fields.Add(new TableField("pos", null, x));
                            if (sl.Values.Count > 0 && sl.Values[^1] is Call or Method or Vararg) closed = true;
                            S.RemoveAt(j);
                            changed = true;
                            continue;
                        }
                        if (s2 is Assign a2 && a2.Targets.Count == 1 && a2.Targets[0] is Index ix
                            && ix.Obj is Name obj && ReferenceEquals(obj.Var, v)
                            && ix.Key is String or Number or TrueE or FalseE
                            && a2.Exprs.Count > 0 && !Decompiler.Mentions(a2.Exprs[0], v)
                            && !Decompiler.Mentions(ix.Key, v) && !KeyPresent(tb, ix.Key))
                        {
                            tb.Fields.Add(new TableField("expr", ix.Key, (Expr)Decompiler.WalkClosures(a2.Exprs[0], x => null)));
                            S.RemoveAt(j);
                            changed = true;
                            continue;
                        }
                        break;
                    }
                }
                i++;
            }
        }
        return changed;
    }

    private static bool KeyPresent(Table tb, Expr k)
    {
        string src = Structure.ExprSrc(k);
        foreach (TableField f in tb.Fields)
        {
            if (f.Kind != "pos" && f.Key is Expr kk && Structure.ExprSrc(kk) == src) return true;
            if (f.Kind == "pos" && k is Number) return true;
        }
        return false;
    }

    private static void FoldForIn(DF df)
    {
        foreach (Block b in df.Blocks)
        {
            List<Stat> S = b.Stats;
            for (int i = 1; i < S.Count; i++)
            {
                if (S[i] is not ForInPrep st) continue;
                if (S[i - 1] is not MultiAssign prev) continue;
                if (prev.Targets.Count != st.Exprs.Count) continue;
                bool same = true;
                for (int k = 0; k < prev.Targets.Count; k++)
                    if (prev.Targets[k] is not Name x || st.Exprs[k] is not Name y || !ReferenceEquals(x.Var, y.Var)) same = false;
                if (!same) continue;
                if (!df.StmtDefs.TryGetValue(prev, out List<int>? ds) || ds.Any(d => df.DefUses[d].Count != 1)) continue;
                st.Exprs = new List<Expr> { prev.Expr };
                S.RemoveAt(i - 1);
                break;
            }
        }
    }

    private void DropCloses()
    {
        foreach (Block b in Cfg.Reachable(Entry))
            b.Stats = b.Stats.Where(s => s is not Close).ToList();
    }

    private Dictionary<int, HashSet<Var>> LoopCarried(DF df)
    {
        Analysis A = new(Entry);
        List<Block> blocks = Cfg.Reachable(Entry);
        Dictionary<int, Block> bmap = blocks.ToDictionary(b => b.Id);
        Dictionary<int, HashSet<Var>> ue = new();
        Dictionary<int, HashSet<Var>> kill = new();
        foreach (Block b in blocks)
        {
            HashSet<Var> u = new();
            HashSet<Var> k = new();
            foreach (Stat st in b.Stats)
            {
                DU du = FlowOps.StmtDu(st);
                foreach (Expr n in du.Uses) if (n is Name nm && !k.Contains(nm.Var!)) u.Add(nm.Var!);
                foreach (Expr n in du.Defs) if (n is Name nm) k.Add(nm.Var!);
            }
            foreach (Expr n in FlowOps.TermUses(b.Term))
                if (n is Name nm && !k.Contains(nm.Var!)) u.Add(nm.Var!);
            ue[b.Id] = u;
            kill[b.Id] = k;
        }
        Dictionary<int, HashSet<Var>> liveIn = blocks.ToDictionary(b => b.Id, _ => new HashSet<Var>());
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = blocks.Count - 1; i >= 0; i--)
            {
                Block b = blocks[i];
                HashSet<Var> outp = new();
                foreach (Block sb in b.Succs()) outp.UnionWith(liveIn.TryGetValue(sb.Id, out HashSet<Var>? lv) ? lv : new HashSet<Var>());
                HashSet<Var> newIn = new(ue[b.Id]);
                newIn.UnionWith(outp.Where(v => !kill[b.Id].Contains(v)));
                if (!newIn.SetEquals(liveIn[b.Id])) { liveIn[b.Id] = newIn; changed = true; }
            }
        }
        Dictionary<int, HashSet<Var>> res = new();
        foreach ((int hid, LoopInfo info) in A.Loops)
        {
            HashSet<Var> inside = new();
            foreach (Def def in df.Defs)
                if (def.B is not null && info.Body.ContainsKey(def.B.Id)) inside.Add(def.Var);
            HashSet<Var> vs = inside.Where(v => liveIn.TryGetValue(hid, out HashSet<Var>? li) && li.Contains(v)).ToHashSet();
            List<int> closed = new();
            foreach (int bid in info.Body.Keys)
                if (CloseSites.TryGetValue(bid, out List<int>? cs)) closed.AddRange(cs);
            foreach (int bid in info.Body.Keys)
            {
                if (!bmap.TryGetValue(bid, out Block? b)) continue;
                foreach (Stat st in b.Stats)
                    foreach (Closure cl in Decompiler.ClosuresInStmt(st))
                        foreach (Cap cap in cl.Captures)
                        {
                            if (cap.Kind != "ref" || cap.Node is not Name nm || !inside.Contains(nm.Var!)) continue;
                            int reg = nm.Var is not null && nm.Var.Info is VarInfo vi ? vi.Reg : -1;
                            if (reg < 0 || !closed.Any(base_ => base_ <= reg)) vs.Add(nm.Var!);
                        }
            }
            res[hid] = vs;
        }
        return res;
    }
}
