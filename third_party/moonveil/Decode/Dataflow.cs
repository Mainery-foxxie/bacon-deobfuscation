#nullable enable
using System.Numerics;
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Decode;

public sealed class Def
{
    public Block? B;
    public int Idx;
    public Var Var;
    public Expr? Node;
}

public readonly record struct Site(int Bid, int Idx);

public sealed class DU
{
    public List<Expr> Defs = new();
    public List<Expr> Uses = new();
}

public static class FlowOps
{
    public static object? CurrentOwner;

    public static bool Tracked(Var? v) => VarMeta.Tracked(v, CurrentOwner);

    public static void Reads(Expr? e, List<Expr> outp)
    {
        if (e is null) return;
        switch (e)
        {
            case Name n:
                if (Tracked(n.Var)) outp.Add(n);
                return;
            case Index ix:
                Reads(ix.Obj, outp);
                Reads(ix.Key, outp);
                break;
            case Call c:
                Reads(c.Func, outp);
                foreach (Expr a in c.Args) Reads(a, outp);
                break;
            case Method m:
                Reads(m.Obj, outp);
                foreach (Expr a in m.Args) Reads(a, outp);
                break;
            case BinOp b:
                Reads(b.Left, outp);
                Reads(b.Right, outp);
                break;
            case UnOp u:
                Reads(u.Operand, outp);
                break;
            case Paren p:
                Reads(p.Expr, outp);
                break;
            case IfExpr ie:
                foreach (Expr c in ie.Conds) Reads(c, outp);
                foreach (Expr v in ie.Values) Reads(v, outp);
                if (ie.Orelse is not null) Reads(ie.Orelse, outp);
                break;
            case Table t:
                foreach (TableField f in t.Fields)
                {
                    if (f.Kind == "expr" && f.Key is Expr k) Reads(k, outp);
                    Reads((Expr)f.Value, outp);
                }
                break;
            case Closure cl:
                foreach (Cap cap in cl.Captures)
                    if ((cap.Kind == "val" || cap.Kind == "ref") && cap.Node is Name nm && Tracked(nm.Var)) outp.Add(nm);
                break;
            case MoonVeil.Core.Ast.String:
            case Number:
            case Nil:
            case TrueE:
            case FalseE:
            case Vararg:
            case Function:
            case MultiRef:
            case SelectN:
                break;
        }
    }

    public static List<Expr> FunctionFreeReads(Function f)
    {
        List<Expr> outp = new();
        foreach (Node x in AstOps.IterNodes(f.Body))
            if (x is Name n && Tracked(n.Var)) outp.Add(n);
        return outp;
    }

    public static DU StmtDu(Stat st)
    {
        DU r = new();
        switch (st)
        {
            case Assign a:
                foreach (Expr tg in a.Targets)
                    if (tg is Index tgix)
                    {
                        Reads(tgix.Obj, r.Uses);
                        Reads(tgix.Key, r.Uses);
                    }
                foreach (Expr e in a.Exprs) Reads(e, r.Uses);
                foreach (Expr tg in a.Targets)
                    if (tg is Name n && Tracked(n.Var)) r.Defs.Add(n);
                break;
            case MultiAssign ma:
                Reads(ma.Expr, r.Uses);
                foreach (Expr x in ma.Targets)
                    if (x is Name n && Tracked(n.Var)) r.Defs.Add(n);
                break;
            case CallStat cs:
                Reads(cs.Call, r.Uses);
                break;
            case SetList sl:
                Reads(sl.Table, r.Uses);
                foreach (Expr e in sl.Values) Reads(e, r.Uses);
                break;
            case ForNumPrep fp:
                Reads(fp.Start, r.Uses);
                Reads(fp.Stop, r.Uses);
                Reads(fp.Step, r.Uses);
                break;
            case ForInPrep fp:
                foreach (Expr e in fp.Exprs) Reads(e, r.Uses);
                break;
            case LoopVars lv:
                foreach (Name nm in lv.Names)
                    if (Tracked(nm.Var)) r.Defs.Add(nm);
                break;
            case Close:
                break;
            case Local l:
                foreach (Expr e in l.Exprs) Reads(e, r.Uses);
                foreach (Var v in l.Vars)
                    if (Tracked(v)) r.Defs.Add(new Name(v.Name, v));
                break;
            case CompoundAssign ca:
                if (ca.Target is Index ix)
                {
                    Reads(ix.Obj, r.Uses);
                    Reads(ix.Key, r.Uses);
                }
                else Reads(ca.Target, r.Uses);
                Reads(ca.Expr, r.Uses);
                if (ca.Target is Name n2 && Tracked(n2.Var)) r.Defs.Add(n2);
                break;
            default: throw new InvalidOperationException("stmt_du: " + st.GetType().Name);
        }
        return r;
    }

    public static List<Expr> TermUses(Term? t)
    {
        List<Expr> outp = new();
        if (t is null) return outp;
        if (t.Kind == "cond") Reads(t.Cond, outp);
        else if (t.Kind == "ret") foreach (Expr e in t.Vals) Reads(e, outp);
        return outp;
    }

    public static List<int> PyOrder(IEnumerable<int> ids)
    {
        List<int> vals = ids.Distinct().OrderBy(x => x).ToList();
        int size = 8;
        int[] table = new int[size];
        bool[] used = new bool[size];
        int fill = 0;
        void Insert(int v, int[] tab, bool[] u)
        {
            int mask = tab.Length - 1;
            int i = v & mask;
            int perturb = v;
            int probes = 0;
            while (u[i])
            {
                if (tab[i] == v) return;
                if (probes < 9) { i = (i + 1) & mask; probes++; }
                else { perturb >>= 5; i = (i * 5 + 1 + perturb) & mask; }
            }
            tab[i] = v;
            u[i] = true;
        }
        foreach (int v in vals)
        {
            if (fill * 5 >= (size - 1) * 3)
            {
                List<int> old = new();
                for (int i = 0; i < size; i++) if (used[i]) old.Add(table[i]);
                int minsize = Math.Max(1, fill) * 4;
                int ns = 8;
                while (ns <= minsize) ns <<= 1;
                size = ns;
                table = new int[size];
                used = new bool[size];
                fill = 0;
                foreach (int x in old) Insert(x, table, used);
                fill = old.Count;
            }
            Insert(v, table, used);
            fill++;
        }
        List<int> outp = new();
        for (int i = 0; i < size; i++) if (used[i]) outp.Add(table[i]);
        return outp;
    }

    public static int PyFirst(IEnumerable<int> ids)
    {
        List<int> order = PyOrder(ids);
        return order.Count > 0 ? order[0] : -1;
    }
}

public sealed class DF
{
    public Block Entry;
    public List<Block> Blocks;
    public List<Def> Defs = new();
    public Dictionary<Var, List<int>> VarDefs = new();
    public Dictionary<Site, List<int>> SiteDefs = new();
    public Dictionary<Stat, List<int>> StmtDefs = new(RefComparer<Stat>.Instance);
    public Dictionary<Expr, HashSet<int>> UseReach = new(RefComparer<Expr>.Instance);
    public Dictionary<Expr, (Block, int)> UseSite = new(RefComparer<Expr>.Instance);
    public Dictionary<Expr, Expr> UseNodes = new(RefComparer<Expr>.Instance);
    public List<List<Expr>> DefUses = new();
    public Dictionary<Var, BigInteger> VarMask = new();
    public Dictionary<int, BigInteger> IN = new();
    public Dictionary<int, BigInteger> OUT = new();

    public DF(Block entry, IEnumerable<Var>? entryVars = null)
    {
        Entry = entry;
        Blocks = Cfg.ComputePreds(entry);
        if (entryVars is not null)
            foreach (Var v in entryVars) AddDef(null, -1, v, null);
        foreach (Block b in Blocks)
            for (int i = 0; i < b.Stats.Count; i++)
            {
                DU du = FlowOps.StmtDu(b.Stats[i]);
                foreach (Expr n in du.Defs)
                {
                    int did = AddDef(b, i, ((Name)n).Var!, n);
                    if (!StmtDefs.TryGetValue(b.Stats[i], out List<int>? dl))
                    {
                        dl = new List<int>();
                        StmtDefs[b.Stats[i]] = dl;
                    }
                    dl.Add(did);
                }
            }
        Solve();
    }

    private int AddDef(Block? b, int i, Var v, Expr? node)
    {
        int did = Defs.Count;
        Defs.Add(new Def { B = b, Idx = i, Var = v, Node = node });
        if (!VarDefs.TryGetValue(v, out List<int>? ids))
        {
            ids = new List<int>();
            VarDefs[v] = ids;
        }
        ids.Add(did);
        if (b is not null)
        {
            Site s = new(b.Id, i);
            if (!SiteDefs.TryGetValue(s, out List<int>? sl))
            {
                sl = new List<int>();
                SiteDefs[s] = sl;
            }
            sl.Add(did);
        }
        DefUses.Add(new List<Expr>());
        return did;
    }

    private void Solve()
    {
        foreach ((Var v, List<int> ids) in VarDefs)
        {
            BigInteger m = BigInteger.Zero;
            foreach (int d in ids) m |= BigInteger.One << d;
            VarMask[v] = m;
        }
        Dictionary<int, BigInteger> gen = new();
        Dictionary<int, BigInteger> kill = new();
        foreach (Block b in Blocks)
        {
            BigInteger g = BigInteger.Zero;
            BigInteger k = BigInteger.Zero;
            for (int i = 0; i < b.Stats.Count; i++)
            {
                if (!SiteDefs.TryGetValue(new Site(b.Id, i), out List<int>? ds)) continue;
                foreach (int d in ds)
                {
                    Var v = Defs[d].Var;
                    BigInteger vm = VarMask[v];
                    g = (g & ~vm) | (BigInteger.One << d);
                    k |= vm;
                }
            }
            gen[b.Id] = g;
            kill[b.Id] = k;
        }
        BigInteger entryMask = BigInteger.Zero;
        for (int d = 0; d < Defs.Count; d++)
            if (Defs[d].B is null) entryMask |= BigInteger.One << d;
        foreach (Block b in Blocks)
        {
            IN[b.Id] = BigInteger.Zero;
            OUT[b.Id] = gen[b.Id];
        }
        IN[Entry.Id] = entryMask;
        OUT[Entry.Id] = gen[Entry.Id] | (entryMask & ~kill[Entry.Id]);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (Block b in Blocks)
            {
                BigInteger x = BigInteger.Zero;
                if (ReferenceEquals(b, Entry)) x = entryMask;
                foreach (Block p in b.Preds) x |= OUT[p.Id];
                if (x != IN[b.Id]) IN[b.Id] = x;
                BigInteger o = gen[b.Id] | (x & ~kill[b.Id]);
                if (o != OUT[b.Id]) { OUT[b.Id] = o; changed = true; }
            }
        }
        foreach (Block b in Blocks)
        {
            BigInteger cur = IN[b.Id];
            for (int i = 0; i < b.Stats.Count; i++)
            {
                DU du = FlowOps.StmtDu(b.Stats[i]);
                foreach (Expr n in du.Uses) RecordUse(n, cur, b, i);
                if (SiteDefs.TryGetValue(new Site(b.Id, i), out List<int>? ds))
                    foreach (int d in ds)
                    {
                        Var v = Defs[d].Var;
                        cur = (cur & ~VarMask[v]) | (BigInteger.One << d);
                    }
            }
            foreach (Expr n in FlowOps.TermUses(b.Term)) RecordUse(n, cur, b, b.Stats.Count);
        }
    }

    private void RecordUse(Expr n, BigInteger cur, Block b, int i)
    {
        BigInteger m = BigInteger.Zero;
        if (n is Name nm && nm.Var is not null && VarMask.TryGetValue(nm.Var, out BigInteger vm)) m = cur & vm;
        HashSet<int> ids = new();
        while (!m.IsZero)
        {
            BigInteger low = m & -m;
            ids.Add((int)low.GetBitLength() - 1);
            m ^= low;
        }
        UseReach[n] = ids;
        UseSite[n] = (b, i);
        UseNodes[n] = n;
        foreach (int d in ids) DefUses[d].Add(n);
    }
}
