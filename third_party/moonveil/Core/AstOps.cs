#nullable enable
namespace MoonVeil.Core.Ast;

public static partial class AstOps
{
    public static List<Node> ChildrenList(Node node)
    {
        var result = new List<Node>();
        switch (node)
        {
            case Function f:
                AddAll(result, f.Body);
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var fld = t.Fields[i];
                    if (fld.Kind == "expr" && fld.Key is not null) result.Add(fld.Key);
                    if (fld.Value is not null) result.Add(fld.Value);
                }
                break;
            case BinOp b:
                result.Add(b.Left);
                result.Add(b.Right);
                break;
            case UnOp u:
                result.Add(u.Operand);
                break;
            case Index ix:
                result.Add(ix.Obj);
                result.Add(ix.Key);
                break;
            case Call c:
                result.Add(c.Func);
                AddAll(result, c.Args);
                break;
            case Method m:
                result.Add(m.Obj);
                AddAll(result, m.Args);
                break;
            case Paren p:
                result.Add(p.Expr);
                break;
            case IfExpr ie:
                AddAll(result, ie.Conds);
                AddAll(result, ie.Values);
                if (ie.Orelse is not null) result.Add(ie.Orelse);
                break;
            case Local l:
                AddAll(result, l.Exprs);
                break;
            case Assign a:
                AddAll(result, a.Targets);
                AddAll(result, a.Exprs);
                break;
            case CompoundAssign ca:
                result.Add(ca.Target);
                result.Add(ca.Expr);
                break;
            case CallStat cs:
                result.Add(cs.Call);
                break;
            case Do d:
                AddAll(result, d.Body);
                break;
            case While w:
                result.Add(w.Cond);
                AddAll(result, w.Body);
                break;
            case Repeat r:
                AddAll(result, r.Body);
                result.Add(r.Cond);
                break;
            case If nif:
                AddAll(result, nif.Tests);
                for (int i = 0; i < nif.Blocks.Count; i++) AddAll(result, nif.Blocks[i]);
                if (nif.Orelse is not null) AddAll(result, nif.Orelse);
                break;
            case NumFor nf:
                result.Add(nf.Start);
                result.Add(nf.Stop);
                if (nf.Step is not null) result.Add(nf.Step);
                AddAll(result, nf.Body);
                break;
            case GenFor gf:
                AddAll(result, gf.Exprs);
                AddAll(result, gf.Body);
                break;
            case FunctionStat fs:
                result.Add(fs.Target);
                result.Add(fs.Func);
                break;
            case LocalFunction lf:
                result.Add(lf.Func);
                break;
            case Return ret:
                AddAll(result, ret.Exprs);
                break;
            case ClosureExpr ce:
                AddAll(result, ce.Upvals);
                if (ce.Func is not null) result.Add(ce.Func);
                break;
            case MultiAssign ma:
                result.Add(ma.Expr);
                break;
            case SetListMulti sl:
                result.Add(sl.Table);
                result.Add(sl.Index);
                result.Add(sl.Expr);
                break;
        }
        return result;
    }

    private static void AddAll(List<Node> dst, IReadOnlyList<Node>? src)
    {
        if (src is null) return;
        for (int i = 0; i < src.Count; i++)
            if (src[i] is not null) dst.Add(src[i]);
    }

    public static IEnumerable<Node> Walk(Node root)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            var kids = ChildrenList(n);
            for (int i = 0; i < kids.Count; i++) stack.Push(kids[i]);
        }
    }

    public static IEnumerable<Node> WalkBlock(IReadOnlyList<Stat> stats)
    {
        var stack = new Stack<Node>();
        for (int i = stats.Count - 1; i >= 0; i--) stack.Push(stats[i]);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            var kids = ChildrenList(n);
            for (int i = 0; i < kids.Count; i++) stack.Push(kids[i]);
        }
    }

    public static IEnumerable<Node> WalkBlock(IEnumerable<Stat> stats) => WalkBlock(stats as IReadOnlyList<Stat> ?? new List<Stat>(stats));

    public static Expr RewriteExpr(Expr e, Func<Node, Node?> fn)
    {
        switch (e)
        {
            case BinOp b:
                b.Left = RewriteExpr(b.Left, fn);
                b.Right = RewriteExpr(b.Right, fn);
                break;
            case UnOp u:
                u.Operand = RewriteExpr(u.Operand, fn);
                break;
            case Index ix:
                ix.Obj = RewriteExpr(ix.Obj, fn);
                ix.Key = RewriteExpr(ix.Key, fn);
                break;
            case Call c:
                c.Func = RewriteExpr(c.Func, fn);
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = RewriteExpr(c.Args[i], fn);
                break;
            case Method m:
                m.Obj = RewriteExpr(m.Obj, fn);
                for (int i = 0; i < m.Args.Count; i++) m.Args[i] = RewriteExpr(m.Args[i], fn);
                break;
            case Paren p:
                p.Expr = RewriteExpr(p.Expr, fn);
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var f = t.Fields[i];
                    t.Fields[i] = new TableField(
                        f.Kind,
                        f.Kind == "expr" && f.Key is not null ? RewriteExpr((Expr)f.Key, fn) : f.Key,
                        RewriteExpr((Expr)f.Value, fn));
                }
                break;
            case Function f:
                RewriteBlock(f.Body, fn);
                break;
            case ClosureExpr ce:
                if (ce.Func is not null) RewriteBlock(ce.Func.Body, fn);
                break;
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = RewriteExpr(ie.Conds[i], fn);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = RewriteExpr(ie.Values[i], fn);
                if (ie.Orelse is not null) ie.Orelse = RewriteExpr(ie.Orelse, fn);
                break;
        }
        var r = fn(e);
        return r is null ? e : (Expr)r;
    }

    public static void RewriteBlock(List<Stat> stats, Func<Node, Node?> fn)
    {
        for (int i = 0; i < stats.Count; i++) RewriteStat(stats[i], fn);
    }

    public static void RewriteStat(Stat s, Func<Node, Node?> fn)
    {
        switch (s)
        {
            case MultiAssign ma:
                ma.Expr = RewriteExpr(ma.Expr, fn);
                break;
            case SetListMulti sm:
                sm.Table = RewriteExpr(sm.Table, fn);
                sm.Index = RewriteExpr(sm.Index, fn);
                sm.Expr = RewriteExpr(sm.Expr, fn);
                break;
            case Close:
                break;
            case Local l:
                for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = RewriteExpr(l.Exprs[i], fn);
                break;
            case Assign a:
                for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = RewriteExpr(a.Exprs[i], fn);
                for (int i = 0; i < a.Targets.Count; i++) a.Targets[i] = RewriteExpr(a.Targets[i], fn);
                break;
            case CompoundAssign ca:
                ca.Expr = RewriteExpr(ca.Expr, fn);
                ca.Target = RewriteExpr(ca.Target, fn);
                break;
            case CallStat cs:
                cs.Call = (Call)RewriteExpr(cs.Call, fn);
                break;
            case Do d:
                RewriteBlock(d.Body, fn);
                break;
            case While w:
                w.Cond = RewriteExpr(w.Cond, fn);
                RewriteBlock(w.Body, fn);
                break;
            case Repeat r:
                RewriteBlock(r.Body, fn);
                r.Cond = RewriteExpr(r.Cond, fn);
                break;
            case If nif:
                for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = RewriteExpr(nif.Tests[i], fn);
                for (int i = 0; i < nif.Blocks.Count; i++) RewriteBlock(nif.Blocks[i], fn);
                if (nif.Orelse is not null) RewriteBlock(nif.Orelse, fn);
                break;
            case NumFor nf:
                nf.Start = RewriteExpr(nf.Start, fn);
                nf.Stop = RewriteExpr(nf.Stop, fn);
                if (nf.Step is not null) nf.Step = RewriteExpr(nf.Step, fn);
                RewriteBlock(nf.Body, fn);
                break;
            case GenFor gf:
                for (int i = 0; i < gf.Exprs.Count; i++) gf.Exprs[i] = RewriteExpr(gf.Exprs[i], fn);
                RewriteBlock(gf.Body, fn);
                break;
            case FunctionStat fs:
                fs.Target = RewriteExpr(fs.Target, fn);
                RewriteBlock(fs.Func.Body, fn);
                break;
            case LocalFunction lf:
                RewriteBlock(lf.Func.Body, fn);
                break;
            case Return ret:
                for (int i = 0; i < ret.Exprs.Count; i++) ret.Exprs[i] = RewriteExpr(ret.Exprs[i], fn);
                break;
        }
    }

    public static Expr ConstNode(object? v)
    {
        if (v is null) return new Nil();
        if (v is bool b) return b ? new TrueE() : new FalseE();
        if (v is string s) return new Ast.String(s);
        if (IsNumeric(v)) return new Number(v);
        throw new ArgumentException("ConstNode: unsupported type", nameof(v));
    }

    private static bool IsNumeric(object v) =>
        v is long or int or short or byte or sbyte or ushort or uint or ulong
        or double or float or decimal or System.Numerics.BigInteger;

    public static Node FreshCopy(Node n)
    {
        switch (n)
        {
            case Nil: return new Nil();
            case TrueE: return new TrueE();
            case FalseE: return new FalseE();
            case Vararg: return new Vararg();
            case Number num: return new Number(num.Value);
            case Ast.String str: return new Ast.String(str.Value);
            case Name nm: return new Name(nm.Text, nm.Var);
            case BinOp bo: return new BinOp(bo.Op, (Expr)FreshCopy(bo.Left), (Expr)FreshCopy(bo.Right));
            case UnOp uo: return new UnOp(uo.Op, (Expr)FreshCopy(uo.Operand));
            case Index ix: return new Index((Expr)FreshCopy(ix.Obj), (Expr)FreshCopy(ix.Key));
            case Call c:
            {
                var args = new List<Expr>(c.Args.Count);
                for (int i = 0; i < c.Args.Count; i++) args.Add((Expr)FreshCopy(c.Args[i]));
                return new Call((Expr)FreshCopy(c.Func), args);
            }
            case Method m:
            {
                var args = new List<Expr>(m.Args.Count);
                for (int i = 0; i < m.Args.Count; i++) args.Add((Expr)FreshCopy(m.Args[i]));
                return new Method((Expr)FreshCopy(m.Obj), m.Name, args);
            }
            case Paren p: return new Paren((Expr)FreshCopy(p.Expr));
            case IfExpr ie:
            {
                var conds = new List<Expr>(ie.Conds.Count);
                for (int i = 0; i < ie.Conds.Count; i++) conds.Add((Expr)FreshCopy(ie.Conds[i]));
                var vals = new List<Expr>(ie.Values.Count);
                for (int i = 0; i < ie.Values.Count; i++) vals.Add((Expr)FreshCopy(ie.Values[i]));
                return new IfExpr(conds, vals, ie.Orelse is null ? null! : (Expr)FreshCopy(ie.Orelse));
            }
            case Function f: return new Function(new List<string>(f.Params), f.IsVararg, CopyBlock(f.Body), f.Name, new List<Var>(f.PVars));
            case Table t:
            {
                var fields = new List<TableField>(t.Fields.Count);
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var fd = t.Fields[i];
                    fields.Add(new TableField(fd.Kind,
                        fd.Key is null ? null : (Expr)FreshCopy(fd.Key),
                        (Expr)FreshCopy(fd.Value)));
                }
                return new Table(fields);
            }
            case Local l:
                return new Local(new List<string>(l.Names), CopyExprs(l.Exprs),
                    l.Attribs is null ? null! : new List<string?>(l.Attribs), new List<Var>(l.Vars));
            case Assign a:
                return new Assign(CopyExprs(a.Targets), CopyExprs(a.Exprs));
            case CompoundAssign ca:
                return new CompoundAssign(ca.Op, (Expr)FreshCopy(ca.Target), (Expr)FreshCopy(ca.Expr));
            case CallStat cs: return new CallStat((Call)FreshCopy(cs.Call));
            case Do d: return new Do(CopyBlock(d.Body));
            case While w: return new While((Expr)FreshCopy(w.Cond), CopyBlock(w.Body));
            case Repeat r: return new Repeat(CopyBlock(r.Body), (Expr)FreshCopy(r.Cond));
            case If nif:
            {
                var tests = new List<Expr>(nif.Tests.Count);
                for (int i = 0; i < nif.Tests.Count; i++) tests.Add((Expr)FreshCopy(nif.Tests[i]));
                var blocks = new List<List<Stat>>(nif.Blocks.Count);
                for (int i = 0; i < nif.Blocks.Count; i++) blocks.Add(CopyBlock(nif.Blocks[i]));
                return new If(tests, blocks, nif.Orelse is null ? null : CopyBlock(nif.Orelse));
            }
            case NumFor nf:
                return new NumFor(nf.VarName, (Expr)FreshCopy(nf.Start), (Expr)FreshCopy(nf.Stop),
                    nf.Step is null ? null : (Expr)FreshCopy(nf.Step), CopyBlock(nf.Body), new List<Var>(nf.Vars));
            case GenFor gf:
                return new GenFor(new List<string>(gf.Names), CopyExprs(gf.Exprs), CopyBlock(gf.Body), new List<Var>(gf.Vars));
            case FunctionStat fs:
                return new FunctionStat((Expr)FreshCopy(fs.Target), (Function)FreshCopy(fs.Func), fs.IsMethod);
            case LocalFunction lf:
                return new LocalFunction(lf.Name, (Function)FreshCopy(lf.Func), new List<Var>(lf.Vars));
            case Return ret: return new Return(CopyExprs(ret.Exprs));
            case Break: return new Break();
            case Continue: return new Continue();
            case Goto g: return new Goto(g.Label);
            case Label lab: return new Label(lab.Text);
            case Comment cm: return new Comment(cm.Text);
            case MultiRef mr: return new MultiRef(mr.Var);
            case SelectN sn: return new SelectN(sn.Var, sn.Index);
            case ClosureExpr ce:
            {
                var upvals = new List<Expr>(ce.Upvals.Count);
                for (int i = 0; i < ce.Upvals.Count; i++) upvals.Add((Expr)FreshCopy(ce.Upvals[i]));
                return new ClosureExpr(ce.Proto, upvals, ce.Func is null ? null : (Function)FreshCopy(ce.Func));
            }
            case MultiAssign ma: return new MultiAssign(ma.Var, (Expr)FreshCopy(ma.Expr));
            case SetListMulti sl:
                return new SetListMulti((Expr)FreshCopy(sl.Table), (Expr)FreshCopy(sl.Index), (Expr)FreshCopy(sl.Expr));
            case Close cl: return new Close(cl.Var);
            default: throw new ArgumentException("FreshCopy: type inconnu", nameof(n));
        }
    }

    private static List<Expr> CopyExprs(List<Expr> src)
    {
        var result = new List<Expr>(src.Count);
        for (int i = 0; i < src.Count; i++) result.Add((Expr)FreshCopy(src[i]));
        return result;
    }

    private static List<Stat> CopyBlock(List<Stat> src)
    {
        var result = new List<Stat>(src.Count);
        for (int i = 0; i < src.Count; i++) result.Add((Stat)FreshCopy(src[i]));
        return result;
    }
}
