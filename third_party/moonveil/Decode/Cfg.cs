#nullable enable
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Decode;

public sealed class Term
{
    public string Kind;
    public Expr? Cond;
    public Block? B;
    public Block? T;
    public Block? F;
    public List<Expr> Vals = new();
    public int Base;
    public int N;
    public static Term Goto(Block b) => new() { Kind = "goto", B = b };
    public static Term Branch(Expr c, Block t, Block f) => new() { Kind = "cond", Cond = c, T = t, F = f };
    public static Term Ret(List<Expr> vals) => new() { Kind = "ret", Vals = vals };
    public static Term Exit() => new() { Kind = "exit" };
    public static Term ForNum(int b, Block body, Block exit) => new() { Kind = "fornum", Base = b, T = body, F = exit };
    public static Term ForIn(int b, int n, Block body, Block exit) => new() { Kind = "forin", Base = b, N = n, T = body, F = exit };
    public Term Copy() => new() { Kind = Kind, Cond = Cond, B = B, T = T, F = F, Vals = new List<Expr>(Vals), Base = Base, N = N };
}

public sealed class Block
{
    private static int _next;
    public int Id;
    public List<Stat> Stats = new();
    public Term? Term;
    public List<Block> Preds = new();
    public object? Tag;
    public object? Info;
    public Block(List<Stat>? stats = null, Term? term = null, object? tag = null)
    {
        Id = ++_next;
        Stats = stats ?? new List<Stat>();
        Term = term;
        Tag = tag;
    }
    public List<Block> Succs()
    {
        Term? t = Term;
        if (t is null) return new List<Block>();
        switch (t.Kind)
        {
            case "goto": return new List<Block> { t.B! };
            case "cond": return ReferenceEquals(t.T, t.F) ? new List<Block> { t.T! } : new List<Block> { t.T!, t.F! };
            case "fornum":
            case "forin": return new List<Block> { t.T!, t.F! };
            default: return new List<Block>();
        }
    }
    public override string ToString() => "B" + Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class LoopInfo
{
    public List<Block> Latches = new();
    public Dictionary<int, Block> Body = new();
}

public static class Cfg
{
    public static List<Block> Reachable(Block entry)
    {
        HashSet<int> seen = new();
        List<Block> order = new();
        Stack<Block> stack = new();
        stack.Push(entry);
        while (stack.Count > 0)
        {
            Block b = stack.Pop();
            if (!seen.Add(b.Id)) continue;
            order.Add(b);
            List<Block> s = b.Succs();
            for (int i = s.Count - 1; i >= 0; i--)
                if (!seen.Contains(s[i].Id)) stack.Push(s[i]);
        }
        return order;
    }

    public static List<Block> ComputePreds(Block entry)
    {
        List<Block> bl = Reachable(entry);
        foreach (Block b in bl) b.Preds.Clear();
        foreach (Block b in bl)
            foreach (Block s in b.Succs()) s.Preds.Add(b);
        return bl;
    }

    public static Term Retarget(Term t, Block old, Block newer)
    {
        switch (t.Kind)
        {
            case "goto": return ReferenceEquals(t.B, old) ? Term.Goto(newer) : t;
            case "cond": return Term.Branch(t.Cond!, ReferenceEquals(t.T, old) ? newer : t.T!, ReferenceEquals(t.F, old) ? newer : t.F!);
            case "fornum": return Term.ForNum(t.Base, ReferenceEquals(t.T, old) ? newer : t.T!, ReferenceEquals(t.F, old) ? newer : t.F!);
            case "forin": return Term.ForIn(t.Base, t.N, ReferenceEquals(t.T, old) ? newer : t.T!, ReferenceEquals(t.F, old) ? newer : t.F!);
            default: return t;
        }
    }

    public static Block Simplify(Block entry)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            List<Block> bl = ComputePreds(entry);
            foreach (Block b in bl)
            {
                foreach (Block s in b.Succs().ToList())
                {
                    Block t = s;
                    HashSet<int> seen = new();
                    while (t.Stats.Count == 0 && t.Term is Term tt && tt.Kind == "goto" && !ReferenceEquals(tt.B, t)
                           && seen.Add(t.Id) && tt.B!.Term is not null)
                        t = tt.B;
                    if (!ReferenceEquals(t, s))
                    {
                        b.Term = Retarget(b.Term!, s, t);
                        changed = true;
                    }
                }
                if (b.Term is Term ct && ct.Kind == "cond" && ReferenceEquals(ct.T, ct.F))
                {
                    b.Stats.AddRange(EffectStmts(ct.Cond!));
                    b.Term = Term.Goto(ct.T!);
                    changed = true;
                }
            }
            while (entry.Stats.Count == 0 && entry.Term is Term et && et.Kind == "goto" && !ReferenceEquals(et.B, entry))
            {
                entry = et.B!;
                changed = true;
            }
            bl = ComputePreds(entry);
            foreach (Block b in bl)
            {
                while (b.Term is Term bt && bt.Kind == "goto")
                {
                    Block s = bt.B!;
                    if (ReferenceEquals(s, b) || ReferenceEquals(s, entry) || s.Preds.Count != 1) break;
                    b.Stats.AddRange(s.Stats);
                    b.Term = s.Term;
                    foreach (Block x in s.Succs())
                        for (int i = 0; i < x.Preds.Count; i++)
                            if (ReferenceEquals(x.Preds[i], s)) x.Preds[i] = b;
                    s.Term = Term.Exit();
                    s.Stats.Clear();
                    changed = true;
                }
            }
        }
        ComputePreds(entry);
        return entry;
    }

    private static bool Pure(Expr e)
    {
        switch (e)
        {
            case Number:
            case String:
            case Nil:
            case TrueE:
            case FalseE:
            case Vararg:
            case Function:
                return true;
            case Name n: return n.Var is not null;
            case Paren p: return Pure(p.Expr);
            case UnOp u: return Pure(u.Operand);
            case BinOp b: return Pure(b.Left) && Pure(b.Right);
            default: return false;
        }
    }

    public static List<Stat> EffectStmts(Expr e)
    {
        while (true)
        {
            if (e is Paren p) e = p.Expr;
            else if (e is UnOp u && u.Op == "not") e = u.Operand;
            else break;
        }
        if (Pure(e)) return new List<Stat>();
        if (e is Call or Method) return new List<Stat> { new CallStat((Call)e) };
        return new List<Stat> { new Local(new List<string> { "_" }, new List<Expr> { e }, new List<string?>(), new List<Var>()) };
    }
}

public sealed class Analysis
{
    public Block Entry;
    public List<Block> Blocks;
    public List<Block> Rpo = new();
    public Dictionary<int, int> Order = new();
    public Dictionary<int, Block> Idom = new();
    public Dictionary<int, List<Block>> DomKids = new();
    public Dictionary<int, int> Pre = new();
    public Dictionary<int, int> Post = new();
    public Dictionary<int, LoopInfo> Loops = new();

    public Analysis(Block entry)
    {
        Entry = entry;
        Blocks = Cfg.ComputePreds(entry);
        List<Block> post = new();
        HashSet<int> seen = new() { entry.Id };
        List<(Block, int)> stack = new() { (entry, 0) };
        while (stack.Count > 0)
        {
            (Block b, int idx) = stack[^1];
            List<Block> succs = b.Succs();
            Block? nxt = null;
            for (int i = idx; i < succs.Count; i++)
            {
                if (seen.Add(succs[i].Id))
                {
                    nxt = succs[i];
                    stack[^1] = (b, i + 1);
                    break;
                }
            }
            if (nxt is null)
            {
                post.Add(b);
                stack.RemoveAt(stack.Count - 1);
            }
            else stack.Add((nxt, 0));
        }
        for (int i = post.Count - 1; i >= 0; i--) Rpo.Add(post[i]);
        for (int i = 0; i < Rpo.Count; i++) Order[Rpo[i].Id] = i;
        Dominators();
        FindLoops();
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
                Block b = Rpo[i];
                Block? nw = null;
                foreach (Block p in b.Preds)
                    if (Idom.ContainsKey(p.Id) && Order.ContainsKey(p.Id))
                        nw = nw is null ? p : Intersect(p, nw);
                if (nw is not null && (!Idom.TryGetValue(b.Id, out Block? old) || !ReferenceEquals(old, nw)))
                {
                    Idom[b.Id] = nw;
                    changed = true;
                }
            }
        }
        foreach (Block b in Rpo) DomKids[b.Id] = new List<Block>();
        for (int i = 1; i < Rpo.Count; i++)
        {
            Block b = Rpo[i];
            if (Idom.TryGetValue(b.Id, out Block? d)) DomKids[d.Id].Add(b);
        }
        int n = 0;
        Stack<(Block, bool)> st = new();
        st.Push((Entry, false));
        while (st.Count > 0)
        {
            (Block b, bool done) = st.Pop();
            if (done) { Post[b.Id] = n++; continue; }
            Pre[b.Id] = n++;
            st.Push((b, true));
            List<Block> kids = DomKids[b.Id];
            for (int i = kids.Count - 1; i >= 0; i--) st.Push((kids[i], false));
        }
    }

    public bool Dominates(Block a, Block b) => Pre[a.Id] <= Pre[b.Id] && Post[b.Id] <= Post[a.Id];

    public List<Block> DomSubtree(Block a)
    {
        List<Block> outp = new();
        Stack<Block> st = new();
        st.Push(a);
        while (st.Count > 0)
        {
            Block x = st.Pop();
            outp.Add(x);
            List<Block> kids = DomKids[x.Id];
            for (int i = kids.Count - 1; i >= 0; i--) st.Push(kids[i]);
        }
        return outp;
    }

    private void FindLoops()
    {
        foreach (Block h in Rpo)
        {
            List<Block> latches = new();
            foreach (Block p in h.Preds)
                if (Pre.ContainsKey(p.Id) && Dominates(h, p)) latches.Add(p);
            if (latches.Count == 0) continue;
            LoopInfo info = new();
            info.Body[h.Id] = h;
            foreach (Block p in latches)
                if (!ReferenceEquals(p, h)) { info.Body[p.Id] = p; info.Latches.Add(p); }
            Stack<Block> work = new(info.Latches);
            while (work.Count > 0)
            {
                Block x = work.Pop();
                foreach (Block p in x.Preds)
                    if (!info.Body.ContainsKey(p.Id) && Pre.ContainsKey(p.Id))
                    {
                        info.Body[p.Id] = p;
                        work.Push(p);
                    }
            }
            Loops[h.Id] = info;
        }
    }

    public bool IsHeader(Block b) => Loops.ContainsKey(b.Id);
}
