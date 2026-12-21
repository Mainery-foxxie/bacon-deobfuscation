#nullable enable
using System.Numerics;

namespace MoonVeil.Core.Ast;

public static partial class AstOps
{
    public static string VName(string name, Var? v) => v is not null ? v.Name : name;

    public static string VName(Expr e) => e is Name n ? VName(n.Text, n.Var) : throw new ArgumentException("not a name", nameof(e));

    public static Expr Unparen(Expr e)
    {
        while (e is Paren p) e = p.Expr;
        return e;
    }

    public static bool IsName(Expr e, Var? v = null)
    {
        e = Unparen(e);
        return e is Name n && (v is null || ReferenceEquals(n.Var, v));
    }

    public static double? NumVal(Expr e)
    {
        switch (e)
        {
            case Number n:
                return ToDouble(n.Value);
            case Paren p:
                return NumVal(p.Expr);
            case UnOp u when u.Op == "-":
            {
                double? v = NumVal(u.Operand);
                return v.HasValue ? -v.Value : null;
            }
            default:
                return null;
        }
    }

    private static double? ToDouble(object v) => v switch
    {
        double d => d,
        float f => f,
        long l => l,
        int i => i,
        short s => s,
        byte b => b,
        sbyte s => s,
        ushort u => u,
        uint u => u,
        ulong u => u,
        decimal d => (double)d,
        BigInteger b => (double)b,
        bool b => b ? 1.0 : 0.0,
        _ => null,
    };

    public static List<Expr> ChildrenExprs(Expr e)
    {
        var r = new List<Expr>();
        switch (e)
        {
            case Ast.Index ix:
                r.Add(ix.Obj);
                r.Add(ix.Key);
                break;
            case Call c:
                r.Add(c.Func);
                AddAll(r, c.Args);
                break;
            case Method m:
                r.Add(m.Obj);
                AddAll(r, m.Args);
                break;
            case BinOp b:
                r.Add(b.Left);
                r.Add(b.Right);
                break;
            case UnOp u:
                r.Add(u.Operand);
                break;
            case Paren p:
                r.Add(p.Expr);
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var f = t.Fields[i];
                    if (f.Kind == "expr" && f.Key is Expr k) r.Add(k);
                    r.Add((Expr)f.Value);
                }
                break;
            case IfExpr ie:
                AddAll(r, ie.Conds);
                AddAll(r, ie.Values);
                if (ie.Orelse is not null) r.Add(ie.Orelse);
                break;
        }
        return r;
    }

    public static Expr WalkExpr(Expr e, Func<Expr, Expr?> fn)
    {
        switch (e)
        {
            case Ast.Index ix:
                ix.Obj = WalkExpr(ix.Obj, fn);
                ix.Key = WalkExpr(ix.Key, fn);
                break;
            case Call c:
                c.Func = WalkExpr(c.Func, fn);
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = WalkExpr(c.Args[i], fn);
                break;
            case Method m:
                m.Obj = WalkExpr(m.Obj, fn);
                for (int i = 0; i < m.Args.Count; i++) m.Args[i] = WalkExpr(m.Args[i], fn);
                break;
            case BinOp b:
                b.Left = WalkExpr(b.Left, fn);
                b.Right = WalkExpr(b.Right, fn);
                break;
            case UnOp u:
                u.Operand = WalkExpr(u.Operand, fn);
                break;
            case Paren p:
                p.Expr = WalkExpr(p.Expr, fn);
                break;
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = WalkExpr(ie.Conds[i], fn);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = WalkExpr(ie.Values[i], fn);
                if (ie.Orelse is not null) ie.Orelse = WalkExpr(ie.Orelse, fn);
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var f = t.Fields[i];
                    t.Fields[i] = new TableField(f.Kind,
                        f.Kind == "expr" && f.Key is Expr k ? WalkExpr(k, fn) : f.Key,
                        WalkExpr((Expr)f.Value, fn));
                }
                break;
        }
        return fn(e) ?? e;
    }

    public static List<Expr> StatExprs(Stat st)
    {
        var r = new List<Expr>();
        switch (st)
        {
            case Local l:
                AddAll(r, l.Exprs);
                break;
            case Assign a:
                AddAll(r, a.Targets);
                AddAll(r, a.Exprs);
                break;
            case CallStat cs:
                r.Add(cs.Call);
                break;
            case If nif:
                AddAll(r, nif.Tests);
                break;
            case Return ret:
                AddAll(r, ret.Exprs);
                break;
            case CompoundAssign ca:
                r.Add(ca.Target);
                r.Add(ca.Expr);
                break;
            case While w:
                r.Add(w.Cond);
                break;
            case Repeat rp:
                r.Add(rp.Cond);
                break;
            case NumFor nf:
                r.Add(nf.Start);
                r.Add(nf.Stop);
                if (nf.Step is not null) r.Add(nf.Step);
                break;
            case GenFor gf:
                AddAll(r, gf.Exprs);
                break;
            case LocalFunction lf:
                r.Add(lf.Func);
                break;
            case FunctionStat fs:
                r.Add(fs.Target);
                r.Add(fs.Func);
                break;
            case MultiAssign ma:
                r.Add(ma.Expr);
                break;
            case SetListMulti sl:
                r.Add(sl.Table);
                r.Add(sl.Index);
                r.Add(sl.Expr);
                break;
        }
        return r;
    }

    public static List<List<Stat>> SubBlocks(Stat st)
    {
        var r = new List<List<Stat>>();
        switch (st)
        {
            case Do d:
                r.Add(d.Body);
                break;
            case While w:
                r.Add(w.Body);
                break;
            case Repeat rp:
                r.Add(rp.Body);
                break;
            case NumFor nf:
                r.Add(nf.Body);
                break;
            case GenFor gf:
                r.Add(gf.Body);
                break;
            case If nif:
                for (int i = 0; i < nif.Blocks.Count; i++) r.Add(nif.Blocks[i]);
                if (nif.Orelse is not null) r.Add(nif.Orelse);
                break;
        }
        return r;
    }

    public static IEnumerable<Node> IterNodes(IEnumerable<Stat> stats)
    {
        var stack = new Stack<object>();
        var first = new List<Stat>(stats);
        for (int i = first.Count - 1; i >= 0; i--)
            if (first[i] is not null) stack.Push(first[i]);
        while (stack.Count > 0)
        {
            object x = stack.Pop();
            if (x is List<Stat> body)
            {
                for (int i = body.Count - 1; i >= 0; i--)
                    if (body[i] is not null) stack.Push(body[i]);
                continue;
            }
            if (x is Stat st)
            {
                var blocks = SubBlocks(st);
                for (int i = 0; i < blocks.Count; i++) stack.Push(blocks[i]);
                var exprs = StatExprs(st);
                for (int i = exprs.Count - 1; i >= 0; i--) stack.Push(exprs[i]);
                continue;
            }
            var node = (Node)x;
            yield return node;
            if (node is Function f) stack.Push(f.Body);
            else if (!IsLeaf(node))
            {
                var kids = ChildrenExprs((Expr)node);
                for (int i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
            }
        }
    }

    private static bool IsLeaf(Node n) => n is Nil or TrueE or FalseE or Number or Ast.String or Vararg or Name
        or Function or MultiRef or SelectN or ClosureExpr;

    private static void AddAll(List<Expr> dst, IEnumerable<Expr>? src)
    {
        if (src is null) return;
        foreach (var e in src) if (e is not null) dst.Add(e);
    }

    public static Node Clone(Node n)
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
            case BinOp bo: return new BinOp(bo.Op, (Expr)Clone(bo.Left), (Expr)Clone(bo.Right));
            case UnOp uo: return new UnOp(uo.Op, (Expr)Clone(uo.Operand));
            case Ast.Index ix: return new Ast.Index((Expr)Clone(ix.Obj), (Expr)Clone(ix.Key));
            case Paren p: return new Paren((Expr)Clone(p.Expr));
            case Call c:
            {
                var args = new List<Expr>(c.Args.Count);
                for (int i = 0; i < c.Args.Count; i++) args.Add((Expr)Clone(c.Args[i]));
                return new Call((Expr)Clone(c.Func), args);
            }
            case Method m:
            {
                var args = new List<Expr>(m.Args.Count);
                for (int i = 0; i < m.Args.Count; i++) args.Add((Expr)Clone(m.Args[i]));
                return new Method((Expr)Clone(m.Obj), m.Name, args);
            }
            case IfExpr ie:
            {
                var conds = new List<Expr>(ie.Conds.Count);
                for (int i = 0; i < ie.Conds.Count; i++) conds.Add((Expr)Clone(ie.Conds[i]));
                var vals = new List<Expr>(ie.Values.Count);
                for (int i = 0; i < ie.Values.Count; i++) vals.Add((Expr)Clone(ie.Values[i]));
                return new IfExpr(conds, vals, ie.Orelse is null ? null! : (Expr)Clone(ie.Orelse));
            }
            case Function f:
                return new Function(new List<string>(f.Params), f.IsVararg, CopyStats(f.Body), f.Name,
                    new List<Var>(f.PVars));
            case Table t:
            {
                var fields = new List<TableField>(t.Fields.Count);
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var fd = t.Fields[i];
                    fields.Add(new TableField(fd.Kind, fd.Key is null ? null : (Expr)Clone(fd.Key),
                        (Expr)Clone(fd.Value)));
                }
                return new Table(fields);
            }
            case Local l:
                return new Local(new List<string>(l.Names), CopyExprList(l.Exprs),
                    l.Attribs is null ? null! : new List<string?>(l.Attribs), new List<Var>(l.Vars));
            case Assign a:
                return new Assign(CopyExprList(a.Targets), CopyExprList(a.Exprs));
            case CompoundAssign ca:
                return new CompoundAssign(ca.Op, (Expr)Clone(ca.Target), (Expr)Clone(ca.Expr));
            case CallStat cs: return new CallStat((Call)Clone(cs.Call));
            case Do d: return new Do(CopyStats(d.Body));
            case While w: return new While((Expr)Clone(w.Cond), CopyStats(w.Body));
            case Repeat rp: return new Repeat(CopyStats(rp.Body), (Expr)Clone(rp.Cond));
            case If nif:
            {
                var tests = new List<Expr>(nif.Tests.Count);
                for (int i = 0; i < nif.Tests.Count; i++) tests.Add((Expr)Clone(nif.Tests[i]));
                var blocks = new List<List<Stat>>(nif.Blocks.Count);
                for (int i = 0; i < nif.Blocks.Count; i++) blocks.Add(CopyStats(nif.Blocks[i]));
                return new If(tests, blocks, nif.Orelse is null ? null : CopyStats(nif.Orelse));
            }
            case NumFor nf:
                return new NumFor(nf.VarName, (Expr)Clone(nf.Start), (Expr)Clone(nf.Stop),
                    nf.Step is null ? null : (Expr)Clone(nf.Step), CopyStats(nf.Body), new List<Var>(nf.Vars));
            case GenFor gf:
                return new GenFor(new List<string>(gf.Names), CopyExprList(gf.Exprs), CopyStats(gf.Body),
                    new List<Var>(gf.Vars));
            case FunctionStat fs:
                return new FunctionStat((Expr)Clone(fs.Target), (Function)Clone(fs.Func), fs.IsMethod);
            case LocalFunction lf:
                return new LocalFunction(lf.Name, (Function)Clone(lf.Func), new List<Var>(lf.Vars));
            case Return ret: return new Return(CopyExprList(ret.Exprs));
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
                for (int i = 0; i < ce.Upvals.Count; i++) upvals.Add((Expr)Clone(ce.Upvals[i]));
                return new ClosureExpr(ce.Proto, upvals, ce.Func is null ? null : (Function)Clone(ce.Func));
            }
            case MultiAssign ma: return new MultiAssign(ma.Var, (Expr)Clone(ma.Expr));
            case SetListMulti sl:
                return new SetListMulti((Expr)Clone(sl.Table), (Expr)Clone(sl.Index), (Expr)Clone(sl.Expr));
            case Close cl: return new Close(cl.Var);
            default: throw new ArgumentException("Clone: unknown node " + n.GetType().Name, nameof(n));
        }
    }

    private static List<Expr> CopyExprList(List<Expr> src)
    {
        var r = new List<Expr>(src.Count);
        for (int i = 0; i < src.Count; i++) r.Add((Expr)Clone(src[i]));
        return r;
    }

    private static List<Stat> CopyStats(List<Stat> src)
    {
        var r = new List<Stat>(src.Count);
        for (int i = 0; i < src.Count; i++) r.Add((Stat)Clone(src[i]));
        return r;
    }
}
