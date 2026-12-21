using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MoonVeil.Core.Verify;

public static class Verifier
{
    private const int TimeoutSeconds = 60;

    public static (string Status, string Reason) Compare(string originalPath, string outputPath, string workdir)
    {
        Directory.CreateDirectory(workdir);
        string baseName = Path.GetFileNameWithoutExtension(outputPath);
        string outputDir = Path.GetDirectoryName(Path.GetFullPath(outputPath)) ?? ".";
        string metaDir = Path.Combine(outputDir, ".meta");
        string fallback = Path.Combine(workdir, ".meta");
        if (!File.Exists(Path.Combine(metaDir, baseName + ".json")) && File.Exists(Path.Combine(fallback, baseName + ".json")))
            metaDir = fallback;
        SampleMeta meta = Meta.Read(metaDir, baseName);
        (string _, string status, string reason) = Check(baseName, originalPath, outputPath, meta, workdir, metaDir);
        return (status, reason);
    }

    public static List<(string Base, string Status, string Reason)> VerifyAll(string sampleDir, string outputDir,
        string workdir, IEnumerable<string>? only = null)
    {
        Directory.CreateDirectory(workdir);
        string metaDir = Path.Combine(outputDir, ".meta");
        HashSet<string>? onlySet = only?.ToHashSet(StringComparer.Ordinal);
        string[] files = Directory.GetFiles(sampleDir)
            .Where(File.Exists)
            .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal)
            .ToArray();
        int workers = 3;
        string? mvWorkers = Environment.GetEnvironmentVariable("MVWORKERS");
        if (int.TryParse(mvWorkers, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) && w > 0) workers = w;
        var times = new ConcurrentDictionary<string, double>(StringComparer.Ordinal);
        var bag = new ConcurrentBag<(string Base, string Status, string Reason)>();
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = workers }, f =>
        {
            string baseName = Path.GetFileNameWithoutExtension(f);
            if (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(sampleDir, baseName + ".lua"))) return;
            if (onlySet != null && !onlySet.Contains(baseName)) return;
            var sw = Stopwatch.StartNew();
            (string _, string st, string det) = Check(baseName, f, Path.Combine(outputDir, baseName + ".lua"),
                Meta.Read(metaDir, baseName), workdir, metaDir);
            sw.Stop();
            times[baseName] = sw.Elapsed.TotalSeconds;
            bag.Add((baseName, st, det));
        });
        var results = bag.OrderBy(r => r.Base, StringComparer.Ordinal).ToList();
        List<KeyValuePair<string, VerifyResult>> all = onlySet != null && onlySet.Count != 0
            ? Meta.ReadVerify(metaDir)
            : new List<KeyValuePair<string, VerifyResult>>();
        foreach ((string baseName, string st, string det) in results)
        {
            int idx = all.FindIndex(kv => kv.Key == baseName);
            if (idx >= 0) all[idx] = new KeyValuePair<string, VerifyResult>(baseName, new VerifyResult(st, det));
            else all.Add(new KeyValuePair<string, VerifyResult>(baseName, new VerifyResult(st, det)));
        }
        Meta.WriteVerify(metaDir, all);
        foreach ((string baseName, string st, string det) in results)
            Console.Out.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0,-26} {1,-6} [{2,4:0}] {3}",
                baseName, st, times.TryGetValue(baseName, out double sec) ? sec : 0,
                Trace.Cut(det, 220).Replace("\n", " ")));
        return results;
    }

    private static (string Base, string Status, string Reason) Check(string baseName, string originalPath, string outputPath,
        SampleMeta meta, string workdir, string metaDir)
    {
        if (!File.Exists(outputPath)) return (baseName, "NOOUT", meta.Error ?? "");
        (bool ok, string err) = SyntaxOk(outputPath, workdir);
        if (!ok) return (baseName, "SYNTAX", err);
        byte[] orig = File.ReadAllBytes(originalPath);
        byte[] output = File.ReadAllBytes(outputPath);
        string fuzzPath = Path.Combine(metaDir, baseName + ".fuzz.lua");
        FuzzData? fuzz = null;
        if (meta.FuzzIds.Length != 0 && meta.HasProtoKey && File.Exists(fuzzPath))
            fuzz = new FuzzData(meta.ProtoKeyLiteral, meta.FuzzIds, meta.Layers != 0 ? meta.Layers : 1,
                File.ReadAllBytes(fuzzPath));
        (string st, string det) = CompareCore(orig, output, meta.Invalid, meta.Layers, fuzz, workdir);
        (int? executed, int? total) = Coverage.Measure(output, meta.Invalid, Scenarios.For(output), fuzz, workdir);
        if (total.HasValue && total.Value != 0)
            det += string.Format(CultureInfo.InvariantCulture, " | coverage {0}/{1} statements ({2:0}%)",
                executed ?? 0, total.Value, 100.0 * (executed ?? 0) / total.Value);
        return (baseName, st, det);
    }

    private static (bool Ok, string Error) SyntaxOk(string path, string workdir)
    {
        byte[] src = File.ReadAllBytes(path);
        byte[] head = Encoding.UTF8.GetBytes("do return end\n");
        byte[] combined = new byte[head.Length + src.Length];
        Buffer.BlockCopy(head, 0, combined, 0, head.Length);
        Buffer.BlockCopy(src, 0, combined, head.Length, src.Length);
        ProcResult r = Proc.Run(combined, workdir, TimeoutSeconds * 1000);
        byte[] all = new byte[r.Out.Length + r.Err.Length];
        Buffer.BlockCopy(r.Out, 0, all, 0, r.Out.Length);
        Buffer.BlockCopy(r.Err, 0, all, r.Out.Length, r.Err.Length);
        string err = Encoding.UTF8.GetString(all).Trim();
        return (r.ExitCode == 0 && err.Length == 0, Trace.Cut(err, 300));
    }

    private static (string Status, string Detail) CompareCore(byte[] orig, byte[] output, string[] invalid, int layers,
        FuzzData? fuzz, string workdir)
    {
        (string st, string det) = CompareOne(orig, output, invalid, layers, null, new Scenario(null, RemoteKind.None), null, workdir);
        if (st != "SAME") return (st, det);
        var extra = new List<string>();
        List<Scenario> scenarios = Scenarios.For(output);
        for (int i = 1; i < scenarios.Count; i++)
        {
            Scenario s = scenarios[i];
            (string st2, string det2) = CompareOne(orig, output, invalid, layers, s.Place, s, null, workdir);
            if (st2 != "SAME") return (st2, Scenarios.Label(s) + ": " + det2);
            extra.Add(Scenarios.Label(s) + ": " + det2);
        }
        if (fuzz != null && fuzz.Ids.Length != 0)
        {
            FuzzData restricted = RestrictFuzz(orig, invalid, layers, fuzz, workdir);
            (string st2, string det2) = CompareOne(orig, restricted.Code, invalid, layers, null,
                new Scenario(null, RemoteKind.None), restricted, workdir);
            if (st2 != "SAME") return (st2, "functions called directly: " + det2);
            extra.Add("functions called directly: " + det2);
        }
        if (extra.Count != 0) det += "; " + string.Join("; ", extra);
        return (st, det);
    }

    private static FuzzData RestrictFuzz(byte[] orig, string[] invalid, int layers, FuzzData fuzz, string workdir)
    {
        TraceRun a = Trace.RunTrace(Trace.HookedOriginal(orig, true), invalid, TimeoutSeconds,
            layers >= 3 ? layers : 0, null, new Scenario(null, RemoteKind.None), fuzz, workdir);
        HashSet<int>? ar = a.FuzzReg;
        TraceRun b = Trace.RunTrace(fuzz.Code, invalid, TimeoutSeconds, 0, null, new Scenario(null, RemoteKind.None), fuzz, workdir);
        HashSet<int>? br = b.FuzzReg;
        if (ar == null || br == null) return fuzz;
        return fuzz with { Ids = ar.Intersect(br).OrderBy(x => x).ToArray() };
    }

    private static (string Status, string Detail) CompareOne(byte[] orig, byte[] output, string[] invalid, int layers,
        long? place, Scenario scenario, FuzzData? fuzz, string workdir)
    {
        TraceRun run1 = Trace.RunTrace(Trace.HookedOriginal(orig, fuzz != null), invalid, TimeoutSeconds,
            layers >= 3 ? layers : 0, place, scenario, fuzz, workdir);
        if (run1.Lines == null) return ("ERROR", "original: " + run1.Error);
        List<string> t1 = Trace.UnorderReads(Trace.Norm(Trace.UserPart(run1.Lines)));
        TraceRun run2 = Trace.RunTrace(output, invalid, TimeoutSeconds, 0, place, scenario, fuzz, workdir);
        if (run2.Lines == null) return ("ERROR", "output: " + run2.Error);
        List<string> t2 = Trace.UnorderReads(Trace.Norm(run2.Lines));
        t1 = t1.Select(l => l == "error \"\"" ? "error \"invalid 'for'\"" : l).ToList();
        t2 = t2.Select(Trace.ForErr).ToList();
        t1 = t1.Select(Trace.ForErr).ToList();
        if (t1.SequenceEqual(t2, StringComparer.Ordinal))
            return ("SAME", t1.Count.ToString(CultureInfo.InvariantCulture) + " events");
        bool to1 = t1.Count != 0 && t1[^1] == "@@timeout";
        bool to2 = t2.Count != 0 && t2[^1] == "@@timeout";
        if (to1 || to2)
        {
            if (!(to1 && to2)) return ("ERROR", (to1 ? "original" : "output") + ": timeout");
            List<string> a = t1.Take(t1.Count - 1).ToList();
            List<string> b = t2.Take(t2.Count - 1).ToList();
            int n = Math.Min(a.Count, b.Count);
            while (n > 0 && Trace.IsPure(a[n - 1])) n--;
            if (n > 0 && Trace.SamePrefix(a, b, n))
                return ("SAME", n.ToString(CultureInfo.InvariantCulture) +
                    " events (both runs stopped by the time limit in the same endless loop)");
        }
        if ((t1.Count != 0 && t1[^1] == "@@capped") || (t2.Count != 0 && t2[^1] == "@@capped"))
        {
            List<string> a = t1.Count != 0 && t1[^1] == "@@capped" ? t1.Take(t1.Count - 1).ToList() : t1;
            List<string> b = t2.Count != 0 && t2[^1] == "@@capped" ? t2.Take(t2.Count - 1).ToList() : t2;
            int n = Math.Min(a.Count, b.Count);
            if (n > 0 && Trace.SamePrefix(a, b, n))
                return ("SAME", n.ToString(CultureInfo.InvariantCulture) + " events (trace size cap)");
        }
        (List<string> m1, List<string> r1, bool h1) = Trace.SplitHalt(t1);
        (List<string> m2, List<string> r2, bool h2) = Trace.SplitHalt(t2);
        if ((h1 || h2) && r1.SequenceEqual(r2, StringComparer.Ordinal))
        {
            int n = Math.Min(m1.Count, m2.Count);
            if (Trace.SamePrefix(m1, m2, n) && (h1 || m1.Count <= m2.Count) && (h2 || m2.Count <= m1.Count))
                return ("SAME", (n + r1.Count).ToString(CultureInfo.InvariantCulture) +
                    " events (main body stopped by the execution budget)");
        }
        int count = Math.Min(t1.Count, t2.Count);
        int k = 0;
        while (k < count && t1[k] == t2[k]) k++;
        string x = k < t1.Count ? t1[k] : "<end>";
        string y = k < t2.Count ? t2[k] : "<end>";
        return ("DIFF", string.Format(CultureInfo.InvariantCulture, "event {0}/{1} vs {2}: orig={3} | new={4}",
            k, t1.Count, t2.Count, Trace.Cut(x, 200), Trace.Cut(y, 200)));
    }
}
