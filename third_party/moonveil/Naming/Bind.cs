using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Naming;

public static class Bind
{
    public static string Check(List<Stat> body, string source)
    {
        var reparsed = LuaParser.Parse(source);
        Scope.Resolve(reparsed);
        var a = Signature(body);
        var b = Signature(reparsed);
        if (a.Count != b.Count)
            return $"name count differs after printing ({a.Count} vs {b.Count})";
        var m1 = new Dictionary<object, int>();
        var m2 = new Dictionary<object, int>();
        for (int i = 0; i < a.Count; i++)
        {
            var (n1, k1) = a[i];
            var (n2, k2) = b[i];
            if (n1 != n2) return $"identifier '{n1}' printed as '{n2}'";
            if ((k1 is int) != (k2 is int))
                return $"identifier '{n1}' binds to another declaration after printing";
            if (m1.TryGetValue(k1, out int x))
            {
                if (k1 is int && x != (int)k2 || k1 is string s1 && s1 != (string)k2)
                    return $"identifier '{n1}' binds to another declaration after printing";
            }
            else m1[k1] = k2 is int i2b ? i2b : 0;
            if (m2.TryGetValue(k2, out int y))
            {
                if (k2 is int && y != (int)k1 || k2 is string s2 && s2 != (string)k1)
                    return $"identifier '{n1}' binds to another declaration after printing";
            }
            else m2[k2] = k1 is int i1b ? i1b : 0;
        }
        return "";
    }

    private static List<(string, object)> Signature(List<Stat> stats)
    {
        var ids = new Dictionary<Var, int>();
        var outp = new List<(string, object)>();
        foreach (var e in Nm.Nodes(stats))
        {
            if (e is not Name n) continue;
            if (n.Var is null)
            {
                outp.Add((n.Text, "G:" + n.Text));
                continue;
            }
            if (!ids.TryGetValue(n.Var, out int k))
            {
                k = ids.Count;
                ids[n.Var] = k;
            }
            outp.Add((n.Var.Name, k));
        }
        return outp;
    }
}
