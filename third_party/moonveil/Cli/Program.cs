using System.Globalization;
using System.Reflection;
using System.Text;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;
using MoonVeil.Core.Verify;

namespace MoonVeil.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0) return 2;
        if (args[0] == "roundtrip") return Roundtrip(args);
        if (args[0] == "batch" && args.Length >= 3)
        {
            HashSet<string>? only = args.Length > 3 ? args.Skip(3).ToHashSet() : null;
            return Driver.Batch(args[1], args[2], only);
        }
        if (args[0] == "verify" && args.Length >= 3)
        {
            List<string> results = Verifier.VerifyAll(args[1], args[2], Path.Combine(args[2], ".work"),
                args.Length > 3 ? args.Skip(3) : null)
                .Select(x => x.Status).ToList();
            return results.All(x => x == "SAME") ? 0 : 1;
        }
        if (args[0] == "report" && args.Length >= 3)
        {
            Reporter.Generate(args[1], args[2]);
            return 0;
        }
        if (args[0] == "runlim") return Runlim.Run(args.Skip(1).ToArray());
        string input = args[0];
        string? output = null;
        for (int i = 1; i + 1 < args.Length; i++)
            if (args[i] == "-o") output = args[i + 1];
        Result res = Driver.ProcessFile(input, Path.Combine(AppContext.BaseDirectory, "work"));
        if (res.Code is null && Environment.GetEnvironmentVariable("TB") == "1")
            Console.Error.WriteLine(res.Error);
        if (res.Code is null)
        {
            Console.Error.WriteLine("FAILED: " + res.Error);
            return 1;
        }
        if (output is not null) Driver.Write(output, res.Code);
        else Console.Out.Write(res.Code);
        return 0;
    }

    private static int Roundtrip(string[] args)
    {
        int bad = 0;
        var files = new List<string>();
        for (int i = 1; i < args.Length; i++)
            if (Directory.Exists(args[i])) files.AddRange(Directory.GetFiles(args[i], "*.lua"));
            else files.Add(args[i]);
        foreach (string path in files)
        {
            string src = File.ReadAllText(path, new UTF8Encoding(false));
            List<Stat> stats = LuaParser.Parse(src);
            string before = AstCanon.Block(stats);
            string text = LuaPrinter.ToSource(stats);
            string after = AstCanon.Block(LuaParser.Parse(text));
            if (before != after)
            {
                int at = 0;
                while (at < Math.Min(before.Length, after.Length) && before[at] == after[at]) at++;
                Console.Error.WriteLine("DIFF " + path + " at=" + at);
                bad++;
            }
        }
        Console.WriteLine("roundtrip bad=" + bad);
        return bad == 0 ? 0 : 1;
    }
}

internal static class AstCanon
{
    private static readonly HashSet<string> Skip = new(StringComparer.Ordinal) { "Kind", "Children" };

    public static string Block(IEnumerable<Stat> stats)
    {
        StringBuilder sb = new();
        foreach (Stat st in stats) Node(sb, st);
        return sb.ToString();
    }

    private static void Node(StringBuilder sb, object? value)
    {
        if (value is null)
        {
            sb.Append("n;");
            return;
        }
        if (value is Var v)
        {
            sb.Append("v(").Append(v.Name).Append(',').Append(v.Kind).Append(");");
            return;
        }
        if (value is Node n)
        {
            sb.Append(n.GetType().Name).Append('(');
            foreach (PropertyInfo p in n.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (Skip.Contains(p.Name) || p.GetIndexParameters().Length != 0 || p.GetMethod is null) continue;
                sb.Append(p.Name).Append('=');
                Node(sb, p.GetValue(n));
            }
            sb.Append(");");
            return;
        }
        if (value is string s)
        {
            sb.Append('"').Append(s.Replace("\\", "\\\\").Replace("\"", "\\\"")).Append("\";");
            return;
        }
        if (value is bool b)
        {
            sb.Append(b ? "T;" : "F;");
            return;
        }
        if (value is long or int or short or byte or uint or ulong or float or double or decimal)
        {
            sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture)).Append(';');
            return;
        }
        if (value is System.Collections.IEnumerable list)
        {
            sb.Append('[');
            foreach (object? item in list) Node(sb, item);
            sb.Append("];");
            return;
        }
        sb.Append(value.GetType().Name).Append(';');
    }
}
