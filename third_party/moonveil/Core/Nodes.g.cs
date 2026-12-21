#nullable enable
using System.Collections.Generic;

namespace MoonVeil.Core.Ast;

public sealed class Nil : Expr
{
    public override NodeKind Kind => NodeKind.Nil;
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class TrueE : Expr
{
    public override NodeKind Kind => NodeKind.TrueE;
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class FalseE : Expr
{
    public override NodeKind Kind => NodeKind.FalseE;
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Number : Expr
{
    public object Value { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Number;
    public Number(object value)
    {
        Value = value;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class String : Expr
{
    public string Value { get; set; } = default!;
    public override NodeKind Kind => NodeKind.String;
    public String(string value)
    {
        Value = value;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Vararg : Expr
{
    public override NodeKind Kind => NodeKind.Vararg;
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Function : Expr
{
    public List<string> Params { get; set; } = new();
    public bool IsVararg { get; set; } = default!;
    public List<Stat> Body { get; set; } = new();
    public string? Name { get; set; } = null;
    public List<Var> PVars { get; set; } = new();
    public override NodeKind Kind => NodeKind.Function;
    public Function(List<string> @params, bool isVararg, List<Stat> body, string? name, List<Var> pVars)
    {
        Params = @params;
        IsVararg = isVararg;
        Body = body;
        Name = name;
        PVars = pVars;
    }
    public override IEnumerable<Node> Children()
    {
        if (Body is not null)
            foreach (var n in Body) if (n is not null) yield return n;
    }
}

public sealed class Table : Expr
{
    public List<TableField> Fields { get; set; } = new();
    public override NodeKind Kind => NodeKind.Table;
    public Table(List<TableField> fields)
    {
        Fields = fields;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class BinOp : Expr
{
    public string Op { get; set; } = default!;
    public Expr Left { get; set; } = default!;
    public Expr Right { get; set; } = default!;
    public override NodeKind Kind => NodeKind.BinOp;
    public BinOp(string op, Expr left, Expr right)
    {
        Op = op;
        Left = left;
        Right = right;
    }
    public override IEnumerable<Node> Children()
    {
        if (Left is not null) yield return Left;
        if (Right is not null) yield return Right;
    }
}

public sealed class UnOp : Expr
{
    public string Op { get; set; } = default!;
    public Expr Operand { get; set; } = default!;
    public override NodeKind Kind => NodeKind.UnOp;
    public UnOp(string op, Expr operand)
    {
        Op = op;
        Operand = operand;
    }
    public override IEnumerable<Node> Children()
    {
        if (Operand is not null) yield return Operand;
    }
}

public sealed class Name : Expr
{
    public string Text { get; set; } = default!;
    public Var? Var { get; set; } = null;
    public override NodeKind Kind => NodeKind.Name;
    public Name(string text, Var? @var)
    {
        Text = text;
        Var = @var;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Index : Expr
{
    public Expr Obj { get; set; } = default!;
    public Expr Key { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Index;
    public Index(Expr obj, Expr key)
    {
        Obj = obj;
        Key = key;
    }
    public override IEnumerable<Node> Children()
    {
        if (Obj is not null) yield return Obj;
        if (Key is not null) yield return Key;
    }
}

public sealed class Call : Expr
{
    public Expr Func { get; set; } = default!;
    public List<Expr> Args { get; set; } = new();
    public override NodeKind Kind => NodeKind.Call;
    public Call(Expr func, List<Expr> args)
    {
        Func = func;
        Args = args;
    }
    public override IEnumerable<Node> Children()
    {
        if (Func is not null) yield return Func;
        if (Args is not null)
            foreach (var n in Args) if (n is not null) yield return n;
    }
}

public sealed class Method : Expr
{
    public Expr Obj { get; set; } = default!;
    public string Name { get; set; } = default!;
    public List<Expr> Args { get; set; } = new();
    public override NodeKind Kind => NodeKind.Method;
    public Method(Expr obj, string name, List<Expr> args)
    {
        Obj = obj;
        Name = name;
        Args = args;
    }
    public override IEnumerable<Node> Children()
    {
        if (Obj is not null) yield return Obj;
        if (Args is not null)
            foreach (var n in Args) if (n is not null) yield return n;
    }
}

public sealed class Paren : Expr
{
    public Expr Expr { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Paren;
    public Paren(Expr expr)
    {
        Expr = expr;
    }
    public override IEnumerable<Node> Children()
    {
        if (Expr is not null) yield return Expr;
    }
}

public sealed class IfExpr : Expr
{
    public List<Expr> Conds { get; set; } = new();
    public List<Expr> Values { get; set; } = new();
    public Expr Orelse { get; set; } = default!;
    public override NodeKind Kind => NodeKind.IfExpr;
    public IfExpr(List<Expr> conds, List<Expr> values, Expr orelse)
    {
        Conds = conds;
        Values = values;
        Orelse = orelse;
    }
    public override IEnumerable<Node> Children()
    {
        if (Conds is not null)
            foreach (var n in Conds) if (n is not null) yield return n;
        if (Values is not null)
            foreach (var n in Values) if (n is not null) yield return n;
        if (Orelse is not null) yield return Orelse;
    }
}

public sealed class Local : Stat
{
    public List<string> Names { get; set; } = new();
    public List<Expr> Exprs { get; set; } = new();
    public List<string?> Attribs { get; set; } = new();
    public List<Var> Vars { get; set; } = new();
    public override NodeKind Kind => NodeKind.Local;
    public Local(List<string> names, List<Expr> exprs, List<string?> attribs, List<Var> vars)
    {
        Names = names;
        Exprs = exprs;
        Attribs = attribs;
        Vars = vars;
    }
    public override IEnumerable<Node> Children()
    {
        if (Exprs is not null)
            foreach (var n in Exprs) if (n is not null) yield return n;
    }
}

public sealed class Assign : Stat
{
    public List<Expr> Targets { get; set; } = new();
    public List<Expr> Exprs { get; set; } = new();
    public override NodeKind Kind => NodeKind.Assign;
    public Assign(List<Expr> targets, List<Expr> exprs)
    {
        Targets = targets;
        Exprs = exprs;
    }
    public override IEnumerable<Node> Children()
    {
        if (Targets is not null)
            foreach (var n in Targets) if (n is not null) yield return n;
        if (Exprs is not null)
            foreach (var n in Exprs) if (n is not null) yield return n;
    }
}

public sealed class CompoundAssign : Stat
{
    public string Op { get; set; } = default!;
    public Expr Target { get; set; } = default!;
    public Expr Expr { get; set; } = default!;
    public override NodeKind Kind => NodeKind.CompoundAssign;
    public CompoundAssign(string op, Expr target, Expr expr)
    {
        Op = op;
        Target = target;
        Expr = expr;
    }
    public override IEnumerable<Node> Children()
    {
        if (Target is not null) yield return Target;
        if (Expr is not null) yield return Expr;
    }
}

public sealed class CallStat : Stat
{
    public Call Call { get; set; } = default!;
    public override NodeKind Kind => NodeKind.CallStat;
    public CallStat(Call call)
    {
        Call = call;
    }
    public override IEnumerable<Node> Children()
    {
        if (Call is not null) yield return Call;
    }
}

public sealed class Do : Stat
{
    public List<Stat> Body { get; set; } = new();
    public override NodeKind Kind => NodeKind.Do;
    public Do(List<Stat> body)
    {
        Body = body;
    }
    public override IEnumerable<Node> Children()
    {
        if (Body is not null)
            foreach (var n in Body) if (n is not null) yield return n;
    }
}

public sealed class While : Stat
{
    public Expr Cond { get; set; } = default!;
    public List<Stat> Body { get; set; } = new();
    public override NodeKind Kind => NodeKind.While;
    public While(Expr cond, List<Stat> body)
    {
        Cond = cond;
        Body = body;
    }
    public override IEnumerable<Node> Children()
    {
        if (Cond is not null) yield return Cond;
        if (Body is not null)
            foreach (var n in Body) if (n is not null) yield return n;
    }
}

public sealed class Repeat : Stat
{
    public List<Stat> Body { get; set; } = new();
    public Expr Cond { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Repeat;
    public Repeat(List<Stat> body, Expr cond)
    {
        Body = body;
        Cond = cond;
    }
    public override IEnumerable<Node> Children()
    {
        if (Body is not null)
            foreach (var n in Body) if (n is not null) yield return n;
        if (Cond is not null) yield return Cond;
    }
}

public sealed class If : Stat
{
    public List<Expr> Tests { get; set; } = new();
    public List<List<Stat>> Blocks { get; set; } = new();
    public List<Stat>? Orelse { get; set; } = new();
    public override NodeKind Kind => NodeKind.If;
    public If(List<Expr> tests, List<List<Stat>> blocks, List<Stat>? orelse)
    {
        Tests = tests;
        Blocks = blocks;
        Orelse = orelse;
    }
    public override IEnumerable<Node> Children()
    {
        if (Tests is not null)
            foreach (var n in Tests) if (n is not null) yield return n;
        if (Blocks is not null)
            foreach (var b in Blocks) if (b is not null) foreach (var n in b) yield return n;
    }
}

public sealed class NumFor : Stat
{
    public string VarName { get; set; } = default!;
    public Expr Start { get; set; } = default!;
    public Expr Stop { get; set; } = default!;
    public Expr? Step { get; set; } = null;
    public List<Stat> Body { get; set; } = new();
    public List<Var> Vars { get; set; } = new();
    public override NodeKind Kind => NodeKind.NumFor;
    public NumFor(string varName, Expr start, Expr stop, Expr? step, List<Stat> body, List<Var> vars)
    {
        VarName = varName;
        Start = start;
        Stop = stop;
        Step = step;
        Body = body;
        Vars = vars;
    }
    public override IEnumerable<Node> Children()
    {
        if (Start is not null) yield return Start;
        if (Stop is not null) yield return Stop;
        if (Body is not null)
            foreach (var n in Body) if (n is not null) yield return n;
    }
}

public sealed class GenFor : Stat
{
    public List<string> Names { get; set; } = new();
    public List<Expr> Exprs { get; set; } = new();
    public List<Stat> Body { get; set; } = new();
    public List<Var> Vars { get; set; } = new();
    public override NodeKind Kind => NodeKind.GenFor;
    public GenFor(List<string> names, List<Expr> exprs, List<Stat> body, List<Var> vars)
    {
        Names = names;
        Exprs = exprs;
        Body = body;
        Vars = vars;
    }
    public override IEnumerable<Node> Children()
    {
        if (Exprs is not null)
            foreach (var n in Exprs) if (n is not null) yield return n;
        if (Body is not null)
            foreach (var n in Body) if (n is not null) yield return n;
    }
}

public sealed class FunctionStat : Stat
{
    public Expr Target { get; set; } = default!;
    public Function Func { get; set; } = default!;
    public bool IsMethod { get; set; } = default!;
    public override NodeKind Kind => NodeKind.FunctionStat;
    public FunctionStat(Expr target, Function func, bool isMethod)
    {
        Target = target;
        Func = func;
        IsMethod = isMethod;
    }
    public override IEnumerable<Node> Children()
    {
        if (Target is not null) yield return Target;
        if (Func is not null) yield return Func;
    }
}

public sealed class LocalFunction : Stat
{
    public string Name { get; set; } = default!;
    public Function Func { get; set; } = default!;
    public List<Var> Vars { get; set; } = new();
    public override NodeKind Kind => NodeKind.LocalFunction;
    public LocalFunction(string name, Function func, List<Var> vars)
    {
        Name = name;
        Func = func;
        Vars = vars;
    }
    public override IEnumerable<Node> Children()
    {
        if (Func is not null) yield return Func;
    }
}

public sealed class Return : Stat
{
    public List<Expr> Exprs { get; set; } = new();
    public override NodeKind Kind => NodeKind.Return;
    public Return(List<Expr> exprs)
    {
        Exprs = exprs;
    }
    public override IEnumerable<Node> Children()
    {
        if (Exprs is not null)
            foreach (var n in Exprs) if (n is not null) yield return n;
    }
}

public sealed class Break : Stat
{
    public override NodeKind Kind => NodeKind.Break;
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Continue : Stat
{
    public override NodeKind Kind => NodeKind.Continue;
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Goto : Stat
{
    public string Label { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Goto;
    public Goto(string label)
    {
        Label = label;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Label : Stat
{
    public string Text { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Label;
    public Label(string text)
    {
        Text = text;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class Comment : Stat
{
    public string Text { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Comment;
    public Comment(string text)
    {
        Text = text;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class MultiRef : Expr
{
    public Var Var { get; set; } = default!;
    public override NodeKind Kind => NodeKind.MultiRef;
    public MultiRef(Var @var)
    {
        Var = @var;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class SelectN : Expr
{
    public Var Var { get; set; } = default!;
    public int Index { get; set; } = default!;
    public override NodeKind Kind => NodeKind.SelectN;
    public SelectN(Var @var, int index)
    {
        Var = @var;
        Index = index;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public sealed class ClosureExpr : Expr
{
    public object? Proto { get; set; } = null;
    public List<Expr> Upvals { get; set; } = new();
    public Function? Func { get; set; } = null;
    public override NodeKind Kind => NodeKind.ClosureExpr;
    public ClosureExpr(object? proto, List<Expr> upvals, Function? func)
    {
        Proto = proto;
        Upvals = upvals;
        Func = func;
    }
    public override IEnumerable<Node> Children()
    {
        if (Upvals is not null)
            foreach (var n in Upvals) if (n is not null) yield return n;
    }
}

public sealed class MultiAssign : Stat
{
    public Var Var { get; set; } = default!;
    public Expr Expr { get; set; } = default!;
    public override NodeKind Kind => NodeKind.MultiAssign;
    public MultiAssign(Var @var, Expr expr)
    {
        Var = @var;
        Expr = expr;
    }
    public override IEnumerable<Node> Children()
    {
        if (Expr is not null) yield return Expr;
    }
}

public sealed class SetListMulti : Stat
{
    public Expr Table { get; set; } = default!;
    public Expr Index { get; set; } = default!;
    public Expr Expr { get; set; } = default!;
    public override NodeKind Kind => NodeKind.SetListMulti;
    public SetListMulti(Expr table, Expr index, Expr expr)
    {
        Table = table;
        Index = index;
        Expr = expr;
    }
    public override IEnumerable<Node> Children()
    {
        if (Table is not null) yield return Table;
        if (Index is not null) yield return Index;
        if (Expr is not null) yield return Expr;
    }
}

public sealed class Close : Stat
{
    public Var Var { get; set; } = default!;
    public override NodeKind Kind => NodeKind.Close;
    public Close(Var @var)
    {
        Var = @var;
    }
    public override IEnumerable<Node> Children()
    {
        yield break;
    }
}

public enum NodeKind
{
    Nil, TrueE, FalseE, Number, String, Vararg, Function, Table, BinOp, UnOp, Name, Index, Call, Method, Paren, IfExpr, Local, Assign, CompoundAssign, CallStat, Do, While, Repeat, If, NumFor, GenFor, FunctionStat, LocalFunction, Return, Break, Continue, Goto, Label, Comment, MultiRef, SelectN, ClosureExpr, MultiAssign, SetListMulti, Close
}
