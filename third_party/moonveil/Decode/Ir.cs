#nullable enable
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Decode;

public sealed class VarInfo
{
    public int Reg = -1;
    public object? Owner;
    public bool Param;
    public bool Captured;
}

public static class VarMeta
{
    public static VarInfo Info(Var v)
    {
        if (v.Info is VarInfo i) return i;
        var n = new VarInfo();
        v.Info = n;
        return n;
    }

    public static Var New(string name, string kind, object? owner)
    {
        Var v = new(name, kind);
        Info(v).Owner = owner;
        return v;
    }

    public static Name Mk(Var v) => new(v.Name, v);

    public static bool Tracked(Var? v, object? owner)
    {
        if (v is null || (v.Kind != "reg" && v.Kind != "web")) return false;
        if (owner is null) return true;
        return v.Info is VarInfo i && ReferenceEquals(i.Owner, owner);
    }
}

public sealed class ForNumPrep : Stat
{
    public int Base;
    public Expr Start;
    public Expr Stop;
    public Expr Step;
    public ForNumPrep(int b, Expr start, Expr stop, Expr step) { Base = b; Start = start; Stop = stop; Step = step; }
    public override NodeKind Kind => NodeKind.Comment;
    public override IEnumerable<Node> Children() { yield return Start; yield return Stop; yield return Step; }
}

public sealed class ForInPrep : Stat
{
    public int Base;
    public List<Expr> Exprs;
    public ForInPrep(int b, List<Expr> exprs) { Base = b; Exprs = exprs; }
    public override NodeKind Kind => NodeKind.Comment;
    public override IEnumerable<Node> Children() { foreach (Expr e in Exprs) yield return e; }
}

public sealed class Close : Stat
{
    public int Base;
    public Close(int b) { Base = b; }
    public override NodeKind Kind => NodeKind.Close;
    public override IEnumerable<Node> Children() { yield break; }
}

public sealed class MultiAssign : Stat
{
    public List<Expr> Targets;
    public Expr Expr;
    public MultiAssign(List<Expr> targets, Expr expr) { Targets = targets; Expr = expr; }
    public override NodeKind Kind => NodeKind.MultiAssign;
    public override IEnumerable<Node> Children() { foreach (Expr e in Targets) yield return e; yield return Expr; }
}

public sealed class SetList : Stat
{
    public Expr Table;
    public int Index;
    public List<Expr> Values;
    public SetList(Expr table, int index, List<Expr> values) { Table = table; Index = index; Values = values; }
    public override NodeKind Kind => NodeKind.SetListMulti;
    public override IEnumerable<Node> Children() { yield return Table; foreach (Expr e in Values) yield return e; }
}

public sealed class Cap
{
    public string Kind;
    public object Node;
    public Cap(string kind, object node) { Kind = kind; Node = node; }
}

public sealed class Closure : Expr
{
    public object Proto;
    public List<Cap> Captures;
    public Function? Func;
    public Closure(object proto, List<Cap> captures) { Proto = proto; Captures = captures; }
    public override NodeKind Kind => NodeKind.ClosureExpr;
    public override IEnumerable<Node> Children() { yield break; }
}

public sealed class LoopVars : Stat
{
    public string LoopKind;
    public int Base;
    public List<Name> Names;
    public List<Var> Vars => Names.Select(n => n.Var!).ToList();
    public LoopVars(string kind, int b, List<Name> names) { LoopKind = kind; Base = b; Names = names; }
    public override NodeKind Kind => NodeKind.Comment;
    public override IEnumerable<Node> Children() { yield break; }
}

public static class IrClone
{
    public static Node Clone(Node n)
    {
        switch (n)
        {
            case ForNumPrep fp:
                return new ForNumPrep(fp.Base, CloneExpr(fp.Start), CloneExpr(fp.Stop), CloneExpr(fp.Step));
            case ForInPrep fp:
                return new ForInPrep(fp.Base, CloneExprs(fp.Exprs));
            case Close cl:
                return new Close(cl.Base);
            case MultiAssign ma:
                return new MultiAssign(CloneExprs(ma.Targets), CloneExpr(ma.Expr));
            case SetList sl:
                return new SetList(CloneExpr(sl.Table), sl.Index, CloneExprs(sl.Values));
            case Closure cl:
            {
                List<Cap> caps = new();
                foreach (Cap cap in cl.Captures)
                {
                    object x = cap.Node is Name nm ? new Name(nm.Text, nm.Var) : cap.Node;
                    caps.Add(new Cap(cap.Kind, x));
                }
                return new Closure(cl.Proto, caps) { Func = cl.Func is null ? null : (Function)Clone(cl.Func) };
            }
            case LoopVars lv:
                return new LoopVars(lv.LoopKind, lv.Base, lv.Names.Select(x => (Name)Clone(x)).ToList());
            case BinOp b:
                return new BinOp(b.Op, CloneExpr(b.Left), CloneExpr(b.Right));
            case UnOp u:
                return new UnOp(u.Op, CloneExpr(u.Operand));
            case Index ix:
                return new Index(CloneExpr(ix.Obj), CloneExpr(ix.Key));
            case Call c:
                return new Call(CloneExpr(c.Func), CloneExprs(c.Args));
            case Method m:
                return new Method(CloneExpr(m.Obj), m.Name, CloneExprs(m.Args));
            case Paren p:
                return new Paren(CloneExpr(p.Expr));
            case IfExpr ie:
                return new IfExpr(CloneExprs(ie.Conds), CloneExprs(ie.Values), ie.Orelse is null ? null! : CloneExpr(ie.Orelse));
            case Table t:
            {
                List<TableField> fields = new();
                foreach (TableField f in t.Fields)
                    fields.Add(new TableField(f.Kind, f.Key is Expr k ? CloneExpr(k) : null, CloneExpr((Expr)f.Value)));
                return new Table(fields);
            }
            case Function f:
                return new Function(new List<string>(f.Params), f.IsVararg, CloneStats(f.Body), f.Name, new List<Var>(f.PVars));
            case Assign a:
                return new Assign(CloneExprs(a.Targets), CloneExprs(a.Exprs));
            case Local l:
                return new Local(new List<string>(l.Names), CloneExprs(l.Exprs),
                    l.Attribs is null ? null! : new List<string?>(l.Attribs), new List<Var>(l.Vars));
            case CompoundAssign ca:
                return new CompoundAssign(ca.Op, CloneExpr(ca.Target), CloneExpr(ca.Expr));
            case CallStat cs:
                return new CallStat((Call)Clone(cs.Call));
            case Do d:
                return new Do(CloneStats(d.Body));
            case While w:
                return new While(CloneExpr(w.Cond), CloneStats(w.Body));
            case Repeat rp:
                return new Repeat(CloneStats(rp.Body), CloneExpr(rp.Cond));
            case If nif:
            {
                List<Expr> tests = CloneExprs(nif.Tests);
                List<List<Stat>> blocks = new();
                foreach (List<Stat> b in nif.Blocks) blocks.Add(CloneStats(b));
                return new If(tests, blocks, nif.Orelse is null ? null : CloneStats(nif.Orelse));
            }
            case NumFor nf:
                return new NumFor(nf.VarName, CloneExpr(nf.Start), CloneExpr(nf.Stop),
                    nf.Step is null ? null : CloneExpr(nf.Step), CloneStats(nf.Body), new List<Var>(nf.Vars));
            case GenFor gf:
                return new GenFor(new List<string>(gf.Names), CloneExprs(gf.Exprs), CloneStats(gf.Body), new List<Var>(gf.Vars));
            case FunctionStat fs:
                return new FunctionStat(CloneExpr(fs.Target), (Function)Clone(fs.Func), fs.IsMethod);
            case LocalFunction lf:
                return new LocalFunction(lf.Name, (Function)Clone(lf.Func), new List<Var>(lf.Vars));
            case Return ret:
                return new Return(CloneExprs(ret.Exprs));
            case Name nm:
                return new Name(nm.Text, nm.Var);
            case Number num:
                return new Number(num.Value);
            case String str:
                return new String(str.Value);
            default:
                return AstOps.Clone(n);
        }
    }

    public static Expr CloneExpr(Expr e) => (Expr)Clone(e);

    public static List<Expr> CloneExprs(IReadOnlyList<Expr> src)
    {
        List<Expr> r = new(src.Count);
        for (int i = 0; i < src.Count; i++) r.Add(CloneExpr(src[i]));
        return r;
    }

    public static List<Stat> CloneStats(IReadOnlyList<Stat> src)
    {
        List<Stat> r = new(src.Count);
        for (int i = 0; i < src.Count; i++) r.Add((Stat)Clone(src[i]));
        return r;
    }
}

public sealed class RefComparer<T> : IEqualityComparer<T> where T : class
{
    public static readonly RefComparer<T> Instance = new();
    public bool Equals(T? a, T? b) => ReferenceEquals(a, b);
    public int GetHashCode(T o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
}
