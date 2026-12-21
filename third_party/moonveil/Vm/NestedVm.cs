using System.Diagnostics;
using System.Text;
using MoonVeil.Core;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Bytecode;
using MoonVeil.Core.Decode;
using Dec = MoonVeil.Core.Decode.Decode;

namespace MoonVeil.Core.Vm;

public static class NestedVm
{
    public static (List<Stat>? Body, int Layers) Extract(List<Stat> ast, string workdir, string baseName)
    {
        LocalFunction? parser = AstOps.WalkBlock(ast).OfType<LocalFunction>()
            .FirstOrDefault(x => AstOps.VName(x.Name, x.Vars.FirstOrDefault()) == "get4" && HasParser(x.Func));
        if (parser is null) return (null, 0);
        VMSpec spec;
        try { spec = VmSpecBuilder.Build(ast); }
        catch (VMSpecError) { return (null, 0); }
        List<Stat> patched = Clone(ast);
        LocalFunction hook = AstOps.WalkBlock(patched).OfType<LocalFunction>()
            .First(x => AstOps.VName(x.Name, x.Vars.FirstOrDefault()) == "get4" && HasParser(x.Func));
        int at = hook.Func.Body.FindIndex(x => x is Local l && l.Names.Count == 1 && AstOps.VName(l.Names[0], l.Vars.FirstOrDefault()) == "value3"
            && l.Exprs.Count == 1 && l.Exprs[0] is Call c && c.Func is Name n && AstOps.VName(n.Text, n.Var) == "disable");
        if (at < 0) return (null, 0);
        Local local = (Local)hook.Func.Body[at];
        hook.Func.Body.Insert(at + 1, new CallStat(new Call(new Name("__MVHOOK", null),
            new List<Expr> { new Name("value3", local.Vars[0]), new Nil(), new Number(6L) })));
        Directory.CreateDirectory(workdir);
        string scriptPath = Path.Combine(workdir, baseName + ".nested.luau");
        string dumpPath = Path.Combine(workdir, baseName + ".nested.txt");
        string pre = File.ReadAllText(Dump.Prelude());
        File.WriteAllBytes(scriptPath, new UTF8Encoding(false).GetBytes(pre + "\n" + LuaPrinter.ToSource(patched)));
        string text = Run(scriptPath);
        File.WriteAllBytes(dumpPath, Encoding.Latin1.GetBytes(text));
        List<PyMap> layers = DumpParser.ParseLayers(text);
        if (layers.Count == 0) return (null, 0);
        Var? Up(string name) => AstOps.WalkBlock(ast).OfType<Name>().FirstOrDefault(x => AstOps.VName(x.Text, x.Var) == name)?.Var;
        List<Var> ups = new() { Up("get")!, Up("get3")!, Up("value2")!, Up("value")! };
        List<Stat>? body = null;
        for (int i = 0; i < layers.Count; i++)
        {
            Proto p = Dec.DecodeProto(spec, layers[i], new List<object>());
            body = MoonVeil.Core.Decode.Finalize.Run(Decompiler.Run(p, i == 0 ? ups : new List<Var>()));
        }
        return (body, layers.Count);
    }

    private static bool HasParser(Function f) => AstOps.WalkBlock(f.Body).OfType<Local>().Any(x => x.Names.Count == 1
        && AstOps.VName(x.Names[0], x.Vars.FirstOrDefault()) == "value3" && x.Exprs.Count == 1 && x.Exprs[0] is Call c
        && c.Func is Name n && AstOps.VName(n.Text, n.Var) == "disable");

    private static List<Stat> Clone(List<Stat> src)
    {
        List<Stat> r = new(src.Count);
        foreach (Stat st in src) r.Add((Stat)AstOps.Clone(st));
        return r;
    }

    private static string Run(string path)
    {
        using Process p = new();
        p.StartInfo.FileName = Luau.Exe;
        p.StartInfo.ArgumentList.Add(path);
        p.StartInfo.UseShellExecute = false;
        p.StartInfo.CreateNoWindow = true;
        p.StartInfo.RedirectStandardOutput = true;
        p.StartInfo.RedirectStandardError = true;
        p.Start();
        using MemoryStream ob = new();
        using MemoryStream eb = new();
        Task ot = p.StandardOutput.BaseStream.CopyToAsync(ob);
        Task et = p.StandardError.BaseStream.CopyToAsync(eb);
        if (!p.WaitForExit(60_000))
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            p.WaitForExit();
        }
        Task.WaitAll(ot, et);
        return Encoding.Latin1.GetString(ob.ToArray());
    }
}
