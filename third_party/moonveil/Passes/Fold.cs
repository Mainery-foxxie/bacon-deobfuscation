#nullable enable
using System.Globalization;
using System.Numerics;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Eval;
using MoonVeil.Core.Rendering;

namespace MoonVeil.Core.Passes;

public static class Fold
{
    internal static readonly HashSet<Var> VarRef = new(ReferenceEqualityComparer.Instance);
    internal static readonly HashSet<Function> FuncRef = new(ReferenceEqualityComparer.Instance);

    public static Expr? ArithExpr(Expr e) => AstOps.WalkExpr(e, x =>
    {
        if (x is BinOp b && b.Op is "+" or "-" or "*" or "/" or "%" or "//" or "^")
        {
            var a = AstOps.NumVal(b.Left);
            var c = AstOps.NumVal(b.Right);
            if (a is not null && c is not null)
            {
                object r = LuaValues.Arith(b.Op, a.Value, c.Value);
                if (r is double d && (double.IsNaN(d) || double.IsInfinity(d))) return null;
                return Evaluator.ValueToExpr(r);
            }
        }
        if (x is UnOp u && u.Op == "-" && u.Operand is Number) return null;
        if (x is Paren p)
        {
            if (p.Expr is Number or Ast.String or Name or TrueE or FalseE or Nil) return p.Expr;
            if (p.Expr is UnOp uu && uu.Op == "-" && uu.Operand is Number) return p.Expr;
        }
        return null;
    });

    public static void Arith(List<Stat> stats)
    {
        AstOps.MapExprs(stats, AstOps.WithFunctions(x => x is BinOp or Paren or UnOp ? ArithExpr(x) : null));
    }

    public static int Round(List<Stat> ast, bool cp = true)
    {
        int total = 0;
        for (int i = 0; i < 20; i++)
        {
            Arith(ast);
            if (cp) total += Propagate.ConstPropagate(ast);
            var pf = new PureFolder(ast);
            pf.Run();
            int n = Pools.Inline(ast);
            total += pf.Folded + n;
            if (pf.Folded == 0 && n == 0) break;
        }
        Arith(ast);
        return total;
    }

    public static IEnumerable<Stat> IterStats(List<Stat> stats)
    {
        var stack = new Stack<List<Stat>>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            foreach (var st in x)
            {
                yield return st;
                foreach (var b in AstOps.SubBlocks(st)) stack.Push(b);
                foreach (var e in AstOps.StatExprs(st))
                    foreach (var f in FuncsIn(e)) stack.Push(f.Body);
            }
        }
    }

    public static List<Function> FuncsIn(Expr e)
    {
        var outp = new List<Function>();
        if (e is Function f)
        {
            outp.Add(f);
            return outp;
        }
        if (IsLeaf(e)) return outp;
        var stack = new Stack<Expr>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Function g)
            {
                outp.Add(g);
                continue;
            }
            if (IsLeaf(x)) continue;
            foreach (var c in AstOps.ChildrenExprs(x)) stack.Push(c);
        }
        return outp;
    }

    internal static bool IsLeaf(Expr e) => e is Name or Number or Ast.String or Nil or TrueE or FalseE or Vararg or Function or MultiRef or SelectN or ClosureExpr;

    internal static bool IsVar(Expr e, Var v) => AstOps.Unparen(e) is Name n && ReferenceEquals(n.Var, v);

    internal static Var? NameVar(Expr e) => AstOps.Unparen(e) is Name n ? n.Var : null;

    internal static string PyNum(object v) => v switch
    {
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? ""
    };

    internal static object KeyVal(object v) => v is double d && double.IsFinite(d) && d == Math.Floor(d) ? (object)(long)d : v;

    internal static bool SrcEq(List<Stat> a, List<Stat> b)
    {
        try { return Printer.ToSource(a) == Printer.ToSource(b); }
        catch { return false; }
    }

    internal static string ExprSrc(Expr e) => Printer.ExprToSource(e);

    internal static object? ConstValue(Expr e)
    {
        e = AstOps.Unparen(e);
        switch (e)
        {
            case Number n: return n.Value;
            case Ast.String s: return s.Value;
            case TrueE: return true;
            case FalseE: return false;
            case Nil: return null;
            default:
                var v = AstOps.NumVal(e);
                if (v is not null) return KeyVal(v.Value);
                throw new NotConst("pool value");
        }
    }

    internal static void NegateCmpParts(Expr c, List<BinOp> parts)
    {
        c = AstOps.Unparen(c);
        if (c is BinOp b && b.Op is "and" or "or")
        {
            NegateCmpParts(b.Left, parts);
            NegateCmpParts(b.Right, parts);
        }
        else if (c is UnOp u && u.Op == "not") NegateCmpParts(u.Operand, parts);
        else if (c is BinOp bc) parts.Add(bc);
    }

    internal static (Var I, Var L, Var Step)? MatchForCond(Expr c)
    {
        var parts = new List<BinOp>();
        NegateCmpParts(c, parts);
        Var? step = null;
        (Var, Var)? gt = null;
        (Var, Var)? lt = null;
        foreach (var p in parts)
        {
            var l = AstOps.Unparen(p.Left);
            var r = AstOps.Unparen(p.Right);
            var lv = NameVar(l);
            var rv = NameVar(r);
            if (p.Op is ">=" or "<" && r is Number n && Convert.ToDouble(n.Value, CultureInfo.InvariantCulture) == 0 && lv is not null)
            {
                if (step is null) step = lv;
                else if (!ReferenceEquals(step, lv)) return null;
            }
            else if (p.Op is ">" or "<" && lv is not null && rv is not null)
            {
                if (p.Op == ">") gt = (lv, rv);
                else lt = (lv, rv);
            }
            else if (p.Op is "==" or "~=" && lv is not null && ReferenceEquals(lv, rv)) { }
            else return null;
        }
        if (step is null || gt is null || lt is null || !ReferenceEquals(gt.Value.Item1, lt.Value.Item1) || !ReferenceEquals(gt.Value.Item2, lt.Value.Item2)) return null;
        var i = gt.Value.Item1;
        var lim = gt.Value.Item2;
        if (ReferenceEquals(step, i) || ReferenceEquals(step, lim) || ReferenceEquals(i, lim)) return null;
        return (i, lim, step);
    }

    internal static int? AssignOf(Stat st, Var v)
    {
        if (st is Assign a && a.Targets.Count == a.Exprs.Count)
            for (int k = 0; k < a.Targets.Count; k++)
                if (IsVar(a.Targets[k], v)) return k;
        return null;
    }

    internal static bool IsCopy(Stat st, Var dst, Var src) =>
        st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && IsVar(a.Targets[0], dst) && IsVar(a.Exprs[0], src);

    internal static bool IsNaNCheck(Stat st, Var v, Func<List<Stat>, bool> pred)
    {
        if (st is not If nif || nif.Tests.Count != 1 || !(nif.Orelse is null || (nif.Orelse.Count == 1 && nif.Orelse[0] is Continue))) return false;
        var c = AstOps.Unparen(NormCmp(nif.Tests[0]));
        if (c is BinOp b && b.Op == "~=" && IsVar(b.Left, v) && IsVar(b.Right, v)) return pred(nif.Blocks[0]);
        return false;
    }

    internal static int CountVarUses(IEnumerable<Node> nodes, Var v)
    {
        int n = 0;
        foreach (var e in nodes) if (e is Name name && ReferenceEquals(name.Var, v)) n++;
        return n;
    }

    internal static Expr NormCmp(Expr c)
    {
        var c0 = AstOps.Unparen(c);
        if (c0 is UnOp u && u.Op == "not")
        {
            var x = AstOps.Unparen(u.Operand);
            if (x is BinOp b && b.Op == "~=") return new BinOp("==", b.Left, b.Right);
            if (x is BinOp be && be.Op == "==") return new BinOp("~=", be.Left, be.Right);
        }
        return c;
    }

    internal static Expr Negate(Expr c)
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

    internal static void NormLoopTail(List<Stat> body)
    {
        if (body.Count < 2 || body[^1] is not Break || body[^2] is not If st) return;
        if (st.Tests.Count != 1 || st.Orelse is not null || st.Blocks[0].Count != 1 || st.Blocks[0][0] is not Continue) return;
        var nb = new List<Stat> { new If(new List<Expr> { NormCmp(Negate(st.Tests[0])) }, new List<List<Stat>> { new() { new Break() } }, null) };
        body.RemoveRange(body.Count - 2, 2);
        body.AddRange(nb);
    }

    internal static void NormAllLoops(List<Stat> stats)
    {
        foreach (var st in IterStats(stats))
        {
            if (st is While or Repeat or NumFor or GenFor)
            {
                List<Stat>? body = st switch
                {
                    While w => w.Body,
                    Repeat r => r.Body,
                    NumFor nf => nf.Body,
                    GenFor gf => gf.Body,
                    _ => null
                };
                if (body is not null) NormLoopTail(body);
            }
            if (st is If nif)
                for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = NormCmp(nif.Tests[i]);
        }
    }

    internal static bool TerminatesList(List<Stat> stats) => stats.Count > 0 && stats[^1] is Return or Break or Continue;

    internal static bool AfterMatches(List<Stat> nanTail, List<Stat> after)
    {
        if (nanTail.Count == 0) return true;
        int n = nanTail.Count;
        if (after.Count >= n && SrcEq(nanTail, after.GetRange(0, n))) return true;
        if (after.Count == 0 && TerminatesList(nanTail)) return true;
        if (after.Count == n - 1 && TerminatesList(nanTail) && SrcEq(nanTail.GetRange(0, n - 1), after)) return true;
        return false;
    }

    internal static bool ResugarFor(List<Stat> stats, List<Stat>? cont = null)
    {
        bool changed = false;
        for (int idx = 0; idx < stats.Count; idx++)
        {
            var st = stats[idx];
            if (st is If or Do)
            {
                var subCont = new List<Stat>();
                for (int j = idx + 1; j < stats.Count; j++) subCont.Add(stats[j]);
                if (cont is not null) subCont.AddRange(cont);
                foreach (var b in AstOps.SubBlocks(st)) if (ResugarFor(b, subCont)) changed = true;
            }
            else
            {
                foreach (var b in AstOps.SubBlocks(st)) if (ResugarFor(b, new List<Stat>())) changed = true;
            }
            foreach (var e in AstOps.StatExprs(st))
                foreach (var f in FuncsIn(e))
                    if (ResugarFor(f.Body, null)) changed = true;
        }
        int k = 0;
        while (k < stats.Count)
        {
            var w = stats[k];
            if (w is If nif && nif.Tests.Count == 1 && nif.Blocks[0].Count > 0 && nif.Blocks[0][0] is While)
            {
                var c = AstOps.Unparen(NormCmp(nif.Tests[0]));
                var body0 = nif.Blocks[0];
                var m0 = MatchForCond(((While)body0[0]).Cond);
                if (m0 is not null && c is BinOp cb && cb.Op == "==" && IsVar(cb.Left, m0.Value.L) && IsVar(cb.Right, m0.Value.L))
                {
                    var rest = body0.GetRange(1, body0.Count - 1);
                    if ((nif.Orelse is null && rest.Count == 0) || (nif.Orelse is not null && SrcEq(rest, nif.Orelse)))
                    {
                        var rep = new List<Stat> { body0[0] };
                        rep.AddRange(rest);
                        stats.RemoveAt(k);
                        stats.InsertRange(k, rep);
                        w = stats[k];
                    }
                }
            }
            if (w is not While wh)
            {
                k++;
                continue;
            }
            var m = MatchForCond(wh.Cond);
            if (m is null)
            {
                k++;
                continue;
            }
            var (I, L, STEP) = m.Value;
            var body = wh.Body;
            bool tailOk = false;
            Var? V = null;
            List<Stat>? newBody = null;
            if (body.Count >= 2)
            {
                var last = body[^1];
                if (IsNaNCheck(last, I, b => b.Count == 1 && b[0] is Break))
                {
                    int j = body.Count - 2;
                    if (j >= 0 && body[j] is Assign aj && aj.Targets.Count == 1 && AstOps.Unparen(aj.Exprs[0]) is BinOp) { }
                    if (j >= 0 && body[j] is Assign av && av.Targets.Count == 1 && IsVar(av.Exprs[0], I) && NameVar(av.Targets[0]) is not null)
                    {
                        V = NameVar(av.Targets[0]);
                        j--;
                    }
                    var inc = j >= 0 ? body[j] : null;
                    if (inc is Assign ia && ia.Targets.Count == 1 && IsVar(ia.Targets[0], I))
                    {
                        var ie = AstOps.Unparen(ia.Exprs[0]);
                        if (ie is BinOp ib && ib.Op == "+" && IsVar(ib.Left, I) && IsVar(ib.Right, STEP))
                        {
                            tailOk = true;
                            newBody = body.GetRange(0, j);
                        }
                    }
                }
            }
            if (!tailOk || newBody is null)
            {
                k++;
                continue;
            }
            int p = k - 1;
            List<Stat>? nanTail = null;
            if (p >= 0 && IsNaNCheck(stats[p], L, _ => true))
            {
                nanTail = ((If)stats[p]).Blocks[0];
                p--;
            }
            if (p >= 0 && V is not null && IsCopy(stats[p], V, I)) p--;
            else if (p >= 0 && V is null && stats[p] is Assign av2 && av2.Targets.Count == 1 && IsVar(av2.Exprs[0], I))
            {
                V = NameVar(av2.Targets[0]);
                p--;
            }
            var init = new Dictionary<Var, (int Pos, int Idx)>();
            int q = p;
            while (q >= 0 && init.Count < 3)
            {
                var s = stats[q];
                bool found = false;
                foreach (var v in new[] { I, L, STEP })
                {
                    if (init.ContainsKey(v)) continue;
                    var ix = AssignOf(s, v);
                    if (ix is not null)
                    {
                        init[v] = (q, ix.Value);
                        found = true;
                    }
                }
                if (!found) break;
                q--;
            }
            if (init.Count != 3)
            {
                k++;
                continue;
            }
            var after = stats.GetRange(k + 1, stats.Count - k - 1);
            if (nanTail is not null)
            {
                var afterCont = new List<Stat>(after);
                if (cont is not null) afterCont.AddRange(cont);
                if (!AfterMatches(nanTail, after) && !AfterMatches(nanTail, afterCont))
                {
                    k++;
                    continue;
                }
            }
            if (new[] { I, L, STEP }.Any(v => CountVarUses(AstOps.IterNodes(newBody), v) > 0))
            {
                k++;
                continue;
            }
            V ??= I;
            var start = ((Assign)stats[init[I].Pos]).Exprs[init[I].Idx];
            var stop = ((Assign)stats[init[L].Pos]).Exprs[init[L].Idx];
            var step = ((Assign)stats[init[STEP].Pos]).Exprs[init[STEP].Idx];
            foreach (var v in new[] { I, L, STEP })
            {
                var (qi, ii) = init[v];
                var s = (Assign)stats[qi];
                var ti = new List<int>();
                for (int z = 0; z < s.Targets.Count; z++) if (!IsVar(s.Targets[z], v)) ti.Add(z);
                var nt = new List<Expr>();
                var ne = new List<Expr>();
                foreach (var z in ti)
                {
                    nt.Add(s.Targets[z]);
                    if (z < s.Exprs.Count) ne.Add(s.Exprs[z]);
                }
                s.Targets = nt;
                s.Exprs = ne;
            }
            var stepv = AstOps.NumVal(step);
            var NV = new Var(V.Name, "for", V.Func);
            AstOps.MapExprs(newBody, AstOps.WithFunctions(x => x is Name nn && ReferenceEquals(nn.Var, V) ? new Name(NV.Name, NV) : null));
            foreach (var st2 in IterStats(newBody))
            {
                if (st2 is Assign aa)
                    for (int z = 0; z < aa.Targets.Count; z++)
                        if (aa.Targets[z] is Name tn && ReferenceEquals(tn.Var, V)) aa.Targets[z] = new Name(NV.Name, NV);
            }
            var nf = new NumFor(NV.Name, start, stop, stepv == 1 ? null : step, newBody, new List<Var> { NV });
            ShiftFor(nf);
            var newStats = new List<Stat>();
            for (int z = 0; z <= q; z++) newStats.Add(stats[z]);
            for (int z = q + 1; z <= p; z++)
                if (stats[z] is not Assign em || em.Targets.Count > 0) newStats.Add(stats[z]);
            newStats.Add(nf);
            if (nanTail is not null && TerminatesList(nanTail) && after.Count == 0) newStats.AddRange(nanTail);
            newStats.AddRange(after);
            stats.Clear();
            stats.AddRange(newStats);
            changed = true;
            k = newStats.Count - after.Count;
        }
        return changed;
    }

    internal static void ShiftFor(NumFor nf)
    {
        var v = nf.Vars.Count > 0 ? nf.Vars[0] : null!;
        var uses = new List<double>();
        int total = 0;
        foreach (var e in AstOps.IterNodes(nf.Body))
        {
            if (e is Name n && ReferenceEquals(n.Var, v)) total++;
            if (e is BinOp b && b.Op == "-" && IsVar(b.Left, v) && AstOps.Unparen(b.Right) is Number rn)
                uses.Add(LuaValues.D(rn.Value));
        }
        if (total == 0)
        {
            var a = AstOps.NumVal(nf.Start);
            var b2 = AstOps.NumVal(nf.Stop);
            var st = nf.Step is null ? 1 : AstOps.NumVal(nf.Step);
            if (a is not null && b2 is not null && st == 1 && IsIntLiteral(nf.Start) && a.Value != 1)
            {
                nf.Start = new Number(1L);
                nf.Stop = Evaluator.ValueToExpr(LuaValues.Num(b2.Value - a.Value + 1));
            }
            return;
        }
        if (uses.Count == 0 || uses.Distinct().Count() != 1 || uses.Count != total) return;
        double c = uses[0];
        if (AstOps.NumVal(nf.Start) is null) return;
        Expr Sub(Expr x) => ArithExpr(new BinOp("-", x, new Number(c))) ?? x;
        Expr StripPlus(Expr x)
        {
            var x0 = AstOps.Unparen(x);
            if (x0 is BinOp bp && bp.Op == "+" && AstOps.NumVal(bp.Right) == c) return bp.Left;
            return Sub(x);
        }
        nf.Start = StripPlus(nf.Start);
        nf.Stop = StripPlus(nf.Stop);
        AstOps.MapExprs(nf.Body, AstOps.WithFunctions(x =>
        {
            if (x is BinOp bb && bb.Op == "-" && IsVar(bb.Left, v) && AstOps.NumVal(bb.Right) == c)
                return new Name(v.Name, v);
            if (x is Paren pp && pp.Expr is Name pn && ReferenceEquals(pn.Var, v)) return pp.Expr;
            return null;
        }));
    }

    internal static bool IsIntLiteral(Expr e) => AstOps.Unparen(e) is Number n && n.Value is long or int or short or byte or BigInteger;

    internal static void ShiftAllFor(List<Stat> stats)
    {
        foreach (var st in IterStats(stats)) if (st is NumFor nf) ShiftFor(nf);
    }
}
