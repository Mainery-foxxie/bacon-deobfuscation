using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;

namespace MoonVeil.Core.Flow;

public enum Tk { Go, Pending, Cond, Ret, Exit, ForNum, ForIn }

public sealed class Term
{
    public Tk K;
    public Block? A;
    public Block? B;
    public Expr? E;
    public int Base;
    public int N;
    public object? P;
    public List<Expr>? Xs;

    private Term(Tk k, Block? a = null, Block? b = null, Expr? e = null, List<Expr>? xs = null)
    {
        K = k;
        A = a;
        B = b;
        E = e;
        Xs = xs;
    }

    public static Term Go(Block b) => new(Tk.Go, a: b);
    public static Term Pend(object? v) => new(Tk.Pending) { P = v };
    public static Term Br(Expr c, Block t, Block f) => new(Tk.Cond, t, f, c);
    public static Term Ret(List<Expr> xs) => new(Tk.Ret, xs: xs);
    public static Term End() => new(Tk.Exit);
    public static Term ForNum(int b, Block lv, Block ex) => new(Tk.ForNum, lv, ex) { Base = b };
    public static Term ForIn(int b, int n, Block lv, Block ex) => new(Tk.ForIn, lv, ex) { Base = b, N = n };
}

public sealed class Block
{
    private static int _seq;

    public int Id { get; }
    public List<Stat> Stats { get; set; }
    public Term? Term { get; set; }
    public List<Block> Preds { get; set; } = new();
    public string? Tag { get; set; }
    public object? Info { get; set; }

    public Block(List<Stat>? stats = null, Term? term = null, string? tag = null)
    {
        Id = ++_seq;
        Stats = stats ?? new List<Stat>();
        Term = term;
        Tag = tag;
    }

    public List<Block> Succs()
    {
        var t = Term;
        if (t is null) return new List<Block>();
        switch (t.K)
        {
            case Tk.Go:
                return new List<Block> { t.A! };
            case Tk.Cond:
                return ReferenceEquals(t.A, t.B) ? new List<Block> { t.A! } : new List<Block> { t.A!, t.B! };
            case Tk.ForNum:
            case Tk.ForIn:
                return new List<Block> { t.A!, t.B! };
            default:
                return new List<Block>();
        }
    }

    public override string ToString() => "B" + Id;
}

public sealed class CfgEntry
{
    public Block Entry { get; }
    public Block After { get; }

    public CfgEntry(Block entry, Block after)
    {
        Entry = entry;
        After = after;
    }

    public CfgEntry(Block entry) : this(entry, entry) { }
}

public readonly struct LoopInfo
{
    public readonly List<Block> Latches;
    public readonly Dictionary<int, Block> Body;

    public LoopInfo(List<Block> latches, Dictionary<int, Block> body)
    {
        Latches = latches;
        Body = body;
    }
}

public sealed class Analysis
{
    public Block Entry { get; }
    public List<Block> Blocks { get; }
    public List<Block> Rpo { get; }
    public Dictionary<int, int> Order { get; }
    public Dictionary<int, Block> Idom { get; } = new();
    public Dictionary<int, List<Block>> DomKids { get; } = new();
    public Dictionary<int, int> Pre { get; } = new();
    public Dictionary<int, int> Post { get; } = new();
    public Dictionary<int, LoopInfo> Loops { get; } = new();

    public Analysis(Block entry)
    {
        Entry = entry;
        Blocks = Cfg.ComputePreds(entry);
        Rpo = new List<Block>();
        var seen = new HashSet<int> { entry.Id };
        var post = new List<Block>();
        var stack = new List<(Block B, List<Block> Ss, int I)> { (entry, entry.Succs(), 0) };
        while (stack.Count > 0)
        {
            var fr = stack[^1];
            Block? nxt = null;
            while (fr.I < fr.Ss.Count)
            {
                var s = fr.Ss[fr.I++];
                if (seen.Add(s.Id))
                {
                    nxt = s;
                    break;
                }
            }
            stack[^1] = fr;
            if (nxt is null)
            {
                post.Add(fr.B);
                stack.RemoveAt(stack.Count - 1);
            }
            else stack.Add((nxt, nxt.Succs(), 0));
        }
        for (int i = post.Count - 1; i >= 0; i--) Rpo.Add(post[i]);
        Order = new Dictionary<int, int>();
        for (int i = 0; i < Rpo.Count; i++) Order[Rpo[i].Id] = i;
        Dominators();
        ComputeLoops();
    }

    private Block Intersect(Block a, Block b)
    {
        while (!ReferenceEquals(a, b))
        {
            while (Order[a.Id] > Order[b.Id]) a = Idom[a.Id];
            while (Order[b.Id] > Order[a.Id]) b = Idom[b.Id];
        }
        return a;
    }

    private void Dominators()
    {
        Idom[Entry.Id] = Entry;
        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 1; i < Rpo.Count; i++)
            {
                var b = Rpo[i];
                Block? nv = null;
                foreach (var p in b.Preds)
                {
                    if (!Idom.ContainsKey(p.Id) || !Order.ContainsKey(p.Id)) continue;
                    nv = nv is null ? p : Intersect(p, nv);
                }
                if (nv is null) continue;
                if (!Idom.TryGetValue(b.Id, out var cur) || !ReferenceEquals(cur, nv))
                {
                    Idom[b.Id] = nv;
                    changed = true;
                }
            }
        }
        foreach (var b in Rpo) DomKids[b.Id] = new List<Block>();
        for (int i = 1; i < Rpo.Count; i++)
        {
            var b = Rpo[i];
            if (Idom.TryGetValue(b.Id, out var d)) DomKids[d.Id].Add(b);
        }
        int n = 0;
        var stk = new Stack<(Block B, bool Done)>();
        stk.Push((Entry, false));
        while (stk.Count > 0)
        {
            var (b, done) = stk.Pop();
            if (done)
            {
                Post[b.Id] = n++;
                continue;
            }
            Pre[b.Id] = n++;
            stk.Push((b, true));
            var kids = DomKids[b.Id];
            for (int i = kids.Count - 1; i >= 0; i--) stk.Push((kids[i], false));
        }
    }

    public bool Dominates(Block a, Block b) =>
        Pre.TryGetValue(a.Id, out var pa) && Pre.TryGetValue(b.Id, out var pb) &&
        Post.TryGetValue(b.Id, out var qb) && Post.TryGetValue(a.Id, out var qa) &&
        pa <= pb && qb <= qa;

    public List<Block> DomSubtree(Block a)
    {
        var result = new List<Block>();
        var stk = new Stack<Block>();
        stk.Push(a);
        while (stk.Count > 0)
        {
            var x = stk.Pop();
            result.Add(x);
            if (!DomKids.TryGetValue(x.Id, out var kids)) continue;
            for (int i = kids.Count - 1; i >= 0; i--) stk.Push(kids[i]);
        }
        return result;
    }

    private void ComputeLoops()
    {
        foreach (var h in Rpo)
        {
            var latches = new List<Block>();
            foreach (var p in h.Preds)
                if (Pre.ContainsKey(p.Id) && Dominates(h, p)) latches.Add(p);
            if (latches.Count == 0) continue;
            var body = new Dictionary<int, Block> { [h.Id] = h };
            var stk = new Stack<Block>();
            foreach (var p in latches)
            {
                if (ReferenceEquals(p, h)) continue;
                body[p.Id] = p;
                stk.Push(p);
            }
            while (stk.Count > 0)
            {
                var x = stk.Pop();
                foreach (var p in x.Preds)
                {
                    if (!body.ContainsKey(p.Id) && Pre.ContainsKey(p.Id))
                    {
                        body[p.Id] = p;
                        stk.Push(p);
                    }
                }
            }
            Loops[h.Id] = new LoopInfo(latches, body);
        }
    }

    public bool IsHeader(Block b) => Loops.ContainsKey(b.Id);
}

public static class Cfg
{
    public static string Src(Expr e) => Printer.ExprToSource(e);

    public static string Source(List<Stat> stats) => Printer.ToSource(stats);

    public static List<Stat> CloneStats(List<Stat> xs)
    {
        var result = new List<Stat>(xs.Count);
        for (int i = 0; i < xs.Count; i++) result.Add((Stat)AstOps.Clone(xs[i]));
        return result;
    }

    public static List<Expr> CloneExprs(List<Expr> xs)
    {
        var result = new List<Expr>(xs.Count);
        for (int i = 0; i < xs.Count; i++) result.Add((Expr)AstOps.Clone(xs[i]));
        return result;
    }

    public static List<Block> Reachable(Block entry)
    {
        var seen = new HashSet<int>();
        var order = new List<Block>();
        var stk = new Stack<Block>();
        stk.Push(entry);
        while (stk.Count > 0)
        {
            var b = stk.Pop();
            if (!seen.Add(b.Id)) continue;
            order.Add(b);
            var ss = b.Succs();
            for (int i = ss.Count - 1; i >= 0; i--)
                if (!seen.Contains(ss[i].Id)) stk.Push(ss[i]);
        }
        return order;
    }

    public static List<Block> ComputePreds(Block entry)
    {
        var bl = Reachable(entry);
        foreach (var b in bl) b.Preds.Clear();
        foreach (var b in bl)
            foreach (var s in b.Succs()) s.Preds.Add(b);
        return bl;
    }

    public static Term Retarget(Term t, Block old, Block neu)
    {
        switch (t.K)
        {
            case Tk.Go:
                return ReferenceEquals(t.A, old) ? Term.Go(neu) : t;
            case Tk.Cond:
                return Term.Br(t.E!, ReferenceEquals(t.A, old) ? neu : t.A!, ReferenceEquals(t.B, old) ? neu : t.B!);
            case Tk.ForNum:
                return Term.ForNum(t.Base, ReferenceEquals(t.A, old) ? neu : t.A!, ReferenceEquals(t.B, old) ? neu : t.B!);
            case Tk.ForIn:
                return Term.ForIn(t.Base, t.N, ReferenceEquals(t.A, old) ? neu : t.A!, ReferenceEquals(t.B, old) ? neu : t.B!);
            default:
                return t;
        }
    }

    public static Block Simplify(Block entry)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            var bl = ComputePreds(entry);
            foreach (var b in bl)
            {
                foreach (var s in b.Succs())
                {
                    var t = s;
                    var seen = new HashSet<int>();
                    while (t.Stats.Count == 0 && t.Term is not null && t.Term.K == Tk.Go &&
                           !ReferenceEquals(t.Term.A, t) && seen.Add(t.Id) && t.Term.A!.Term is not null)
                        t = t.Term.A!;
                    if (!ReferenceEquals(t, s))
                    {
                        b.Term = Retarget(b.Term!, s, t);
                        changed = true;
                    }
                }
                var bt = b.Term;
                if (bt is not null && bt.K == Tk.Cond && ReferenceEquals(bt.A, bt.B))
                {
                    b.Stats.AddRange(EffectStmts(bt.E!));
                    b.Term = Term.Go(bt.A!);
                    changed = true;
                }
            }
            while (entry.Stats.Count == 0 && entry.Term is not null && entry.Term.K == Tk.Go &&
                   !ReferenceEquals(entry.Term.A, entry))
            {
                entry = entry.Term.A!;
                changed = true;
            }
            bl = ComputePreds(entry);
            foreach (var b in bl)
            {
                while (b.Term is not null && b.Term.K == Tk.Go)
                {
                    var s = b.Term.A!;
                    if (ReferenceEquals(s, b) || ReferenceEquals(s, entry) || s.Preds.Count != 1) break;
                    b.Stats.AddRange(s.Stats);
                    b.Term = s.Term;
                    foreach (var x in s.Succs())
                        for (int i = 0; i < x.Preds.Count; i++)
                            if (ReferenceEquals(x.Preds[i], s)) x.Preds[i] = b;
                    s.Term = Term.End();
                    s.Stats.Clear();
                    changed = true;
                }
            }
        }
        ComputePreds(entry);
        return entry;
    }

    public static string Dump(Block entry)
    {
        var outp = new List<string>();
        foreach (var b in Reachable(entry))
        {
            outp.Add("B" + b.Id + ": preds=" + string.Join(",", b.Preds.ConvertAll(p => "B" + p.Id)));
            string text = Source(b.Stats);
            if (text.EndsWith("\n")) text = text.Substring(0, text.Length - 1);
            if (text.Length > 0)
                foreach (var line in text.Split('\n')) outp.Add("    " + line);
            var t = b.Term;
            if (t is null) continue;
            switch (t.K)
            {
                case Tk.Go:
                    outp.Add("    -> B" + t.A!.Id);
                    break;
                case Tk.Cond:
                    outp.Add("    if " + Src(t.E!) + " -> B" + t.A!.Id + " else B" + t.B!.Id);
                    break;
                case Tk.Ret:
                    outp.Add("    return " + string.Join(", ", t.Xs!.ConvertAll(Src)));
                    break;
                default:
                    outp.Add("    " + t.K);
                    break;
            }
        }
        return string.Join("\n", outp);
    }

    public static bool Pure(Expr e)
    {
        switch (e)
        {
            case Number:
            case Ast.String:
            case Nil:
            case TrueE:
            case FalseE:
            case Vararg:
            case Function:
                return true;
            case Name n:
                return n.Var is not null;
            case Paren p:
                return Pure(p.Expr);
            case UnOp u:
                return Pure(u.Operand);
            case BinOp b:
                return Pure(b.Left) && Pure(b.Right);
            default:
                return false;
        }
    }

    public static List<Stat> EffectStmts(Expr e)
    {
        while (true)
        {
            if (e is Paren p)
            {
                e = p.Expr;
                continue;
            }
            if (e is UnOp u && u.Op == "not")
            {
                e = u.Operand;
                continue;
            }
            break;
        }
        if (Pure(e)) return new List<Stat>();
        if (e is Call c) return new List<Stat> { new CallStat(c) };
        return new List<Stat> { new Local(new List<string> { "_" }, new List<Expr> { e },
            new List<string?> { null }, new List<Var> { new Var("_") }) };
    }
}
