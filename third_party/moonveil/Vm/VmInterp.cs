#nullable enable
using MoonVeil.Core.Ast;
using static MoonVeil.Core.Ast.AstOps;

namespace MoonVeil.Core.Vm;

public sealed class InterpInfo
{
    public Function Func = default!;
    public While Loop = default!;
    public List<Stat> Pre = new();
    public Var R = default!, Protos = default!, Code = default!, Va = default!;
    public Var Inst = default!, Op = default!, Pc = default!, Flag = default!;
    public object Opkey = default!;
    public Var? Top;
    public List<(Var? Var, string? Mode)> Weak = new();
}

public static class VmInterp
{
    private static readonly object Unknown = new();

    public static List<(Function Func, InterpInfo Info)> FindInterpreters(List<Stat> chunk)
    {
        var outList = new List<(Function, InterpInfo)>();
        foreach (var f in AllFunctions(chunk))
        {
            var info = MatchInterp(f);
            if (info is not null) outList.Add((f, info));
        }
        return outList;
    }

    public static List<Function> AllFunctions(List<Stat> stats)
    {
        var res = new List<Function>();
        var stack = new Stack<List<Stat>>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            var body = stack.Pop();
            foreach (var st in body)
            {
                foreach (var b in SubBlocks(st)) stack.Push(b);
                if (st is LocalFunction lf)
                {
                    res.Add(lf.Func);
                    stack.Push(lf.Func.Body);
                }
                if (st is LocalFunction) continue;
                foreach (var e in StatExprs(st))
                    foreach (var f in ExprFuncs(e))
                    {
                        res.Add(f);
                        stack.Push(f.Body);
                    }
            }
        }
        return res;
    }

    private static List<Function> ExprFuncs(Expr e)
    {
        var outList = new List<Function>();
        var stack = new Stack<Expr>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Function f)
            {
                outList.Add(f);
                continue;
            }
            foreach (var child in ChildrenList(x))
                if (child is Expr ce) stack.Push(ce);
        }
        return outList;
    }

    public static InterpInfo? MatchInterp(Function f)
    {
        if (f.Params.Count != 4) return null;
        While? loop = null;
        var pre = new List<Stat>();
        foreach (var st in f.Body)
        {
            if (st is While w && w.Cond is TrueE)
            {
                loop = w;
                break;
            }
            pre.Add(st);
        }
        if (loop is null || loop.Body.Count < 4) return null;
        var b = loop.Body;
        while (b.Count > 0 && b[0] is Local l && l.Exprs.Count == 0) b = b.Skip(1).ToList();
        if (b.Count < 4) return null;
        if (b[0] is not If s0 || s0.Tests.Count != 1 || s0.Orelse is not null) return null;
        var c = Unparen(s0.Tests[0]);
        if (c is not UnOp { Op: "not" } notE || !IsName(notE.Operand)) return null;
        var flag = ((Name)Unparen(notE.Operand)).Var;
        var body = s0.Blocks[0];
        if (body.Count != 2 || body[0] is not Assign a0 || body[1] is not Assign a1) return null;
        if (a0.Targets.Count != 1 || !IsName(a0.Targets[0]) || a0.Exprs[0] is not Index codeE) return null;
        var inst = ((Name)Unparen(a0.Targets[0])).Var;
        if (!IsName(codeE.Obj) || !IsName(codeE.Key)) return null;
        var code = ((Name)Unparen(codeE.Obj)).Var;
        var pc = ((Name)Unparen(codeE.Key)).Var;
        if (a1.Targets.Count != 1 || !IsName(a1.Targets[0]) || a1.Exprs[0] is not Index ie) return null;
        var op = ((Name)Unparen(a1.Targets[0])).Var;
        if (!IsName(ie.Obj, inst) || ie.Key is not Number key) return null;
        var opkey = key.Value;
        var pvars = f.PVars;
        if (code != pvars[2]) return null;
        var info = new InterpInfo
        {
            R = pvars[0], Protos = pvars[1], Code = pvars[2], Va = pvars[3],
            Inst = inst!, Op = op!, Pc = pc!, Flag = flag!, Opkey = opkey,
            Loop = loop, Pre = pre, Func = f,
        };
        foreach (var st in pre)
        {
            if (st is not Assign and not Local) continue;
            var targets = st is Assign asn ? asn.Targets : ((Local)st).Names.Select(n => (Expr)new Name(n, null)).ToList();
            var exprs = st is Assign asn2 ? asn2.Exprs : ((Local)st).Exprs;
            var vars = st is Local lf ? lf.Vars : null;
            for (int i = 0; i < targets.Count && i < exprs.Count; i++)
            {
                var e2 = Unparen(exprs[i]);
                Var? tv = vars is not null && i < vars.Count ? vars[i] : (targets[i] is Name tn ? tn.Var : null);
                bool negOne = e2 is UnOp { Op: "-" } u && Unparen(u.Operand) is Number n && VmOps.NumEq(n.Value, 1);
                negOne |= e2 is Number neg && VmOps.NumEq(neg.Value, -1);
                if (negOne)
                {
                    info.Top = tv;
                }
                else if (e2 is Call call && call.Args.Count == 2 && call.Args[1] is Table tm)
                {
                    string? mode = null;
                    foreach (var fld in tm.Fields)
                        if (fld.Value is String sv) mode = sv.Value;
                    info.Weak.Add((tv, mode));
                }
            }
        }
        return info;
    }

    public static bool TerminatesSimple(List<Stat> stats) =>
        stats.Count > 0 && stats[^1] is Continue or Break or Return;

    public sealed class OpFolder
    {
        private readonly Var _op;
        private readonly double _v;

        public OpFolder(Var op, double value)
        {
            _op = op;
            _v = value;
        }

        private object CmpVal(Expr c)
        {
            c = Unparen(c);
            if (c is BinOp b && b.Op is "<" or "<=" or ">" or ">=" or "==" or "~=")
            {
                var l = Unparen(b.Left);
                var r = Unparen(b.Right);
                double a, d;
                if (IsName(l, _op) && r is Number rn)
                {
                    a = _v;
                    d = NumVal(rn) ?? 0;
                }
                else if (IsName(r, _op) && l is Number ln)
                {
                    a = NumVal(ln) ?? 0;
                    d = _v;
                }
                else return Unknown;
                return b.Op switch
                {
                    "<" => a < d,
                    "<=" => a <= d,
                    ">" => a > d,
                    ">=" => a >= d,
                    "==" => a == d,
                    _ => a != d,
                };
            }
            return Unknown;
        }

        public object Fold(Expr c)
        {
            var c0 = Unparen(c);
            var r = CmpVal(c0);
            if (!ReferenceEquals(r, Unknown)) return r;
            if (c0 is UnOp { Op: "not" } u)
            {
                var x = Fold(u.Operand);
                if (x is bool bx) return !bx;
                return new UnOp("not", (Expr)x);
            }
            if (c0 is BinOp b && b.Op is "and" or "or")
            {
                var l = Fold(b.Left);
                if (b.Op == "and")
                {
                    if (l is bool lb && !lb) return false;
                    var rr = Fold(b.Right);
                    if (l is bool lt && lt) return rr;
                    if (rr is bool rt && rt) return l;
                    if (rr is bool rf && !rf) return false;
                    return new BinOp("and", (Expr)l, (Expr)rr);
                }
                if (l is bool ltrue && ltrue) return true;
                var r2 = Fold(b.Right);
                if (l is bool lf && !lf) return r2;
                if (r2 is bool rfalse && !rfalse) return l;
                if (r2 is bool rtrue && rtrue) return true;
                return new BinOp("or", (Expr)l, (Expr)r2);
            }
            return c;
        }

        public bool MentionsOp(Expr e)
        {
            var stack = new Stack<Expr>();
            stack.Push(e);
            while (stack.Count > 0)
            {
                var x = stack.Pop();
                if (x is Name n && n.Var == _op) return true;
                if (x is Function) continue;
                foreach (var child in ChildrenList(x))
                    if (child is Expr ce) stack.Push(ce);
            }
            return false;
        }

        public List<Stat> Block(List<Stat> stats)
        {
            var outList = new List<Stat>();
            foreach (var st in stats)
            {
                var t = st.Kind;
                if (st is If nif)
                {
                    var tests = new List<Expr>();
                    var blocks = new List<List<Stat>>();
                    List<Stat>? orelse = nif.Orelse;
                    List<Stat>? taken = null;
                    for (int i = 0; i < nif.Tests.Count; i++)
                    {
                        var cond = nif.Tests[i];
                        var f = MentionsOp(cond) ? Fold(cond) : cond;
                        if (f is bool fv && !fv) continue;
                        if (f is bool tv && tv)
                        {
                            taken = nif.Blocks[i];
                            break;
                        }
                        tests.Add((Expr)f);
                        blocks.Add(Block(nif.Blocks[i]));
                    }
                    if (taken is not null)
                    {
                        if (tests.Count == 0)
                        {
                            outList.AddRange(Block(taken));
                            if (TerminatesSimple(outList)) return outList;
                            continue;
                        }
                        orelse = taken;
                    }
                    if (tests.Count == 0)
                    {
                        if (orelse is not null)
                        {
                            outList.AddRange(Block(orelse));
                            if (TerminatesSimple(outList)) return outList;
                        }
                        continue;
                    }
                    outList.Add(new If(tests, blocks, orelse is not null ? Block(orelse) : null));
                    continue;
                }
                outList.Add(st);
                if (t is NodeKind.Continue or NodeKind.Break or NodeKind.Return) return outList;
            }
            return outList;
        }
    }

    public static (List<Stat> Prologue, List<List<Stat>> Handlers) ResidualHandlers(InterpInfo info)
    {
        var body = info.Loop.Body;
        int k = 0;
        var probe = new OpFolder(info.Op, 0);
        while (k < body.Count)
        {
            if (body[k] is If nif)
            {
                bool found = false;
                foreach (var c in nif.Tests)
                    if (probe.MentionsOp(c)) found = true;
                if (found) break;
            }
            k++;
        }
        var prologue = body.GetRange(0, k);
        var dispatch = body.GetRange(k, body.Count - k);
        var res = new List<List<Stat>>(256);
        for (int v = 0; v < 256; v++) res.Add(new OpFolder(info.Op, v).Block(dispatch));
        return (prologue, res);
    }
}
