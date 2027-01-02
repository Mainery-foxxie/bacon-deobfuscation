using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MoonVeil.Core;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Bytecode;
using MoonVeil.Core.Decode;
using Dec = MoonVeil.Core.Decode.Decode;
using MoonVeil.Core.Eval;
using MoonVeil.Core.Naming;
using MoonVeil.Core.Passes;
using MoonVeil.Core.Source;
using MoonVeil.Core.Vm;

namespace MoonVeil.Cli;

internal sealed class Result
{
    public string Name = "";
    public string Status = "FAIL";
    public string? Mode;
    public string? Version;
    public int Layers;
    public string? Code;
    public List<string> Notes = new();
    public List<string> Invalid = new();
    public string? Error;
    public double Seconds;
    public List<int> FuzzIds = new();
    public string? FuzzCode;
    public object? ProtoKey;
}

internal static class Driver
{
    private static readonly Regex VersionRe = new(@"MoonVeil Obfuscator v([\d.]+)", RegexOptions.Compiled);
    private static readonly Regex IdentRe = new(@"^[A-Za-z_][A-Za-z_0-9]{5,40}$", RegexOptions.Compiled);
    private static readonly HashSet<string> KnownMembers = new() { "GetService", "workspace", "Font", "Material", "traceback", "userdata" };

    public static Result ProcessFile(string path, string workdir)
    {
        Result res = new() { Name = Path.GetFileName(path) };
        Stopwatch sw = Stopwatch.StartNew();
        string src = Read(path);
        res.Version = VersionRe.Match(src) is { Success: true } m ? m.Groups[1].Value : null;
        try
        {
            List<Stat> body;
            if (IsVm(src))
            {
                res.Mode = "vm";
                body = ProcessVm(res, src, path, workdir);
            }
            else
            {
                res.Mode = "source";
                body = ProcessSource(res, src, path, workdir);
            }
            int n = InlineLoadstring(body);
            if (n > 0) res.Notes.Add($"{n} constant Lua source(s) passed to loadstring inlined as function(s)");
            Post.Finish(body);
            if (res.Mode == "source")
            {
                (List<Stat>? nested, int layers) = NestedVm.Extract(body, workdir, Path.GetFileNameWithoutExtension(path));
                if (nested is not null)
                {
                    body = nested;
                    res.Mode = "vm";
                    res.Layers = layers;
                    res.Notes.Add($"nested VM layers: {layers}");
                    Post.Finish(body);
                }
            }
            if (res.Mode == "vm")
            {
                List<Stat> fz = CloneStats(body);
                res.FuzzIds = Fuzz.Instrument(fz);
                res.FuzzCode = LuaPrinter.ToSource(fz);
            }
            Fuzz.Strip(body);
            Post.PiConstants(body);
            res.Code = LuaPrinter.ToSource(body);
            string bad = Bind.Check(body, res.Code);
            if (bad.Length > 0) throw new InvalidOperationException("binding check: " + bad);
            res.Status = "OK";
        }
        catch (Exception ex)
        {
            res.Error = $"{ex.GetType().Name}: {ex.Message}";
            if (Environment.GetEnvironmentVariable("TB") == "1") res.Error += "\n" + ex.StackTrace;
            res.Status = "FAIL";
        }
        res.Seconds = sw.Elapsed.TotalSeconds;
        return res;
    }

    private static bool IsVm(string src)
    {
        (string _, string chunk) = Dump.Split(src);
        return Dump.HasEntry(chunk);
    }

    private static List<Stat> ProcessSource(Result res, string src, string path, string workdir)
    {
        (string pre, string chunk) = Dump.Split(src);
        var front = Front.Run(chunk);
        List<Stat> body = SrcClean.CleanChunk(front.Ast);
        List<Stat> prefix = Prefix(pre);
        prefix.AddRange(body);
        return prefix;
    }

    private static List<Stat> ProcessVm(Result res, string src, string path, string workdir)
    {
        (string pre, string chunk) = Dump.Split(src);
        string baseName = Path.GetFileNameWithoutExtension(path);
        Directory.CreateDirectory(workdir);
        (int n, string err) = Dump.Run(path, workdir);
        string dumpPath = Path.Combine(workdir, baseName + ".dump.txt");
        string text = File.Exists(dumpPath) ? Read(dumpPath) : "";
        if (n <= 0) throw new InvalidOperationException("VM program extraction failed: " + err);
        List<PyMap> layers = DumpParser.ParseLayers(text);
        res.Layers = layers.Count;
        FrontResult fr = Front.Run(chunk);
        List<Stat> ast = fr.Ast;
        VMSpec spec;
        try
        {
            spec = VmSpecBuilder.Build(ast);
        }
        catch (VMSpecError)
        {
            SrcClean.CleanChunk(ast, false);
            spec = VmSpecBuilder.Build(ast);
            res.Notes.Add("VM interpreter itself obfuscated (three-address code + closure-table dispatch): cleaned before analysis");
        }
        if (spec.Unknown.Count > 0)
            res.Notes.Add($"{spec.Unknown.Count} unclassified opcode handlers (unused)");
        if (layers.Count >= 3)
        {
            Proto p2 = Dec.DecodeProto(spec, layers[1], new List<object>());
            res.Invalid = Strings(p2).Where(x => IdentRe.IsMatch(x) && !KnownMembers.Contains(x)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            res.Notes.Add("layers: loader + anti-tamper (removed) + program");
        }
        res.ProtoKey = spec.Proto.TryGetValue("protos", out object? pk) ? pk : null;
        Proto p = Dec.DecodeProto(spec, layers[^1], new List<object>());
        List<Stat> func = Decompiler.Run(p);
        int inlined = Novirt.Substitute(func, ast);
        if (inlined > 0) res.Notes.Add($"{inlined} reference(s) to non-virtualised functions inlined");
        List<Stat> prefix = Prefix(pre);
        prefix.AddRange(func);
        return prefix;
    }

    private static List<Stat> CloneStats(List<Stat> src)
    {
        List<Stat> r = new(src.Count);
        foreach (Stat st in src) r.Add((Stat)AstOps.Clone(st));
        return r;
    }

    private static List<string> Strings(Proto p)
    {
        HashSet<string> outp = new(StringComparer.Ordinal);
        CollectStrings(p, outp);
        return outp.ToList();
    }

    private static void CollectStrings(Proto p, HashSet<string> outp)
    {
        foreach (Ins i in p.Code)
            foreach (KeyValuePair<string, object?> kv in i.V.Sorted())
            {
                if (kv.Value is string s) outp.Add(s);
                else if (kv.Value is List<object> list)
                {
                    foreach (object? entry in list) if (entry is string value) outp.Add(value);
                }
                else if (kv.Value is List<object?> list2)
                {
                    foreach (object? entry in list2) if (entry is string value) outp.Add(value);
                }
            }
        foreach (Proto q in p.Protos) CollectStrings(q, outp);
    }

    private static List<Stat> Prefix(string pre)
    {
        if (pre.Length == 0) return new List<Stat>();
        try
        {
            List<Stat> stats = LuaParser.Parse(pre);
            Scope.Resolve(stats);
            return stats;
        }
        catch (LuaSyntaxError)
        {
            return new List<Stat>();
        }
    }

    private static int InlineLoadstring(List<Stat> body)
    {
        int count = 0;
        AstOps.MapExprs(body, AstOps.WithFunctions(x =>
        {
            if (x is not Call c || x is not Call { Func: Name { Var: null, Text: "loadstring" } }) return null;
            if (c.Args.Count is < 1 or > 2 || c.Args[0] is not String s || c.Args.Skip(1).Any(a => a is not String)) return null;
            try
            {
                List<Stat> stats = LuaParser.Parse(s.Value);
                Scope.Resolve(stats);
                count++;
                return new Paren(new Function(new List<string>(), true, stats, null, new List<Var>()));
            }
            catch (LuaSyntaxError)
            {
                return null;
            }
        }));
        return count;
    }

    public static int Batch(string indir, string outdir, HashSet<string>? only = null)
    {
        Directory.CreateDirectory(outdir);
        string meta = Path.Combine(outdir, ".meta");
        string work = Path.Combine(outdir, ".work");
        Directory.CreateDirectory(meta);
        Directory.CreateDirectory(work);
        List<string> files = Directory.GetFiles(indir).OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList();
        HashSet<string> plainStems = files
            .Where(f => !f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension)
            .ToHashSet(StringComparer.Ordinal);
        foreach (string file in files)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && plainStems.Contains(name)) continue;
            if (only is not null && !only.Contains(name)) continue;
            Result res = ProcessFile(file, work);
            if (res.Code is not null)
            {
                Write(Path.Combine(outdir, name + ".lua"), res.Code);
                if (res.FuzzCode is not null) Write(Path.Combine(meta, name + ".fuzz.lua"), res.FuzzCode);
            }
            WriteMeta(Path.Combine(meta, name + ".json"), res);
            Console.WriteLine($"{Path.GetFileName(file),-26} {res.Status,-4} {res.Mode ?? "-",-6} {res.Error ?? ""}");
        }
        return 0;
    }

    private static void WriteMeta(string path, Result r)
    {
        using FileStream fs = File.Create(path);
        using Utf8JsonWriter w = new(fs, new JsonWriterOptions { Indented = true });
        w.WriteStartObject();
        WriteString(w, "name", r.Name);
        WriteString(w, "status", r.Status);
        WriteString(w, "mode", r.Mode);
        WriteString(w, "version", r.Version);
        w.WriteNumber("layers", r.Layers);
        WriteArray(w, "notes", r.Notes);
        WriteArray(w, "invalid", r.Invalid);
        WriteString(w, "error", r.Error);
        w.WritePropertyName("fuzz_ids");
        w.WriteStartArray();
        foreach (int id in r.FuzzIds) w.WriteNumberValue(id);
        w.WriteEndArray();
        w.WritePropertyName("proto_key");
        if (r.ProtoKey is null) w.WriteNullValue();
        else if (r.ProtoKey is long l) w.WriteNumberValue(l);
        else if (r.ProtoKey is double d) w.WriteNumberValue(d);
        else w.WriteStringValue(r.ProtoKey.ToString());
        w.WriteNumber("seconds", Math.Round(r.Seconds, 2));
        w.WriteEndObject();
    }

    private static void WriteString(Utf8JsonWriter w, string key, string? value)
    {
        w.WritePropertyName(key);
        if (value is null) w.WriteNullValue(); else w.WriteStringValue(value);
    }

    private static void WriteArray(Utf8JsonWriter w, string key, List<string> values)
    {
        w.WritePropertyName(key);
        w.WriteStartArray();
        foreach (string v in values) w.WriteStringValue(v);
        w.WriteEndArray();
    }

    public static string Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.Latin1.GetString(bytes, start, bytes.Length - start);
    }

    public static void Write(string path, string text)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(text));
    }
}
