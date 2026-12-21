global using Structure = MoonVeil.Core.Flow.Structurer;
using MoonVeil.Core.Ast;
using ForNumPrep = MoonVeil.Core.Decode.ForNumPrep;
using ForInPrep = MoonVeil.Core.Decode.ForInPrep;
using LoopVars = MoonVeil.Core.Decode.LoopVars;

namespace MoonVeil.Core.Flow;

public sealed class StructError : Exception
{
    public StructError(string msg) : base(msg) { }
}

internal sealed class LoopCtx
{
    public Block Header;
    public Block Cont;
    public Block? Brk;
    public LoopCtx? Parent;

    public LoopCtx(Block header, Block cont, Block? brk, LoopCtx? parent)
    {
        Header = header;
        Cont = cont;
        Brk = brk;
        Parent = parent;
    }
}

internal sealed class Struct
{
    private const int MaxEmit = 64;
    private readonly Analysis _a;
    private readonly Dictionary<int, int> _emitted = new();
    private readonly Dictionary<int, Stat> _loopStmt = new();
    private readonly Dictionary<(int, int), bool> _reachCache = new();
    private int _dup;

    public Struct(Block entry) => _a = new Analysis(entry);

    private void Note(Block b)
    {
        int n = _emitted.TryGetValue(b.Id, out var v) ? v + 1 : 1;
        _emitted[b.Id] = n;
        if (n > 1) _dup++;
        if (n > MaxEmit) throw new StructError("block B" + b.Id + " emitted too many times (irreducible flow?)");
    }

    private List<Block> RegionExits(Block b, Block s, LoopCtx? ctx)
    {
        if (ctx is not null && (ReferenceEquals(s, ctx.Cont) || ReferenceEquals(s, ctx.Brk))) return new List<Block>();
        if (s.Preds.Count == 1 && ReferenceEquals(s.Preds[0], b) && !_a.IsHeader(s))
        {
            var reg = _a.DomSubtree(s);
            var ids = new HashSet<int>();
            foreach (var x in reg) ids.Add(x.Id);
            var ex = new Dictionary<int, Block>();
            foreach (var n in reg)
                foreach (var x in n.Succs())
                    if (!ids.Contains(x.Id)) ex[x.Id] = x;
            if (ctx is not null)
            {
                ex.Remove(ctx.Cont.Id);
                if (ctx.Brk is not null) ex.Remove(ctx.Brk.Id);
            }
            return new List<Block>(ex.Values);
        }
        return new List<Block> { s };
    }

    private bool Reaches(Block a, Block target)
    {
        var key = (a.Id, target.Id);
        if (_reachCache.TryGetValue(key, out var cached)) return cached;
        var seen = new HashSet<int>();
        var stk = new Stack<Block>();
        stk.Push(a);
        bool res = false;
        while (stk.Count > 0)
        {
            var x = stk.Pop();
            if (ReferenceEquals(x, target))
            {
                res = true;
                break;
            }
            if (!seen.Add(x.Id)) continue;
            foreach (var s in x.Succs())
            {
                if (_a.Pre.ContainsKey(s.Id) && _a.Pre.ContainsKey(x.Id) && _a.Dominates(s, x)) continue;
                stk.Push(s);
            }
        }
        _reachCache[key] = res;
        return res;
    }

    private Block? IfFollow(Block b, LoopCtx? ctx)
    {
        var t = b.Term!;
        var ex = new Dictionary<int, Block>();
        foreach (var s in new List<Block> { t.A!, t.B! })
            foreach (var x in RegionExits(b, s, ctx)) ex[x.Id] = x;
        ex.Remove(b.Id);
        int Key(Block x) => _a.Order.TryGetValue(x.Id, out var v) ? v : 1 << 30;
        var cands = new List<Block>(ex.Values);
        cands.Sort((x, y) => Key(x).CompareTo(Key(y)));
        if (cands.Count == 0) return null;
        if (cands.Count == 1) return cands[0];
        var real = cands.FindAll(c =>
        {
            var ct = c.Term;
            if (c.Stats.Count != 0 || ct is null || ct.K is not (Tk.Ret or Tk.Exit)) return false;
            return ct.K == Tk.Exit || ct.Xs is null || ct.Xs.Count == 0;
        });
        if (real.Count > 0 && real.Count < cands.Count)
        {
            cands = real;
            if (cands.Count == 1) return cands[0];
        }
        foreach (var c in cands)
        {
            bool ok = true;
            foreach (var o in cands)
                if (!ReferenceEquals(o, c) && !Reaches(o, c))
                {
                    ok = false;
                    break;
                }
            if (ok) return c;
        }
        return cands[^1];
    }

    public List<Stat> Emit(Block? b, Block? follow, LoopCtx? ctx, bool first = false)
    {
        var result = new List<Stat>();
        while (b is not null)
        {
            if (ReferenceEquals(b, follow)) break;
            if (ctx is not null && !first)
            {
                if (ReferenceEquals(b, ctx.Cont))
                {
                    result.Add(new Continue());
                    break;
                }
                if (ReferenceEquals(b, ctx.Brk))
                {
                    result.Add(new Break());
                    break;
                }
            }
            bool loopHeader = _a.IsHeader(b) && !(first && ctx is not null && ReferenceEquals(ctx.Header, b)) &&
                              b.Term is not null && b.Term.K is not (Tk.ForNum or Tk.ForIn);
            if (loopHeader)
            {
                var (stats, nxt) = EmitLoop(b, ctx);
                result.AddRange(stats);
                b = nxt;
                first = false;
                continue;
            }
            var bt = b.Term;
            if (bt is not null && bt.K is Tk.ForNum or Tk.ForIn)
            {
                var (stats, nxt) = EmitFor(b, ctx, result);
                result.AddRange(stats);
                b = nxt;
                first = false;
                continue;
            }
            first = false;
            Note(b);
            bool dup = _emitted[b.Id] > 1;
            if (dup) result.AddRange(Cfg.CloneStats(b.Stats));
            else result.AddRange(b.Stats);
            var t = dup && bt is not null && bt.K is Tk.Cond or Tk.Ret
                ? bt.K == Tk.Cond ? Term.Br((Expr)AstOps.Clone(bt.E!), bt.A!, bt.B!) : Term.Ret(Cfg.CloneExprs(bt.Xs!))
                : bt;
            if (t is null) break;
            switch (t.K)
            {
                case Tk.Go:
                    b = t.A;
                    break;
                case Tk.Ret:
                    result.Add(new Return(new List<Expr>(t.Xs!)));
                    b = null;
                    break;
                case Tk.Exit:
                    b = null;
                    break;
                case Tk.Cond:
                {
                    var fol = IfFollow(b, ctx);
                    var th = Emit(t.A, fol ?? follow, ctx);
                    var el = Emit(t.B, fol ?? follow, ctx);
                    if (fol is null)
                    {
                        FlatIf(result, t.E!, th, el);
                        b = null;
                    }
                    else
                    {
                        result.Add(Structurer.MakeIf(t.E!, th, el));
                        b = fol;
                    }
                    break;
                }
                default:
                    throw new StructError("unknown terminator " + t.K);
            }
        }
        return result;
    }

    private (List<Stat>, Block?) EmitFor(Block h, LoopCtx? ctx, List<Stat> result)
    {
        var kind = h.Term!.K;
        int bas = h.Term.Base;
        Block lv = h.Term.A!, exit = h.Term.B!;
        bool prepOk = result.Count > 0 &&
                      (kind == Tk.ForNum ? result[^1] is ForNumPrep : result[^1] is ForInPrep) &&
                      (kind == Tk.ForNum ? ((ForNumPrep)result[^1]).Base : ((ForInPrep)result[^1]).Base) == bas;
        if (!prepOk) throw new StructError("for loop preparation not found before its header");
        var prep = result[^1];
        result.RemoveAt(result.Count - 1);
        Note(h);
        var inner = new LoopCtx(h, h, exit, ctx);
        var body = Emit(lv, null, inner);
        if (body.Count == 0 || body[0] is not LoopVars) throw new StructError("for loop variables missing");
        var lvst = (LoopVars)body[0];
        body.RemoveAt(0);
        Structurer.StripTrailingContinue(body);
        Stat st;
        if (kind == Tk.ForNum)
        {
            var fp = (ForNumPrep)prep;
            Expr? step = fp.Step;
            if (step is Number num && AstOps.NumVal(num) == 1.0) step = null;
            st = new NumFor(lvst.Vars[0].Name, fp.Start, fp.Stop, step, body, lvst.Vars);
        }
        else
        {
            var fp = (ForInPrep)prep;
            var exprs = new List<Expr>(fp.Exprs);
            while (exprs.Count > 1 && exprs[^1] is Nil) exprs.RemoveAt(exprs.Count - 1);
            st = new GenFor(lvst.Vars.ConvertAll(v => v.Name), exprs, body, lvst.Vars);
        }
        _loopStmt[h.Id] = st;
        return (new List<Stat> { st }, exit);
    }

    private void FlatIf(List<Stat> result, Expr cond, List<Stat> th, List<Stat> el)
    {
        bool tt = Structurer.Terminates(th), te = Structurer.Terminates(el);
        if (tt && te)
        {
            if (Structurer.CountStats(th) <= Structurer.CountStats(el))
            {
                result.Add(Structurer.MakeIf(cond, th, new List<Stat>()));
                result.AddRange(el);
            }
            else
            {
                result.Add(Structurer.MakeIf(Structurer.Negate(cond), el, new List<Stat>()));
                result.AddRange(th);
            }
        }
        else if (tt)
        {
            result.Add(Structurer.MakeIf(cond, th, new List<Stat>()));
            result.AddRange(el);
        }
        else if (te)
        {
            result.Add(Structurer.MakeIf(Structurer.Negate(cond), el, new List<Stat>()));
            result.AddRange(th);
        }
        else result.Add(Structurer.MakeIf(cond, th, el));
    }

    private (string, Block?, Block?) LoopFollow(Block h)
    {
        var li = _a.Loops[h.Id];
        var t = h.Term!;
        if (t.K == Tk.Cond)
        {
            var ins = new List<Block>();
            var outs = new List<Block>();
            foreach (var s in new List<Block> { t.A!, t.B! })
                (li.Body.ContainsKey(s.Id) ? ins : outs).Add(s);
            if (ins.Count == 1 && outs.Count == 1) return ("while", outs[0], null);
        }
        if (li.Latches.Count == 1)
        {
            var l = li.Latches[0];
            var lt = l.Term;
            if (!ReferenceEquals(l, h) && lt is not null && lt.K == Tk.Cond)
            {
                var outs = new List<Block>();
                foreach (var s in new List<Block> { lt.A!, lt.B! })
                    if (!li.Body.ContainsKey(s.Id)) outs.Add(s);
                if (outs.Count == 1 && (ReferenceEquals(lt.A, h) || ReferenceEquals(lt.B, h)))
                    return ("repeat", outs[0], l);
            }
        }
        var exits = new Dictionary<int, Block>();
        var cnt = new Dictionary<int, int>();
        foreach (var n in li.Body.Values)
            foreach (var s in n.Succs())
                if (!li.Body.ContainsKey(s.Id))
                {
                    exits[s.Id] = s;
                    cnt.TryGetValue(s.Id, out var c);
                    cnt[s.Id] = c + 1;
                }
        if (exits.Count == 0) return ("inf", null, null);
        if (exits.Count == 1) return ("inf", new List<Block>(exits.Values)[0], null);
        int Key(Block x) => _a.Order.TryGetValue(x.Id, out var v) ? v : 1 << 30;
        var cands = new List<Block>(exits.Values);
        cands.Sort((x, y) => Key(x).CompareTo(Key(y)));
        foreach (var c in cands)
        {
            bool ok = true;
            foreach (var o in cands)
                if (!ReferenceEquals(o, c) && !Reaches(o, c))
                {
                    ok = false;
                    break;
                }
            if (ok) return ("inf", c, null);
        }
        var nonterm = cands.FindAll(c => !DeadEnd(c, li.Body));
        if (nonterm.Count == 1) return ("inf", nonterm[0], null);
        var best = cands[0];
        foreach (var c in cands)
            if (cnt.GetValueOrDefault(c.Id) > cnt.GetValueOrDefault(best.Id)) best = c;
        return ("inf", best, null);
    }

    private bool DeadEnd(Block e, Dictionary<int, Block> body)
    {
        var seen = new HashSet<int>();
        var stk = new Stack<Block>();
        stk.Push(e);
        while (stk.Count > 0)
        {
            var x = stk.Pop();
            if (!seen.Add(x.Id)) continue;
            if (body.ContainsKey(x.Id)) return false;
            if (x.Term is not null && x.Term.K == Tk.Exit) return false;
            foreach (var s in x.Succs()) stk.Push(s);
            if (seen.Count > 2000) return false;
        }
        return true;
    }

    private (List<Stat>, Block?) EmitLoop(Block h, LoopCtx? ctx)
    {
        var (kind, follow, latch) = LoopFollow(h);
        if (kind == "while")
        {
            var t = h.Term!;
            var li = _a.Loops[h.Id];
            if (h.Stats.Count == 0)
            {
                var inner = new LoopCtx(h, h, follow, ctx);
                Note(h);
                Expr cond;
                Block start;
                if (li.Body.ContainsKey(t.A!.Id))
                {
                    cond = t.E!;
                    start = t.A!;
                }
                else
                {
                    cond = Structurer.Negate(t.E!);
                    start = t.B!;
                }
                var b = Emit(start, null, inner);
                var w = new While(cond, b);
                _loopStmt[h.Id] = w;
                return (new List<Stat> { w }, follow);
            }
        }
        if (kind == "repeat")
        {
            var l = latch!;
            var inner = new LoopCtx(h, l, follow, ctx);
            var b = Emit(h, l, inner, true);
            Note(l);
            b.AddRange(l.Stats);
            var lt = l.Term!;
            var cond = ReferenceEquals(lt.A, follow) ? lt.E! : Structurer.Negate(lt.E!);
            if (!Structurer.AnyContinue(b) || l.Stats.Count == 0)
            {
                var r = new Repeat(b, cond);
                _loopStmt[h.Id] = r;
                return (new List<Stat> { r }, follow);
            }
        }
        var inner2 = new LoopCtx(h, h, follow, ctx);
        var body = Emit(h, null, inner2, true);
        var loop = Structurer.LoopRefine(body);
        _loopStmt[h.Id] = loop;
        return (new List<Stat> { loop }, follow);
    }
}

public static class Structurer
{
    public static Expr Negate(Expr c)
    {
        switch (c)
        {
            case UnOp u when u.Op == "not":
                return u.Operand;
            case Paren p:
                return Negate(p.Expr);
            case BinOp b:
                if (b.Op == "==") return new BinOp("~=", b.Left, b.Right);
                if (b.Op == "~=") return new BinOp("==", b.Left, b.Right);
                if (b.Op == "and") return new BinOp("or", Negate(b.Left), Negate(b.Right));
                if (b.Op == "or") return new BinOp("and", Negate(b.Left), Negate(b.Right));
                break;
            case TrueE:
                return new FalseE();
            case FalseE:
            case Nil:
                return new TrueE();
        }
        return new UnOp("not", c);
    }

    public static bool Terminates(List<Stat> stats)
    {
        if (stats.Count == 0) return false;
        var last = stats[^1];
        switch (last)
        {
            case Return:
            case Break:
            case Continue:
                return true;
            case If nif:
                if (nif.Orelse is null) return false;
                for (int i = 0; i < nif.Blocks.Count; i++)
                    if (!Terminates(nif.Blocks[i])) return false;
                return Terminates(nif.Orelse);
            case Do d:
                return Terminates(d.Body);
            case CallStat cs:
                return cs.Call.Func is Name n && n.Var is null && n.Text == "error";
            default:
                return false;
        }
    }

    public static bool AnyContinue(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            if (st is Continue) return true;
            if (st is If nif)
            {
                foreach (var b in nif.Blocks) if (AnyContinue(b)) return true;
                if (nif.Orelse is not null && AnyContinue(nif.Orelse)) return true;
            }
            if (st is Do d && AnyContinue(d.Body)) return true;
        }
        return false;
    }

    public static bool AnyBreak(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            if (st is Break) return true;
            if (st is If nif)
            {
                foreach (var b in nif.Blocks) if (AnyBreak(b)) return true;
                if (nif.Orelse is not null && AnyBreak(nif.Orelse)) return true;
            }
            if (st is Do d && AnyBreak(d.Body)) return true;
        }
        return false;
    }

    public static int CountStats(List<Stat> stats)
    {
        int n = 0;
        foreach (var st in stats)
        {
            n++;
            foreach (var b in AstOps.SubBlocks(st)) n += CountStats(b);
        }
        return n;
    }

    public static If MakeIf(Expr cond, List<Stat> th, List<Stat> el)
    {
        if (th.Count == 0 && el.Count == 0)
            return new If(new List<Expr> { cond }, new List<List<Stat>> { new List<Stat>() }, null);
        if (th.Count == 0) return MakeIf(Negate(cond), el, new List<Stat>());
        var clauses = new List<Expr> { cond };
        var blocks = new List<List<Stat>> { th };
        List<Stat>? orelse = el.Count == 0 ? null : el;
        if (orelse is not null && orelse.Count == 1 && orelse[0] is If inner)
        {
            clauses.AddRange(inner.Tests);
            blocks.AddRange(inner.Blocks);
            orelse = inner.Orelse;
        }
        return new If(clauses, blocks, orelse);
    }

    public static void StripTrailingContinue(List<Stat> body)
    {
        if (body.Count == 0) return;
        var last = body[^1];
        if (last is Continue)
        {
            body.RemoveAt(body.Count - 1);
            return;
        }
        if (last is If nif)
        {
            foreach (var b in nif.Blocks) StripTrailingContinue(b);
            if (nif.Orelse is not null) StripTrailingContinue(nif.Orelse);
        }
    }

    public static Stat LoopRefine(List<Stat> body)
    {
        StripTrailingContinue(body);
        if (body.Count > 0 && body[0] is If first && first.Tests.Count == 1 && first.Orelse is null)
        {
            var b = first.Blocks[0];
            if (b.Count == 1 && b[0] is Break) return new While(Negate(first.Tests[0]), body.GetRange(1, body.Count - 1));
        }
        if (body.Count > 0 && body[^1] is If last && last.Tests.Count == 1 && last.Orelse is null)
        {
            var b = last.Blocks[0];
            if (b.Count == 1 && b[0] is Break && !AnyContinue(body.GetRange(0, body.Count - 1)))
                return new Repeat(body.GetRange(0, body.Count - 1), last.Tests[0]);
        }
        return new While(new TrueE(), body);
    }

    public static List<Stat> Cleanup(List<Stat> stats, bool inLoop = false)
    {
        var result = new List<Stat>();
        for (int idx = 0; idx < stats.Count; idx++)
        {
            var st = stats[idx];
            switch (st)
            {
                case While w:
                    StripTrailingContinue(w.Body);
                    w.Body = Cleanup(w.Body, true);
                    break;
                case Repeat rp:
                    StripTrailingContinue(rp.Body);
                    rp.Body = Cleanup(rp.Body, true);
                    break;
                case NumFor nf:
                    StripTrailingContinue(nf.Body);
                    nf.Body = Cleanup(nf.Body, true);
                    break;
                case GenFor gf:
                    StripTrailingContinue(gf.Body);
                    gf.Body = Cleanup(gf.Body, true);
                    break;
                case Do d:
                    d.Body = Cleanup(d.Body, inLoop);
                    break;
                case If nif:
                {
                    var tests = new List<Expr>();
                    var blocks = new List<List<Stat>>();
                    for (int i = 0; i < nif.Tests.Count; i++)
                    {
                        tests.Add(nif.Tests[i]);
                        blocks.Add(Cleanup(nif.Blocks[i], inLoop));
                    }
                    nif.Tests = tests;
                    nif.Blocks = blocks;
                    nif.Orelse = nif.Orelse is null ? null : Cleanup(nif.Orelse, inLoop);
                    if (nif.Orelse is not null && nif.Orelse.Count == 0) nif.Orelse = null;
                    while (nif.Tests.Count > 1 && nif.Blocks[^1].Count == 0 && nif.Orelse is null)
                    {
                        nif.Tests.RemoveAt(nif.Tests.Count - 1);
                        nif.Blocks.RemoveAt(nif.Blocks.Count - 1);
                    }
                    if (nif.Tests.Count == 1 && nif.Blocks[0].Count == 0 && nif.Orelse is not null)
                        st = MakeIf(Negate(nif.Tests[0]), nif.Orelse, new List<Stat>());
                    else if (nif.Orelse is not null && nif.Orelse.Count == 1 && nif.Orelse[0] is If inner)
                    {
                        nif.Tests.AddRange(inner.Tests);
                        nif.Blocks.AddRange(inner.Blocks);
                        nif.Orelse = inner.Orelse;
                    }
                    break;
                }
            }
            result.Add(st);
            if (st is Return or Break or Continue) break;
        }
        return result;
    }

    public static bool MergeConditions(Block entry)
    {
        bool changed = true, any = false;
        while (changed)
        {
            changed = false;
            foreach (var b in Cfg.ComputePreds(entry))
            {
                var t = b.Term;
                if (t is null || t.K != Tk.Cond) continue;
                var c1 = t.E!;
                var t1 = t.A!;
                var f1 = t.B!;
                foreach (var side in new List<Block> { t1, f1 })
                {
                    var x = side;
                    if (ReferenceEquals(x, b) || x.Stats.Count != 0 || x.Term is null || x.Term.K != Tk.Cond ||
                        x.Preds.Count != 1) continue;
                    var xt = x.Term;
                    var c2 = xt.E!;
                    var t2 = xt.A!;
                    var f2 = xt.B!;
                    if (ReferenceEquals(side, t1))
                    {
                        if (ReferenceEquals(f2, f1)) b.Term = Term.Br(new BinOp("and", c1, c2), t2, f1);
                        else if (ReferenceEquals(t2, f1)) b.Term = Term.Br(new BinOp("and", c1, Negate(c2)), f2, f1);
                        else continue;
                    }
                    else
                    {
                        if (ReferenceEquals(t2, t1)) b.Term = Term.Br(new BinOp("or", c1, c2), t1, f2);
                        else if (ReferenceEquals(f2, t1)) b.Term = Term.Br(new BinOp("or", c1, Negate(c2)), t1, t2);
                        else continue;
                    }
                    x.Term = Term.End();
                    changed = true;
                    any = true;
                    break;
                }
                if (changed) break;
            }
        }
        return any;
    }

    public static Block Dedupe(Block entry)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            var bl = Cfg.ComputePreds(entry);
            var sig = new Dictionary<string, Block>();
            var repl = new Dictionary<int, Block>();
            foreach (var b in bl)
            {
                var t = b.Term;
                string ts;
                if (t is null) ts = "x";
                else if (t.K == Tk.Go) ts = "goto:" + t.A!.Id;
                else if (t.K == Tk.Cond) ts = "cond:" + Cfg.Src(t.E!) + ":" + t.A!.Id + ":" + t.B!.Id;
                else if (t.K == Tk.Ret) ts = "ret:" + string.Join(",", t.Xs!.ConvertAll(Cfg.Src));
                else if (t.K is Tk.ForNum or Tk.ForIn) continue;
                else ts = t.K.ToString();
                string key = Cfg.Source(b.Stats) + "\u0001" + ts;
                if (sig.TryGetValue(key, out var other) && !ReferenceEquals(other, b)) repl[b.Id] = other;
                else sig[key] = b;
            }
            if (repl.Count == 0) break;
            foreach (var b in bl)
                foreach (var sx in b.Succs())
                    if (repl.TryGetValue(sx.Id, out var r))
                    {
                        b.Term = Cfg.Retarget(b.Term!, sx, r);
                        changed = true;
                    }
            if (repl.TryGetValue(entry.Id, out var ne))
            {
                entry = ne;
                changed = true;
            }
        }
        return entry;
    }

    public static Block Prepare(Block entry)
    {
        entry = Cfg.Simplify(entry);
        entry = Dedupe(entry);
        entry = Cfg.Simplify(entry);
        while (MergeConditions(entry)) entry = Cfg.Simplify(entry);
        return entry;
    }

    public static List<Stat> Structure(CfgEntry cfg) => Structure(cfg.Entry);

    public static List<Stat> Structure(Block entry)
    {
        entry = Prepare(entry);
        var s = new Struct(entry);
        var body = s.Emit(entry, null, null);
        return Cleanup(body);
    }

    public static List<Stat> StructureIr(CfgEntry cfg) => StructureIr(cfg.Entry);

    public static List<Stat> StructureIr(Block entry)
    {
        entry = Prepare(entry);
        if (IrreducibleEdges(entry).Count > 0)
        {
            entry = MakeReducible(entry);
            while (MergeConditions(entry)) entry = Cfg.Simplify(entry);
        }
        var s = new Struct(entry);
        var body = s.Emit(entry, null, null);
        return Cleanup(body);
    }

    public static List<(Block, Block)> IrreducibleEdges(Block entry)
    {
        var a = new Analysis(entry);
        var color = new Dictionary<int, int> { [entry.Id] = 1 };
        var outp = new List<(Block, Block)>();
        var stack = new List<(Block B, List<Block> Ss, int I)> { (entry, entry.Succs(), 0) };
        while (stack.Count > 0)
        {
            var fr = stack[^1];
            Block? nxt = null;
            while (fr.I < fr.Ss.Count)
            {
                var s = fr.Ss[fr.I++];
                int c = color.TryGetValue(s.Id, out var v) ? v : 0;
                if (c == 0)
                {
                    nxt = s;
                    break;
                }
                if (c == 1 && !a.Dominates(s, fr.B)) outp.Add((fr.B, s));
            }
            stack[^1] = fr;
            if (nxt is null)
            {
                color[fr.B.Id] = 2;
                stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                color[nxt.Id] = 1;
                stack.Add((nxt, nxt.Succs(), 0));
            }
        }
        return outp;
    }

    public static Block SplitNode(Block b, Block pred)
    {
        var nb = new Block(Cfg.CloneStats(b.Stats), null, b.Tag);
        var t = b.Term!;
        nb.Term = t.K switch
        {
            Tk.Cond => Term.Br((Expr)AstOps.Clone(t.E!), t.A!, t.B!),
            Tk.Ret => Term.Ret(Cfg.CloneExprs(t.Xs!)),
            _ => t
        };
        pred.Term = Cfg.Retarget(pred.Term!, b, nb);
        return nb;
    }

    public static List<List<Block>> Sccs(Block entry)
    {
        var index = new Dictionary<int, int>();
        var low = new Dictionary<int, int>();
        var on = new HashSet<int>();
        var st = new Stack<Block>();
        var outp = new List<List<Block>>();
        int counter = 0;
        foreach (var root in Cfg.Reachable(entry))
        {
            if (index.ContainsKey(root.Id)) continue;
            var work = new List<(Block B, List<Block> Ss, int I)> { (root, root.Succs(), 0) };
            index[root.Id] = low[root.Id] = counter++;
            st.Push(root);
            on.Add(root.Id);
            while (work.Count > 0)
            {
                var fr = work[^1];
                bool adv = false;
                while (fr.I < fr.Ss.Count)
                {
                    var s = fr.Ss[fr.I++];
                    if (!index.ContainsKey(s.Id))
                    {
                        index[s.Id] = low[s.Id] = counter++;
                        st.Push(s);
                        on.Add(s.Id);
                        work.Add((s, s.Succs(), 0));
                        adv = true;
                        break;
                    }
                    if (on.Contains(s.Id)) low[fr.B.Id] = Math.Min(low[fr.B.Id], index[s.Id]);
                }
                work[^1] = fr;
                if (adv) continue;
                work.RemoveAt(work.Count - 1);
                if (work.Count > 0)
                {
                    var p = work[^1].B;
                    low[p.Id] = Math.Min(low[p.Id], low[fr.B.Id]);
                }
                if (low[fr.B.Id] == index[fr.B.Id])
                {
                    var comp = new List<Block>();
                    while (true)
                    {
                        var x = st.Pop();
                        on.Remove(x.Id);
                        comp.Add(x);
                        if (ReferenceEquals(x, fr.B)) break;
                    }
                    outp.Add(comp);
                }
            }
        }
        return outp;
    }

    private static int RegionSize(Block v, HashSet<int> members, HashSet<int> entries)
    {
        var seen = new HashSet<int> { v.Id };
        var stk = new Stack<Block>();
        stk.Push(v);
        int n = 0;
        while (stk.Count > 0)
        {
            var x = stk.Pop();
            n += 1 + x.Stats.Count;
            foreach (var s in x.Succs())
                if (members.Contains(s.Id) && !seen.Contains(s.Id) && !entries.Contains(s.Id))
                {
                    seen.Add(s.Id);
                    stk.Push(s);
                }
        }
        return n;
    }

    public static Block MakeReducible(Block entry, int budget = 300)
    {
        int n = 0;
        while (n < budget)
        {
            var edges = IrreducibleEdges(entry);
            if (edges.Count == 0) return entry;
            Cfg.ComputePreds(entry);
            bool changed = false;
            foreach (var comp in Sccs(entry))
            {
                if (comp.Count < 2) continue;
                var members = new HashSet<int>();
                foreach (var x in comp) members.Add(x.Id);
                var entries = new List<Block>();
                foreach (var x in comp)
                    if (ReferenceEquals(x, entry))
                        entries.Add(x);
                    else
                        foreach (var p in x.Preds)
                            if (!members.Contains(p.Id))
                            {
                                entries.Add(x);
                                break;
                            }
                if (entries.Count < 2) continue;
                var eids = new HashSet<int>();
                foreach (var x in entries) eids.Add(x.Id);
                var header = entries[0];
                bool hloop = header.Term is not null && header.Term.K is Tk.ForNum or Tk.ForIn;
                int hsize = RegionSize(header, members, eids);
                for (int i = 1; i < entries.Count; i++)
                {
                    var v = entries[i];
                    bool vloop = v.Term is not null && v.Term.K is Tk.ForNum or Tk.ForIn;
                    int vsize = RegionSize(v, members, eids);
                    if (vloop && !hloop || vloop == hloop && vsize > hsize)
                    {
                        header = v;
                        hloop = vloop;
                        hsize = vsize;
                    }
                }
                foreach (var v in entries)
                {
                    if (ReferenceEquals(v, header)) continue;
                    if (v.Term is not null && v.Term.K is Tk.ForNum or Tk.ForIn)
                        throw new StructError("irreducible for loop");
                    foreach (var p in v.Preds)
                    {
                        if (members.Contains(p.Id)) continue;
                        SplitNode(v, p);
                        n++;
                        changed = true;
                    }
                }
                if (changed) break;
            }
            if (!changed)
            {
                var (_, v) = edges[0];
                if (v.Term is not null && v.Term.K is Tk.ForNum or Tk.ForIn)
                    throw new StructError("irreducible for loop");
                SplitNode(v, edges[0].Item1);
                n++;
            }
            entry = Cfg.Simplify(entry);
        }
        throw new StructError("could not make the flow graph reducible");
    }
}
