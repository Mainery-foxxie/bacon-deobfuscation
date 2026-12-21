#nullable enable
using System.Globalization;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Eval;

namespace MoonVeil.Core.Decode;

public sealed class LiftError : Exception
{
    public LiftError(string msg) : base(msg) { }
}

public sealed class Multi
{
    public int Base;
    public Expr Expr;
    public Multi(int b, Expr e) { Base = b; Expr = e; }
}

public sealed class Lifter
{
    private static readonly HashSet<string> CondJumps = new()
    {
        "JUMPIF", "JUMPIFNOT", "JUMPIFEQ", "JUMPIFNOTEQ", "JUMPIFLT", "JUMPIFNOTLT", "JUMPIFLE",
        "JUMPIFNOTLE", "JUMPXEQK", "JUMPXEQKB", "JUMPXEQKNIL"
    };
    private static readonly Dictionary<string, string> Arith = new()
    {
        ["ADD"] = "+", ["SUB"] = "-", ["MUL"] = "*", ["DIV"] = "/", ["MOD"] = "%", ["POW"] = "^", ["IDIV"] = "//"
    };
    private static readonly Dictionary<string, string> ArithK = new()
    {
        ["ADDK"] = "+", ["SUBK"] = "-", ["MULK"] = "*", ["DIVK"] = "/", ["MODK"] = "%", ["POWK"] = "^", ["IDIVK"] = "//"
    };

    public object? Owner;
    public Proto P;
    public List<Var> Upvars;
    public Dictionary<long, Var> Regs = new();
    public bool Vararg;
    public Dictionary<int, Block> Blocks = new();
    public List<Block> Headers = new();
    public Multi? PendingMulti;
    public Dictionary<int, object?> Namecall = new();

    public Lifter(Proto p, List<Var> upvars, object? owner = null)
    {
        P = p;
        Upvars = upvars;
        Owner = owner;
    }

    public Var Reg(long r)
    {
        if (Regs.TryGetValue(r, out Var? v)) return v;
        v = VarMeta.New("r" + r.ToString(CultureInfo.InvariantCulture), "reg", Owner);
        VarMeta.Info(v).Reg = (int)r;
        Regs[r] = v;
        return v;
    }

    public Name R(long r) => VarMeta.Mk(Reg(r));

    public Name Up(long i)
    {
        if (i >= 0 && i < Upvars.Count && Upvars[(int)i] is not null) return VarMeta.Mk(Upvars[(int)i]);
        return new Name("__upval" + i.ToString(CultureInfo.InvariantCulture), null);
    }

    public static Expr KExpr(object? v)
    {
        if (v is null) return new Nil();
        if (v is bool b) return b ? new TrueE() : new FalseE();
        return Evaluator.ValueToExpr(v);
    }

    private static long Dis(Ins ins, string role) => Obj.Num(ins.V.Get(role));

    public Block Lift()
    {
        List<Ins> code = P.Code;
        if (code.Count == 0) return new Block(new List<Stat>(), Term.Ret(new List<Expr>()));
        Dictionary<long, int> idx = new();
        for (int i = 0; i < code.Count; i++) idx[code[i].Pc] = i;
        int n = code.Count;
        int? Next(int k) => k + 1 < n ? k + 1 : null;
        int Target(Ins ins, long d)
        {
            long t = ins.Pc + 1 + d;
            if (idx.TryGetValue(t, out int k)) return k;
            int best = -1;
            foreach ((long pc, int kk) in idx)
                if (pc >= t && (best < 0 || kk < best)) best = kk;
            if (best < 0) throw new LiftError("jump target " + t.ToString(CultureInfo.InvariantCulture) + " out of range");
            return best;
        }
        HashSet<int> leaders = new() { 0 };
        for (int k = 0; k < n; k++)
        {
            Ins ins = code[k];
            string op = ins.Op;
            long d = ins.V.Has("D") ? Dis(ins, "D") : 0;
            if (op == "JUMP")
            {
                leaders.Add(Target(ins, d));
                if (Next(k) is not null) leaders.Add(k + 1);
            }
            else if (CondJumps.Contains(op) || op is "FORNPREP" or "FORNLOOP" or "FORGLOOP")
            {
                leaders.Add(Target(ins, d));
                if (Next(k) is not null) leaders.Add(k + 1);
            }
            else if (op is "FORGPREP" or "FORGPREP_CHK")
            {
                leaders.Add(Target(ins, d));
                if (Next(k) is not null) leaders.Add(k + 1);
            }
            else if (op == "LOADB" && Obj.Num(ins.V.Get("C")) != 0)
            {
                leaders.Add(Target(ins, Dis(ins, "C")));
                if (Next(k) is not null) leaders.Add(k + 1);
            }
            else if (op == "RETURN_BRK")
            {
                if (Next(k) is not null) leaders.Add(k + 1);
            }
        }
        List<int> order = leaders.ToList();
        order.Sort();
        Blocks.Clear();
        foreach (int k in order) Blocks[k] = new Block(null, null, ("pc", code[k].Pc));
        Dictionary<string, Block> loopHeaders = new();
        for (int bi = 0; bi < order.Count; bi++)
        {
            int k0 = order[bi];
            int k1 = bi + 1 < order.Count ? order[bi + 1] : n;
            Block b = Blocks[k0];
            int k = k0;
            Term? term = null;
            while (k < k1)
            {
                term = LiftIns(code[k], b, k, Target, loopHeaders);
                k++;
                if (term is not null) break;
            }
            if (term is null) term = k1 < n ? Term.Goto(Blocks[k1]) : Term.Ret(new List<Expr>());
            b.Term = term;
        }
        return Blocks[0];
    }

    private Multi TakeMulti(int start)
    {
        Multi pm = PendingMulti ?? throw new LiftError("open multi-value expected");
        PendingMulti = null;
        if (pm.Base < start) throw new LiftError("multret base below argument start");
        return pm;
    }

    private List<Expr> ArgList(int first, long countPlus1)
    {
        if (countPlus1 == 0)
        {
            Multi pm = TakeMulti(first);
            List<Expr> r = new();
            for (int i = first; i < pm.Base; i++) r.Add(R(i));
            r.Add(pm.Expr);
            return r;
        }
        List<Expr> res = new();
        for (long i = first; i < first + countPlus1 - 1; i++) res.Add(R(i));
        return res;
    }

    private Term? LiftIns(Ins ins, Block b, int k, Func<Ins, long, int> target, Dictionary<string, Block> loopHeaders)
    {
        string op = ins.Op;
        ValMap v = ins.V;
        List<Stat> S = b.Stats;
        long A = Obj.Num(v.Get("A"));
        switch (op)
        {
            case "NOP":
            case "SKIP":
            case "CAPTURE": return null;
            case "MOVE": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { R(Dis(ins, "B")) })); break;
            case "LOADNIL": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Nil() })); break;
            case "LOADK": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { KExpr(v.Get("K")) })); break;
            case "LOADN": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { KExpr(v.Get("D")) })); break;
            case "LOADB":
                S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { Obj.Num(v.Get("B")) == 1 ? new TrueE() : new FalseE() }));
                if (Obj.Num(v.Get("C")) != 0) return Term.Goto(Blocks[target(ins, Dis(ins, "C"))]);
                break;
            case "GETUPVAL": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { Up(Dis(ins, "B")) })); break;
            case "SETUPVAL": S.Add(new Assign(new List<Expr> { Up(Dis(ins, "B")) }, new List<Expr> { R(A) })); break;
            case "GETIMPORT":
            {
                List<object?> raw = Obj.List(v.Get("names"));
                long lim = Obj.Num(v.Get("N"));
                List<string> names = new();
                foreach (object? x in raw)
                {
                    if (names.Count >= lim) break;
                    if (x is string s) names.Add(s);
                }
                Expr e = new Name(names[0], null);
                for (int i = 1; i < names.Count; i++) e = new Index(e, new String(names[i]));
                S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { e }));
                break;
            }
            case "GETGLOBAL": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Name((string)v.Get("K")!, null) })); break;
            case "SETGLOBAL": S.Add(new Assign(new List<Expr> { new Name((string)v.Get("K")!, null) }, new List<Expr> { R(A) })); break;
            case "GETTABLEKS": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Index(R(Dis(ins, "B")), KExpr(v.Get("K"))) })); break;
            case "SETTABLEKS": S.Add(new Assign(new List<Expr> { new Index(R(Dis(ins, "B")), KExpr(v.Get("K"))) }, new List<Expr> { R(A) })); break;
            case "GETTABLE": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Index(R(Dis(ins, "B")), R(Dis(ins, "C"))) })); break;
            case "SETTABLE": S.Add(new Assign(new List<Expr> { new Index(R(Dis(ins, "B")), R(Dis(ins, "C"))) }, new List<Expr> { R(A) })); break;
            case "GETTABLEN": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Index(R(Dis(ins, "B")), KExpr(Obj.Num(v.Get("N")) + 1)) })); break;
            case "SETTABLEN": S.Add(new Assign(new List<Expr> { new Index(R(Dis(ins, "B")), KExpr(Obj.Num(v.Get("N")) + 1)) }, new List<Expr> { R(A) })); break;
            case "NAMECALL":
                S.Add(new Assign(new List<Expr> { R(A + 1) }, new List<Expr> { R(Dis(ins, "B")) }));
                Namecall[(int)A] = v.Get("K");
                break;
            case "CALL":
            {
                long B = Obj.Num(v.Get("B"));
                long C = Obj.Num(v.Get("C"));
                Expr call;
                if (Namecall.TryGetValue((int)A, out object? key))
                {
                    Namecall.Remove((int)A);
                    List<Expr> args = B == 0 ? ArgList((int)A + 2, 0) : Range(A + 2, A + B);
                    call = new Method(R(A + 1), (string)key!, args);
                }
                else
                {
                    List<Expr> args = ArgList((int)A + 1, B);
                    call = new Call(R(A), args);
                }
                if (C == 0) PendingMulti = new Multi((int)A, call);
                else if (C == 1) S.Add(new CallStat(AsCall(call)));
                else if (C == 2) S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { call }));
                else
                {
                    List<Expr> tg = new();
                    for (long i = 0; i < C - 1; i++) tg.Add(R(A + i));
                    S.Add(new MultiAssign(tg, call));
                }
                break;
            }
            case "RETURN_BRK":
            {
                long Bc = Obj.Num(v.Get("B"));
                List<Expr> vals = Bc == 0 ? ArgList((int)A, 0) : Range(A, A + Bc - 1);
                return Term.Ret(vals);
            }
            case "SUBRK": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp("-", KExpr(v.Get("K")), R(Dis(ins, "B"))) })); break;
            case "DIVRK": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp("/", KExpr(v.Get("K")), R(Dis(ins, "B"))) })); break;
            case "AND": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp("and", R(Dis(ins, "B")), R(Dis(ins, "C"))) })); break;
            case "OR": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp("or", R(Dis(ins, "B")), R(Dis(ins, "C"))) })); break;
            case "ANDK": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp("and", R(Dis(ins, "B")), v.Get("K") is null ? new FalseE() : KExpr(v.Get("K"))) })); break;
            case "ORK": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp("or", R(Dis(ins, "B")), v.Get("K") is null ? new FalseE() : KExpr(v.Get("K"))) })); break;
            case "CONCAT":
            {
                long lo = Obj.Num(v.Get("B"));
                long hi = Obj.Num(v.Get("C"));
                Expr e = R(hi);
                for (long r = hi - 1; r >= lo; r--) e = new BinOp("..", R(r), e);
                S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { e }));
                break;
            }
            case "NOT": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new UnOp("not", R(Dis(ins, "B"))) })); break;
            case "MINUS": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new UnOp("-", R(Dis(ins, "B"))) })); break;
            case "LENGTH": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new UnOp("#", R(Dis(ins, "B"))) })); break;
            case "NEWTABLE":
            case "NEWTABLE0": S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Table(new List<TableField>()) })); break;
            case "SETLIST":
            {
                long Bs = Obj.Num(v.Get("B"));
                long C = Obj.Num(v.Get("C"));
                List<Expr> vals = C == 0 ? ArgList((int)Bs, 0) : Range(Bs, Bs + C - 1);
                S.Add(new SetList(R(A), (int)Obj.Num(v.Get("AUX")), vals));
                break;
            }
            case "GETVARARGS":
            {
                Vararg = true;
                long Bc = Obj.Num(v.Get("B"));
                if (Bc == 0) PendingMulti = new Multi((int)A, new Vararg());
                else if (Bc == 2) S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Paren(new Vararg()) }));
                else
                {
                    List<Expr> tg = new();
                    for (long i = 0; i < Bc - 1; i++) tg.Add(R(A + i));
                    S.Add(new MultiAssign(tg, new Vararg()));
                }
                break;
            }
            case "NEWCLOSURE":
            {
                Proto child = P.Protos[(int)Obj.Num(v.Get("D"))];
                List<Cap> caps = new();
                for (long j = 1; j <= child.Nups; j++)
                {
                    Ins c = P.Code[k + (int)j];
                    if (c.Op != "CAPTURE") throw new LiftError("missing capture after NEWCLOSURE at pc " + ins.Pc.ToString(CultureInfo.InvariantCulture));
                    long t = Obj.Num(c.V.Get("type"));
                    long x = Obj.Num(c.V.Get("index"));
                    if (t == 0) caps.Add(new Cap(x == A ? "self" : "val", R(x)));
                    else if (t == 1) caps.Add(new Cap("ref", R(x)));
                    else if (t == 2) caps.Add(new Cap("up", x < Upvars.Count ? Upvars[(int)x] : null!));
                    else throw new LiftError("capture type " + t.ToString(CultureInfo.InvariantCulture));
                }
                S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new Closure(child, caps) }));
                break;
            }
            case "CLOSEUPVALS": S.Add(new Close((int)A)); break;
            case "JUMP": return Term.Goto(Blocks[target(ins, Dis(ins, "D"))]);
            case "FORNPREP":
            {
                int bs = (int)A;
                S.Add(new ForNumPrep(bs, R(bs + 2), R(bs), R(bs + 1)));
                return Term.Goto(LoopHeader(new object[] { "fornum", bs }, loopHeaders, ins, k, target));
            }
            case "FORNLOOP":
            {
                string key = Key(new object[] { "fornum", A, target(ins, Dis(ins, "D")) });
                if (!loopHeaders.TryGetValue(key, out Block? h)) throw new LiftError("FORNLOOP without FORNPREP at pc " + ins.Pc.ToString(CultureInfo.InvariantCulture));
                return Term.Goto(h);
            }
            case "FORGPREP":
            case "FORGPREP_CHK":
            {
                int bs = (int)A;
                S.Add(new ForInPrep(bs, new List<Expr> { R(bs), R(bs + 1), R(bs + 2) }));
                int loopK = target(ins, Dis(ins, "D"));
                Ins gl = P.Code[loopK];
                if (gl.Op != "FORGLOOP") throw new LiftError("FORGPREP does not reach FORGLOOP");
                int bodyK = target(gl, Dis(gl, "D"));
                int exitK = loopK + 1;
                Block h = new Block(null, null, ("forin", bs, Obj.Num(gl.V.Get("N"))));
                int nv = (int)Obj.Num(gl.V.Get("N"));
                List<Name> lv = new();
                for (int i = 0; i < nv; i++) lv.Add(R(bs + 3 + i));
                Block lvBlock = new Block(new List<Stat> { new LoopVars("forin", bs, lv) }, Term.Goto(Blocks[bodyK]));
                h.Term = Term.ForIn(bs, nv, lvBlock, Blocks.TryGetValue(exitK, out Block? eb) ? eb : ExitBlock());
                loopHeaders[Key(new object[] { "forin", bs, bodyK })] = h;
                Headers.Add(h);
                return Term.Goto(h);
            }
            case "FORGLOOP":
            {
                int bodyK = target(ins, Dis(ins, "D"));
                string key = Key(new object[] { "forin", A, bodyK });
                if (!loopHeaders.TryGetValue(key, out Block? h)) throw new LiftError("FORGLOOP without FORGPREP at pc " + ins.Pc.ToString(CultureInfo.InvariantCulture));
                return Term.Goto(h);
            }
            default:
                if (Arith.TryGetValue(op, out string? ao))
                    S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp(ao, R(Dis(ins, "B")), R(Dis(ins, "C"))) }));
                else if (ArithK.TryGetValue(op, out string? ako))
                    S.Add(new Assign(new List<Expr> { R(A) }, new List<Expr> { new BinOp(ako, R(Dis(ins, "B")), KExpr(v.Get("K"))) }));
                else if (CondJumps.Contains(op))
                {
                    Expr cond = CondExpr(op, v);
                    Block t = Blocks[target(ins, Dis(ins, "D"))];
                    if (!Blocks.TryGetValue(k + 1, out Block? f)) throw new LiftError("conditional jump at end of code");
                    return Term.Branch(cond, t, f);
                }
                else throw new LiftError("cannot lift " + op + " at pc " + ins.Pc.ToString(CultureInfo.InvariantCulture));
                break;
        }
        return null;
    }

    private static Call AsCall(Expr e)
    {
        if (e is Call c) return c;
        Method m = (Method)e;
        return new Call(m, new List<Expr>());
    }

    private List<Expr> Range(long lo, long hi)
    {
        List<Expr> r = new();
        for (long i = lo; i < hi; i++) r.Add(R(i));
        return r;
    }

    private static string Key(object? o) => o switch
    {
        null => "",
        string s => s,
        long l => l.ToString(CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        object[] a => string.Join(":", a.Select(Key)),
        _ => o.ToString() ?? ""
    };

    private static Block ExitBlock() => new(new List<Stat>(), Term.Ret(new List<Expr>()));

    private Block LoopHeader(object key0, Dictionary<string, Block> loopHeaders, Ins ins, int k, Func<Ins, long, int> target)
    {
        object[] parts = (object[])key0;
        int bs = (int)Obj.Num(parts[1]);
        int exitK = target(ins, Dis(ins, "D"));
        List<Ins> code = P.Code;
        int lk = exitK - 1;
        while (lk > k && code[lk].Op != "FORNLOOP") lk--;
        if (code[lk].Op != "FORNLOOP" || Obj.Num(code[lk].V.Get("A")) != bs)
            throw new LiftError("FORNLOOP not found for FORNPREP at pc " + ins.Pc.ToString(CultureInfo.InvariantCulture));
        int bodyK = k + 1;
        if (!Blocks.TryGetValue(bodyK, out Block? body)) throw new LiftError("numeric for body missing");
        Block h = new Block(null, null, ("fornum", bs));
        Block lv = new Block(new List<Stat> { new LoopVars("fornum", bs, new List<Name> { R(bs + 2) }) }, Term.Goto(body));
        h.Term = Term.ForNum(bs, lv, Blocks.TryGetValue(exitK, out Block? eb) ? eb : ExitBlock());
        loopHeaders[Key(new object[] { "fornum", bs, bodyK })] = h;
        Headers.Add(h);
        return h;
    }

    public Expr CondExpr(string op, ValMap v)
    {
        long A = Obj.Num(v.Get("A"));
        switch (op)
        {
            case "JUMPIF": return R(A);
            case "JUMPIFNOT": return new UnOp("not", R(A));
            case "JUMPIFEQ":
            case "JUMPIFNOTEQ":
            case "JUMPIFLT":
            case "JUMPIFNOTLT":
            case "JUMPIFLE":
            case "JUMPIFNOTLE":
            {
                Expr l = R(A);
                Expr r = R(Obj.Num(v.Get("B")));
                string baseOp = op.EndsWith("EQ", StringComparison.Ordinal) ? "==" : op.EndsWith("LT", StringComparison.Ordinal) ? "<" : "<=";
                Expr e = new BinOp(baseOp, l, r);
                if (op.Contains("NOT", StringComparison.Ordinal)) e = baseOp == "==" ? new BinOp("~=", l, r) : new UnOp("not", e);
                return e;
            }
            case "JUMPXEQKNIL": return new BinOp(Obj.Num(v.Get("NOT")) != 0 ? "~=" : "==", R(A), new Nil());
            case "JUMPXEQK":
            case "JUMPXEQKB": return new BinOp(Obj.Num(v.Get("NOT")) != 0 ? "~=" : "==", R(A), KExpr(v.Get("K")));
            default: throw new LiftError(op);
        }
    }
}
