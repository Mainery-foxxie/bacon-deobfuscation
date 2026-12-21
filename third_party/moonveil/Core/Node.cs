namespace MoonVeil.Core.Ast;

public sealed class Var
{
    public string Name;
    public string Orig;
    public string Kind;
    public Function? Func;
    public int Id;
    public string? Attrib;
    public object? Info;

    public Var(string name, string kind = "local", Function? func = null)
    {
        Name = name;
        Orig = name;
        Kind = kind;
        Func = func;
        Id = ++Resolver.NextId;
    }

    public override string ToString() => Name;
}

public readonly record struct TableField(string Kind, Node? Key, Node Value);

public abstract class Node
{
    public abstract NodeKind Kind { get; }
    public abstract IEnumerable<Node> Children();
}

public abstract class Expr : Node { }
public abstract class Stat : Node { }

public static class NodeOps
{
    public static IEnumerable<Node> Walk(Node root)
    {
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            var children = n.Children().ToArray();
            for (int i = children.Length - 1; i >= 0; i--)
                if (children[i] is not null) stack.Push(children[i]);
        }
    }

    public static IEnumerable<Node> WalkBlock(IEnumerable<Stat> body)
    {
        foreach (var s in body)
            foreach (var n in Walk(s)) yield return n;
    }
}
