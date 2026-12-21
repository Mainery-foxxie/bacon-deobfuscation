#nullable enable
using System.Globalization;
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Decode;

public sealed class StructError : Exception
{
    public StructError(string msg) : base(msg) { }
}

public sealed class LoopCtx
{
    public Block Header;
    public Block Cont;
    public Block? Brk;
    public LoopCtx? Parent;
    public LoopCtx(Block h, Block c, Block? b, LoopCtx? p) { Header = h; Cont = c; Brk = b; Parent = p; }
}

public static class Structure
{
    public static Expr Negate(Expr c)
    {
        switch (c)
        {
            case UnOp u when u.Op == "not": return u.Operand;
            case Paren p: return Negate(p.Expr);
            case BinOp b:
                if (b.Op == "==") return new BinOp("~=", b.Left, b.Right);
                if (b.Op == "~=") return new BinOp("==", b.Left, b.Right);
                if (b.Op == "and") return new BinOp("or", Negate(b.Left), Negate(b.Right));
                if (b.Op == "or") return new BinOp("and", Negate(b.Left), Negate(b.Right));
                break;
            case TrueE: return new FalseE();
            case FalseE:
            case Nil: return new TrueE();
        }
        return new UnOp("not", c);
    }

    public static bool Terminates(List<Stat> stats)
    {
        if (stats.Count == 0) return false;
        Stat last = stats[^1];
        switch (last)
        {
            case Return:
            case Break:
            case Continue: return true;
            case If nif:
                if (nif.Orelse is null) return false;
                for (int i = 0; i < nif.Blocks.Count; i++)
                    if (!Terminates(nif.Blocks[i])) return false;
                return Terminates(nif.Orelse);
            case Do d: return Terminates(d.Body);
            case CallStat cs:
                return cs.Call.Func is Name n && n.Var is null && n.Text == "error";
            default: return false;
        }
    }

    public static bool MergeConditions(Block entry)
    {
        bool changed = true;
        bool any = false;
        while (changed)
        {
            changed = false;
            foreach (Block b in Cfg.ComputePreds(entry))
            {
                if (b.Term is not Term bt || bt.Kind != "cond") continue;
                Expr c1 = bt.Cond!;
                Block t1 = bt.T!;
                Block f1 = bt.F!;
                foreach (Block side in new[] { t1, f1 })
                {
                    if (ReferenceEquals(side, b) || side.Stats.Count != 0 || side.Term is not Term st
                        || st.Kind != "cond" || side.Preds.Count != 1) continue;
                    Expr c2 = st.Cond!;
                    Block t2 = st.T!;
                    Block f2 = st.F!;
                    if (ReferenceEquals(side, t1))
                    {
                        if (ReferenceEquals(f2, f1)) b.Term = Term.Branch(new BinOp("and", c1, c2), t2, f1);
                        else if (ReferenceEquals(t2, f1)) b.Term = Term.Branch(new BinOp("and", c1, Negate(c2)), f2, f1);
                        else continue;
                    }
                    else
                    {
                        if (ReferenceEquals(t2, t1)) b.Term = Term.Branch(new BinOp("or", c1, c2), t1, f2);
                        else if (ReferenceEquals(f2, t1)) b.Term = Term.Branch(new BinOp("or", c1, Negate(c2)), t1, t2);
                        else continue;
                    }
                    side.Term = Term.Exit();
                    changed = true;
                    any = true;
                    break;
                }
                if (changed) break;
            }
        }
        return any;
    }

    public static string Sig(List<Stat> stats)
    {
        List<string> parts = new();
        foreach (Stat st in stats) parts.Add(SigStat(st));
        return string.Join("\n", parts);
    }

    private static string SigStat(Stat st)
    {
        if (!AstOps.IterNodes(new List<Stat> { st }).Any(n => n is Closure)) return TrySource(st);
        switch (st)
        {
            case Assign a:
                return "assign " + string.Join(",", a.Targets.Select(SigExpr)) + "=" + string.Join(",", a.Exprs.Select(SigExpr));
            case Local l:
                return "local " + string.Join(",", l.Names) + "=" + string.Join(",", l.Exprs.Select(SigExpr));
            case CallStat cs: return "call " + SigExpr(cs.Call);
            case Return ret: return "return " + string.Join(",", ret.Exprs.Select(SigExpr));
            case CompoundAssign ca: return "compound " + ca.Op + " " + SigExpr(ca.Target) + "=" + SigExpr(ca.Expr);
            case If nif:
            {
                List<string> parts = new() { "if" };
                for (int i = 0; i < nif.Tests.Count; i++)
                {
                    parts.Add(SigExpr(nif.Tests[i]));
                    parts.Add(Sig(nif.Blocks[i]));
                }
                if (nif.Orelse is not null) parts.Add(Sig(nif.Orelse));
                return string.Join("|", parts);
            }
            case Do d: return "do " + Sig(d.Body);
            case While w: return "while " + SigExpr(w.Cond) + " " + Sig(w.Body);
            case Repeat rp: return "repeat " + Sig(rp.Body) + " " + SigExpr(rp.Cond);
            case NumFor nf: return "fornum " + SigExpr(nf.Start) + "," + SigExpr(nf.Stop) + "," + SigExpr(nf.Step!) + " " + Sig(nf.Body);
            case GenFor gf: return "forin " + string.Join(",", gf.Exprs.Select(SigExpr)) + " " + Sig(gf.Body);
            default: return st.GetType().Name;
        }
    }

    public static string SigExpr(Expr e)
    {
        if (!AstOps.Walk(e).Any(n => n is Closure)) return ExprSrc(e);
        switch (e)
        {
            case Closure cl:
                return cl.Func is not null ? "closure " + SigExpr(cl.Func) : "<closure#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(cl).ToString(CultureInfo.InvariantCulture) + ">";
            case Function f:
                return "function(" + string.Join(",", f.Params) + ") " + Sig(f.Body) + " end";
            case BinOp b: return SigExpr(b.Left) + b.Op + SigExpr(b.Right);
            case UnOp u: return u.Op + SigExpr(u.Operand);
            case Index ix: return SigExpr(ix.Obj) + "[" + SigExpr(ix.Key) + "]";
            case Call c: return SigExpr(c.Func) + "(" + string.Join(",", c.Args.Select(SigExpr)) + ")";
            case Method m: return SigExpr(m.Obj) + ":" + m.Name + "(" + string.Join(",", m.Args.Select(SigExpr)) + ")";
            case Paren p: return "(" + SigExpr(p.Expr) + ")";
            case Name n: return n.Var?.Name ?? n.Text;
            case Table t:
                return "{" + string.Join(",", t.Fields.Select(f => f.Kind + ":" + (f.Key is Expr k ? SigExpr(k) : "") + ":" + SigExpr((Expr)f.Value))) + "}";
            case IfExpr ie:
                return "if" + string.Join(",", ie.Conds.Select(SigExpr)) + string.Join(",", ie.Values.Select(SigExpr)) + SigExpr(ie.Orelse);
            default: return ExprSrc(e);
        }
    }

    private static string TrySource(Stat st)
    {
        try { return LuaPrinter.ToSource(new List<Stat> { st }); }
        catch (Exception) { return st.GetType().Name; }
    }

    public static string ExprSrc(Expr e)
    {
        try { return LuaPrinter.ExprSrc(e); }
        catch (Exception) { return e.GetType().Name; }
    }

    public static List<Stat> MakeIf(Expr cond, List<Stat> th, List<Stat> el)
    {
        if (th.Count == 0 && el.Count == 0) return new List<Stat> { new If(new List<Expr> { cond }, new List<List<Stat>> { new List<Stat>() }, null) };
        if (th.Count == 0) return MakeIf(Negate(cond), el, new List<Stat>());
        List<Expr> tests = new() { cond };
        List<List<Stat>> blocks = new() { th };
        List<Stat>? orelse = el.Count > 0 ? new List<Stat>(el) : null;
        if (orelse is not null && orelse.Count == 1 && orelse[0] is If inner)
        {
            tests.AddRange(inner.Tests);
            blocks.AddRange(inner.Blocks);
            orelse = inner.Orelse;
        }
        return new List<Stat> { new If(tests, blocks, orelse) };
    }

    public static void StripTrailingContinue(List<Stat> body)
    {
        if (body.Count == 0) return;
        if (body[^1] is Continue) { body.RemoveAt(body.Count - 1); return; }
        if (body[^1] is If nif)
        {
            foreach (List<Stat> b in nif.Blocks) StripTrailingContinue(b);
            if (nif.Orelse is not null) StripTrailingContinue(nif.Orelse);
        }
    }

    public static bool AnyContinue(List<Stat> stats)
    {
        foreach (Stat st in stats)
        {
            if (st is Continue) return true;
            if (st is If nif)
            {
                foreach (List<Stat> b in nif.Blocks) if (AnyContinue(b)) return true;
                if (nif.Orelse is not null && AnyContinue(nif.Orelse)) return true;
            }
            if (st is Do d && AnyContinue(d.Body)) return true;
        }
        return false;
    }

    public static bool AnyBreak(List<Stat> stats)
    {
        foreach (Stat st in stats)
        {
            if (st is Break) return true;
            if (st is If nif)
            {
                foreach (List<Stat> b in nif.Blocks) if (AnyBreak(b)) return true;
                if (nif.Orelse is not null && AnyBreak(nif.Orelse)) return true;
            }
            if (st is Do d && AnyBreak(d.Body)) return true;
        }
        return false;
    }

    public static int CountStats(List<Stat> stats)
    {
        int n = 0;
        foreach (Stat st in stats)
        {
            n++;
            foreach (List<Stat> b in AstOps.SubBlocks(st)) n += CountStats(b);
        }
        return n;
    }
}

public sealed class Structurer
{
    private const int MaxEmit = 64;
    public Analysis A;
    public Dictionary<int, int> Emitted = new();
    public int Dup;
    public Dictionary<int, Stat> LoopStmt = new();
    private Dictionary<(int, int), bool> _reachCache = new();

    public Structurer(Block entry) { A = new Analysis(entry); }

    private void Note(Block b)
    {
        int n = Emitted.TryGetValue(b.Id, out int old) ? old + 1 : 1;
        Emitted[b.Id] = n;
        if (n > 1) Dup++;
        if (n > MaxEmit) throw new StructError("block emitted too many times");
    }

    private HashSet<Block> RegionExits(Block b, Block s, LoopCtx? ctx)
    {
        if (ctx is not null && (ReferenceEquals(s, ctx.Cont) || ReferenceEquals(s, ctx.Brk))) return new HashSet<Block>();
        if (s.Preds.Count == 1 && ReferenceEquals(s.Preds[0], b) && !A.IsHeader(s))
        {
            List<Block> reg = A.DomSubtree(s);
            HashSet<int> ids = reg.Select(x => x.Id).ToHashSet();
            Dictionary<int, Block> ex = new();
            foreach (Block n in reg)
                foreach (Block x in n.Succs())
                    if (!ids.Contains(x.Id)) ex[x.Id] = x;
            if (ctx is not null)
            {
                ex.Remove(ctx.Cont.Id);
                if (ctx.Brk is not null) ex.Remove(ctx.Brk.Id);
            }
            return ex.Values.ToHashSet();
        }
        return new HashSet<Block> { s };
    }

    private bool Reaches(Block a, Block target)
    {
        (int, int) key = (a.Id, target.Id);
        if (_reachCache.TryGetValue(key, out bool cached)) return cached;
        HashSet<int> seen = new();
        Stack<Block> stack = new();
        stack.Push(a);
        bool res = false;
        while (stack.Count > 0)
        {
            Block x = stack.Pop();
            if (ReferenceEquals(x, target)) { res = true; break; }
            if (!seen.Add(x.Id)) continue;
            foreach (Block s in x.Succs())
            {
                if (A.Pre.ContainsKey(s.Id) && A.Pre.ContainsKey(x.Id) && A.Dominates(s, x)) continue;
                stack.Push(s);
            }
        }
        _reachCache[key] = res;
        return res;
    }

    private Block? IfFollow(Block b, LoopCtx? ctx)
    {
        Term t = b.Term!;
        Dictionary<int, Block> ex = new();
        foreach (Block s in new[] { t.T!, t.F! })
            foreach (Block x in RegionExits(b, s, ctx)) ex[x.Id] = x;
        ex.Remove(b.Id);
        List<Block> cands = ex.Values.OrderBy(x => A.Order.TryGetValue(x.Id, out int o) ? o : 1 << 30).ToList();
        if (cands.Count == 0) return null;
        if (cands.Count == 1) return cands[0];
        List<Block> real = cands.Where(c => !(c.Term is Term ct && (ct.Kind == "ret" || ct.Kind == "exit") && c.Stats.Count == 0
            && (ct.Kind == "exit" || ct.Vals.Count == 0))).ToList();
        if (real.Count > 0 && real.Count < cands.Count)
        {
            cands = real;
            if (cands.Count == 1) return cands[0];
        }
        foreach (Block c in cands)
            if (cands.All(o => ReferenceEquals(o, c) || Reaches(o, c))) return c;
        return cands[^1];
    }

    public List<Stat> Emit(Block? b, Block? follow, LoopCtx? ctx, bool first = false)
    {
        List<Stat> outp = new();
        while (b is not null)
        {
            if (ReferenceEquals(b, follow)) break;
            if (ctx is not null && !first)
            {
                if (ReferenceEquals(b, ctx.Cont)) { outp.Add(new Continue()); break; }
                if (ReferenceEquals(b, ctx.Brk)) { outp.Add(new Break()); break; }
            }
            if (A.IsHeader(b) && !(first && ctx is not null && ReferenceEquals(ctx.Header, b))
                && b.Term is Term ht && ht.Kind != "fornum" && ht.Kind != "forin")
            {
                (List<Stat> stats, Block? nxt) = EmitLoop(b, ctx);
                outp.AddRange(stats);
                b = nxt;
                first = false;
                continue;
            }
            if (b.Term is Term ft && (ft.Kind == "fornum" || ft.Kind == "forin"))
            {
                (List<Stat> stats, Block? nxt) = EmitFor(b, ctx, outp);
                outp.AddRange(stats);
                b = nxt;
                first = false;
                continue;
            }
            first = false;
            Note(b);
            bool dup = Emitted[b.Id] > 1;
            outp.AddRange(dup ? b.Stats.Select(x => (Stat)IrClone.Clone(x)).ToList() : b.Stats);
            Term t = b.Term ?? throw new StructError("missing terminator");
            if (dup && (t.Kind == "cond" || t.Kind == "ret"))
            {
                Term nt = t.Copy();
                if (t.Kind == "cond") nt.Cond = (Expr)IrClone.Clone(t.Cond!);
                else nt.Vals = t.Vals.Select(x => (Expr)IrClone.Clone(x)).ToList();
                t = nt;
            }
            switch (t.Kind)
            {
                case "goto": b = t.B; break;
                case "ret": outp.Add(new Return(new List<Expr>(t.Vals))); b = null; break;
                case "exit": b = null; break;
                case "cond":
                {
                    Block? fol = IfFollow(b, ctx);
                    List<Stat> th = Emit(t.T, fol ?? follow, ctx);
                    List<Stat> el = Emit(t.F, fol ?? follow, ctx);
                    if (fol is null) { FlatIf(outp, t.Cond!, th, el); b = null; }
                    else { outp.AddRange(Structure.MakeIf(t.Cond!, th, el)); b = fol; }
                    break;
                }
                default: throw new StructError("unknown terminator " + t.Kind);
            }
        }
        return outp;
    }

    private (List<Stat>, Block?) EmitFor(Block h, LoopCtx? ctx, List<Stat> outp)
    {
        Term t = h.Term!;
        bool numeric = t.Kind == "fornum";
        int bs = t.Base;
        if (outp.Count == 0) throw new StructError("for loop preparation not found before its header");
        Stat prepSt = outp[^1];
        if (numeric ? prepSt is not ForNumPrep || ((ForNumPrep)prepSt).Base != bs
                    : prepSt is not ForInPrep || ((ForInPrep)prepSt).Base != bs)
            throw new StructError("for loop preparation not found before its header");
        outp.RemoveAt(outp.Count - 1);
        Note(h);
        LoopCtx inner = new(h, h, t.F, ctx);
        List<Stat> body = Emit(t.T, null, inner);
        if (body.Count == 0 || body[0] is not LoopVars lvs) throw new StructError("for loop variables missing");
        body.RemoveAt(0);
        Structure.StripTrailingContinue(body);
        Stat st;
        if (numeric)
        {
            ForNumPrep fp = (ForNumPrep)prepSt;
            Expr? step = fp.Step;
            if (step is Number num && IsOne(num.Value)) step = null;
            Var v = lvs.Names[0].Var!;
            st = new NumFor(v.Name, fp.Start, fp.Stop, step, body, new List<Var> { v });
        }
        else
        {
            ForInPrep fp = (ForInPrep)prepSt;
            List<Expr> exprs = new(fp.Exprs);
            while (exprs.Count > 1 && exprs[^1] is Nil) exprs.RemoveAt(exprs.Count - 1);
            st = new GenFor(lvs.Names.Select(n => n.Var!.Name).ToList(), exprs, body, lvs.Names.Select(n => n.Var!).ToList());
        }
        LoopStmt[h.Id] = st;
        return (new List<Stat> { st }, t.F);
    }

    private static bool IsOne(object v) => v is long l ? l == 1 : v is double d ? d == 1.0 : v is int i && i == 1;

    private void FlatIf(List<Stat> outp, Expr cond, List<Stat> th, List<Stat> el)
    {
        bool tt = Structure.Terminates(th);
        bool te = Structure.Terminates(el);
        if (tt && te)
        {
            if (Structure.CountStats(th) <= Structure.CountStats(el))
            {
                outp.AddRange(Structure.MakeIf(cond, th, new List<Stat>()));
                outp.AddRange(el);
            }
            else
            {
                outp.AddRange(Structure.MakeIf(Structure.Negate(cond), el, new List<Stat>()));
                outp.AddRange(th);
            }
        }
        else if (tt)
        {
            outp.AddRange(Structure.MakeIf(cond, th, new List<Stat>()));
            outp.AddRange(el);
        }
        else if (te)
        {
            outp.AddRange(Structure.MakeIf(Structure.Negate(cond), el, new List<Stat>()));
            outp.AddRange(th);
        }
        else outp.AddRange(Structure.MakeIf(cond, th, el));
    }

    private (string, Block?, Block?) LoopFollow(Block h)
    {
        LoopInfo info = A.Loops[h.Id];
        Term t = h.Term!;
        if (t.Kind == "cond")
        {
            List<Block> ins = new[] { t.T!, t.F! }.Where(s => info.Body.ContainsKey(s.Id)).ToList();
            List<Block> outs = new[] { t.T!, t.F! }.Where(s => !info.Body.ContainsKey(s.Id)).ToList();
            if (ins.Count == 1 && outs.Count == 1) return ("while", outs[0], null);
        }
        if (info.Latches.Count == 1)
        {
            Block L = info.Latches[0];
            Term lt = L.Term!;
            if (!ReferenceEquals(L, h) && lt.Kind == "cond")
            {
                List<Block> outs = new[] { lt.T!, lt.F! }.Where(s => !info.Body.ContainsKey(s.Id)).ToList();
                if (outs.Count == 1 && (ReferenceEquals(lt.T, h) || ReferenceEquals(lt.F, h))) return ("repeat", outs[0], L);
            }
        }
        Dictionary<int, Block> exits = new();
        Dictionary<int, int> cnt = new();
        foreach (Block n in info.Body.Values)
            foreach (Block s in n.Succs())
                if (!info.Body.ContainsKey(s.Id))
                {
                    exits[s.Id] = s;
                    cnt[s.Id] = cnt.TryGetValue(s.Id, out int c) ? c + 1 : 1;
                }
        if (exits.Count == 0) return ("inf", null, null);
        if (exits.Count == 1) return ("inf", exits.Values.First(), null);
        List<Block> cands = exits.Values.OrderBy(x => A.Order.TryGetValue(x.Id, out int o) ? o : 1 << 30).ToList();
        foreach (Block c in cands)
            if (cands.All(o => ReferenceEquals(o, c) || Reaches(o, c))) return ("inf", c, null);
        List<Block> nonterm = cands.Where(c => !DeadEnd(c, info.Body)).ToList();
        if (nonterm.Count == 1) return ("inf", nonterm[0], null);
        return ("inf", cands.OrderByDescending(x => cnt[x.Id]).First(), null);
    }

    private bool DeadEnd(Block e, Dictionary<int, Block> body)
    {
        HashSet<int> seen = new();
        Stack<Block> stack = new();
        stack.Push(e);
        while (stack.Count > 0)
        {
            Block x = stack.Pop();
            if (!seen.Add(x.Id)) continue;
            if (body.ContainsKey(x.Id)) return false;
            if (x.Term is Term xt && xt.Kind == "exit") return false;
            foreach (Block s in x.Succs()) stack.Push(s);
            if (seen.Count > 2000) return false;
        }
        return true;
    }

    private (List<Stat>, Block?) EmitLoop(Block h, LoopCtx? ctx)
    {
        (string kind, Block? follow, Block? latch) = LoopFollow(h);
        if (kind == "while")
        {
            Term t = h.Term!;
            LoopInfo info = A.Loops[h.Id];
            if (h.Stats.Count != 0) { }
            else
            {
                LoopCtx inner = new(h, h, follow, ctx);
                Note(h);
                Expr cond;
                Block start;
                if (info.Body.ContainsKey(t.T!.Id)) { cond = t.Cond!; start = t.T; }
                else { cond = Structure.Negate(t.Cond!); start = t.F!; }
                List<Stat> b = Emit(start, null, inner);
                While wh = new(cond, b);
                LoopStmt[h.Id] = wh;
                return (new List<Stat> { wh }, follow);
            }
        }
        if (kind == "repeat" && latch is not null)
        {
            LoopCtx inner = new(h, latch, follow, ctx);
            List<Stat> b = Emit(h, latch, inner, true);
            Note(latch);
            b.AddRange(latch.Stats);
            Term lt = latch.Term!;
            Expr cond = ReferenceEquals(lt.T, follow) ? lt.Cond! : Structure.Negate(lt.Cond!);
            if (Structure.AnyContinue(b) && latch.Stats.Count != 0) { }
            else
            {
                Repeat r = new(b, cond);
                LoopStmt[h.Id] = r;
                return (new List<Stat> { r }, follow);
            }
        }
        LoopCtx innerLoop = new(h, h, follow, ctx);
        List<Stat> body = Emit(h, null, innerLoop, true);
        Stat w = LoopRefine(body);
        LoopStmt[h.Id] = w;
        return (new List<Stat> { w }, follow);
    }

    private static Stat LoopRefine(List<Stat> body)
    {
        Structure.StripTrailingContinue(body);
        if (body.Count > 0 && body[0] is If nif && nif.Tests.Count == 1 && nif.Orelse is null)
        {
            List<Stat> b = nif.Blocks[0];
            if (b.Count == 1 && b[0] is Break) return new While(Structure.Negate(nif.Tests[0]), body.Skip(1).ToList());
        }
        if (body.Count > 0 && body[^1] is If nif2 && nif2.Tests.Count == 1 && nif2.Orelse is null)
        {
            List<Stat> b = nif2.Blocks[0];
            if (b.Count == 1 && b[0] is Break && !Structure.AnyContinue(body.Take(body.Count - 1).ToList()))
                return new Repeat(body.Take(body.Count - 1).ToList(), nif2.Tests[0]);
        }
        return new While(new TrueE(), body);
    }

    public static List<Stat> Cleanup(List<Stat> stats, bool inLoop = false)
    {
        List<Stat> outp = new();
        foreach (Stat st0 in stats)
        {
            Stat st = st0;
            switch (st)
            {
                case While w:
                    Structure.StripTrailingContinue(w.Body);
                    w.Body = Cleanup(w.Body, true);
                    break;
                case Repeat rp:
                    Structure.StripTrailingContinue(rp.Body);
                    rp.Body = Cleanup(rp.Body, true);
                    break;
                case NumFor nf:
                    Structure.StripTrailingContinue(nf.Body);
                    nf.Body = Cleanup(nf.Body, true);
                    break;
                case GenFor gf:
                    Structure.StripTrailingContinue(gf.Body);
                    gf.Body = Cleanup(gf.Body, true);
                    break;
                case Do d: d.Body = Cleanup(d.Body, inLoop); break;
                case If nif:
                {
                    for (int i = 0; i < nif.Blocks.Count; i++) nif.Blocks[i] = Cleanup(nif.Blocks[i], inLoop);
                    nif.Orelse = nif.Orelse is null ? null : Cleanup(nif.Orelse, inLoop);
                    while (nif.Blocks.Count > 1 && nif.Blocks[^1].Count == 0 && nif.Orelse is null)
                        nif.Blocks.RemoveAt(nif.Blocks.Count - 1);
                    if (nif.Blocks.Count == 1 && nif.Blocks[0].Count == 0 && nif.Orelse is not null)
                        st = Structure.MakeIf(Structure.Negate(nif.Tests[0]), nif.Orelse, new List<Stat>())[0];
                    else if (nif.Orelse is not null && nif.Orelse.Count == 1 && nif.Orelse[0] is If inner)
                    {
                        nif.Tests.AddRange(inner.Tests);
                        nif.Blocks.AddRange(inner.Blocks);
                        nif.Orelse = inner.Orelse;
                    }
                    break;
                }
            }
            outp.Add(st);
            if (st is Return or Break or Continue) break;
        }
        return outp;
    }

    private static Block Dedupe(Block entry)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            List<Block> bl = Cfg.ComputePreds(entry);
            Dictionary<string, Block> sig = new();
            Dictionary<int, Block> repl = new();
            foreach (Block b in bl)
            {
                string ts;
                Term? t = b.Term;
                if (t is null) continue;
                switch (t.Kind)
                {
                    case "goto": ts = "goto," + t.B!.Id.ToString(CultureInfo.InvariantCulture); break;
                    case "cond": ts = "cond," + Structure.ExprSrc(t.Cond!) + "," + t.T!.Id.ToString(CultureInfo.InvariantCulture) + "," + t.F!.Id.ToString(CultureInfo.InvariantCulture); break;
                    case "ret": ts = "ret," + string.Join(",", t.Vals.Select(Structure.ExprSrc)); break;
                    case "fornum":
                    case "forin": continue;
                    default: ts = t.Kind; break;
                }
                string key = Structure.Sig(b.Stats) + "\u0001" + ts;
                if (sig.TryGetValue(key, out Block? first) && !ReferenceEquals(first, b)) repl[b.Id] = first;
                else sig[key] = b;
            }
            if (repl.Count == 0) break;
            foreach (Block b in bl)
                foreach (Block sx in b.Succs().ToList())
                    if (repl.TryGetValue(sx.Id, out Block? newer))
                    {
                        b.Term = Cfg.Retarget(b.Term!, sx, newer);
                        changed = true;
                    }
            if (repl.TryGetValue(entry.Id, out Block? ne)) { entry = ne; changed = true; }
        }
        return entry;
    }

    public static (List<Stat>, Structurer) StructureIr(Block entry0)
    {
        Block entry = Cfg.Simplify(entry0);
        entry = Dedupe(entry);
        entry = Cfg.Simplify(entry);
        while (Structure.MergeConditions(entry)) entry = Cfg.Simplify(entry);
        if (IrreducibleEdges(entry, out List<(Block, Block)> edges))
        {
            entry = MakeReducible(entry);
            while (Structure.MergeConditions(entry)) entry = Cfg.Simplify(entry);
        }
        Structurer s = new(entry);
        List<Stat> body = s.Emit(entry, null, null);
        return (Cleanup(body), s);
    }

    private static bool IrreducibleEdges(Block entry, out List<(Block, Block)> edges)
    {
        Analysis A = new(entry);
        Dictionary<int, int> color = new();
        List<(Block, Block)> outp = new();
        List<(Block, int)> stack = new() { (entry, 0) };
        color[entry.Id] = 1;
        while (stack.Count > 0)
        {
            (Block b, int idx) = stack[^1];
            List<Block> succs = b.Succs();
            bool adv = false;
            for (int i = idx; i < succs.Count; i++)
            {
                Block s = succs[i];
                int c = color.TryGetValue(s.Id, out int cc) ? cc : 0;
                if (c == 0)
                {
                    color[s.Id] = 1;
                    stack[^1] = (b, i + 1);
                    stack.Add((s, 0));
                    adv = true;
                    break;
                }
                if (c == 1 && !A.Dominates(s, b)) outp.Add((b, s));
            }
            if (!adv) { color[b.Id] = 2; stack.RemoveAt(stack.Count - 1); }
        }
        edges = outp;
        return outp.Count > 0;
    }

    private static Block SplitNode(Block b, Block pred)
    {
        Block nb = new(b.Stats.Select(x => (Stat)IrClone.Clone(x)).ToList(), null, b.Tag);
        Term t = b.Term ?? throw new StructError("missing terminator");
        nb.Term = t.Kind switch
        {
            "cond" => Term.Branch((Expr)IrClone.Clone(t.Cond!), t.T!, t.F!),
            "ret" => Term.Ret(t.Vals.Select(x => (Expr)IrClone.Clone(x)).ToList()),
            _ => t
        };
        pred.Term = Cfg.Retarget(pred.Term!, b, nb);
        return nb;
    }

    private static List<List<Block>> Sccs(Block entry)
    {
        Dictionary<int, int> index = new();
        Dictionary<int, int> low = new();
        HashSet<int> on = new();
        Stack<Block> st = new();
        List<List<Block>> outp = new();
        int counter = 0;
        foreach (Block root in Cfg.Reachable(entry))
        {
            if (index.ContainsKey(root.Id)) continue;
            List<(Block, int)> work = new() { (root, 0) };
            index[root.Id] = low[root.Id] = counter++;
            st.Push(root);
            on.Add(root.Id);
            while (work.Count > 0)
            {
                (Block b, int idx) = work[^1];
                List<Block> succs = b.Succs();
                bool adv = false;
                for (int i = idx; i < succs.Count; i++)
                {
                    Block s = succs[i];
                    if (!index.ContainsKey(s.Id))
                    {
                        index[s.Id] = low[s.Id] = counter++;
                        st.Push(s);
                        on.Add(s.Id);
                        work[^1] = (b, i + 1);
                        work.Add((s, 0));
                        adv = true;
                        break;
                    }
                    if (on.Contains(s.Id)) low[b.Id] = Math.Min(low[b.Id], index[s.Id]);
                }
                if (adv) continue;
                work.RemoveAt(work.Count - 1);
                if (work.Count > 0)
                {
                    Block p = work[^1].Item1;
                    low[p.Id] = Math.Min(low[p.Id], low[b.Id]);
                }
                if (low[b.Id] == index[b.Id])
                {
                    List<Block> comp = new();
                    while (true)
                    {
                        Block x = st.Pop();
                        on.Remove(x.Id);
                        comp.Add(x);
                        if (ReferenceEquals(x, b)) break;
                    }
                    outp.Add(comp);
                }
            }
        }
        return outp;
    }

    private static int RegionSize(Block v, HashSet<int> members, HashSet<int> entries)
    {
        HashSet<int> seen = new() { v.Id };
        Stack<Block> stack = new();
        stack.Push(v);
        int n = 0;
        while (stack.Count > 0)
        {
            Block x = stack.Pop();
            n += 1 + x.Stats.Count;
            foreach (Block s in x.Succs())
                if (members.Contains(s.Id) && !seen.Contains(s.Id) && !entries.Contains(s.Id))
                {
                    seen.Add(s.Id);
                    stack.Push(s);
                }
        }
        return n;
    }

    private static Block MakeReducible(Block entry)
    {
        int n = 0;
        while (n < 300)
        {
            IrreducibleEdges(entry, out List<(Block, Block)> edges);
            if (edges.Count == 0) return entry;
            Cfg.ComputePreds(entry);
            bool changed = false;
            foreach (List<Block> comp in Sccs(entry))
            {
                if (comp.Count < 2) continue;
                HashSet<int> members = comp.Select(x => x.Id).ToHashSet();
                List<Block> entries = comp.Where(x => ReferenceEquals(x, entry) || x.Preds.Any(p => !members.Contains(p.Id))).ToList();
                if (entries.Count < 2) continue;
                HashSet<int> eids = entries.Select(x => x.Id).ToHashSet();
                Block header = entries.OrderByDescending(x => (x.Term is Term xt && (xt.Kind == "fornum" || xt.Kind == "forin") ? 1 : 0))
                    .ThenByDescending(x => RegionSize(x, members, eids)).First();
                foreach (Block v in entries)
                {
                    if (ReferenceEquals(v, header)) continue;
                    if (v.Term is Term vt && (vt.Kind == "fornum" || vt.Kind == "forin")) throw new StructError("irreducible for loop");
                    foreach (Block p in v.Preds.Where(p => !members.Contains(p.Id)).ToList())
                    {
                        SplitNode(v, p);
                        n++;
                        changed = true;
                    }
                }
                if (changed) break;
            }
            if (!changed)
            {
                (Block u, Block v) = edges[0];
                if (v.Term is Term vt2 && (vt2.Kind == "fornum" || vt2.Kind == "forin")) throw new StructError("irreducible for loop");
                SplitNode(v, u);
                n++;
            }
            entry = Cfg.Simplify(entry);
        }
        throw new StructError("could not make the flow graph reducible");
    }
}
