using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MoonVeil.Core.Verify;

internal enum RemoteKind
{
    None,
    Func,
    Shared,
    Bare,
    Absent,
    Keys,
    Cb
}

internal readonly record struct Scenario(long? Place, RemoteKind Remote, string[]? Keys = null, string? Value = null);

internal sealed record FuzzData(string KeyLiteral, int[] Ids, int Layers, byte[] Code);

internal sealed record TraceRun(List<string>? Lines, string? Error, HashSet<int>? FuzzReg);

internal static class Trace
{
    private static readonly Regex FuzzRegRe = new(@"@@FUZZREG ([0-9,]*)");
    private static readonly Regex ConcatRe = new(@"attempt to concatenate \w+ with \w+");
    private static readonly Regex MissingMethodRe = new(@"attempt to call missing method '[^']*' of \w+");
    private static readonly Regex LocRe = new("(?:[A-Za-z]:)?[^\\s\"]*\\.luau:\\d+: |\\[string \\\\?\".*?\\\\?\"\\]:\\d+: ");
    private static readonly Regex PureCallRe = new(@"^call ""[^""]*[:.](\w+)""");
    private static readonly Regex PureGetRe = new(@"^get ""[^""]*"" ""(\w+)""$");
    private static readonly Regex PureNewRe = new(@"^new ""(?!Instance""|Drawing"")[A-Za-z0-9]+\.");
    private static readonly Regex ArithRe = new(@"^arith ");
    private static readonly Regex SetRe = new(@"^set (""[^""]*"") (""[^""]*"") ");
    private static readonly Regex ForErrRe = new(@"^error ""invalid 'for' [^""]*""$");
    private static readonly Regex ChunkRe = new(@"local\s+[\w,\s]+=\s*(?:type|getmetatable|pairs|bit32\s*\.\s*bxor)(?:\s*,\s*(?:type|getmetatable|pairs|bit32\s*\.\s*bxor)){3}");
    private static readonly Regex EntryRe = new(@"(?:=\(function|local function [A-Za-z_]\w*)\(([A-Za-z_]\w*),([A-Za-z_]\w*)\)\1=([A-Za-z_]\w*)\(\1\)");
    private static readonly HashSet<string> PureMethods = new(StringComparer.Ordinal)
    {
        "FindFirstChild", "FindFirstChildOfClass", "FindFirstChildWhichIsA", "FindFirstAncestor",
        "FindFirstAncestorOfClass", "FindFirstAncestorWhichIsA", "WaitForChild", "GetService",
        "IsA", "GetChildren", "GetDescendants", "GetPlayers", "GetAttribute", "GetMouse",
        "IsLoaded", "IsDescendantOf", "IsAncestorOf", "GetFullName"
    };

    public static byte[] BuildRunner(byte[] code, IReadOnlyList<string> invalid, int hideLayers, long? place,
        Scenario scenario, FuzzData? fuzz)
    {
        string mock = Path.Combine(AppContext.BaseDirectory, "mock.luau");
        string pre = File.ReadAllText(mock, Encoding.UTF8);
        string inv = string.Join(", ", invalid.Select(n => "\"" + n + "\""));
        string hide = hideLayers != 0
            ? string.Format(CultureInfo.InvariantCulture, "__MOCK_HIDE({{\"game\", \"Enum\", \"Game\"}}, {0})\n", hideLayers)
            : "";
        if (place.HasValue)
            hide += string.Format(CultureInfo.InvariantCulture, "__MOCK_SET_PLACE({0})\n", place.Value);
        if (fuzz != null)
            hide += string.Format(CultureInfo.InvariantCulture, "__MOCK_FUZZ({0}, {{{1}}}, {2})\n",
                fuzz.KeyLiteral, string.Join(", ", fuzz.Ids.Select(i => i.ToString(CultureInfo.InvariantCulture))),
                Math.Max(1, fuzz.Layers));
        switch (scenario.Remote)
        {
            case RemoteKind.Shared:
                hide += "__MOCK_OPAQUE_SHARED()\n";
                break;
            case RemoteKind.Cb:
                hide += "__MOCK_CBVALUE(" + LuaStr(scenario.Value ?? "") + ")\n";
                break;
            case RemoteKind.Bare:
                hide += "__MOCK_BARE()\n";
                break;
            case RemoteKind.Absent:
                hide += "__MOCK_ABSENT()\n";
                break;
            case RemoteKind.Keys:
                hide += "__MOCK_KEYS({" + string.Join(", ", (scenario.Keys ?? Array.Empty<string>()).Select(k => "\"" + k + "\"")) + "})\n";
                break;
            case RemoteKind.Func:
                hide += "__MOCK_REMOTE_FUNC()\n";
                break;
        }
        string head = pre + "\n__MOCK_SET_INVALID({" + inv + "})\n" + hide + "__MOCK_RUN(function(...)\n";
        byte[] headBytes = Encoding.UTF8.GetBytes(head);
        byte[] tailBytes = Encoding.UTF8.GetBytes("\nend)\n");
        byte[] result = new byte[headBytes.Length + code.Length + tailBytes.Length];
        Buffer.BlockCopy(headBytes, 0, result, 0, headBytes.Length);
        Buffer.BlockCopy(code, 0, result, headBytes.Length, code.Length);
        Buffer.BlockCopy(tailBytes, 0, result, headBytes.Length + code.Length, tailBytes.Length);
        return result;
    }

    public static string LuaStr(string latin1)
    {
        byte[] bytes = Encoding.Latin1.GetBytes(latin1);
        var sb = new StringBuilder("\"");
        foreach (byte c in bytes)
        {
            if (c >= 32 && c < 127 && c != (byte)'"' && c != (byte)'\\') sb.Append((char)c);
            else sb.Append('\\').Append(c.ToString(CultureInfo.InvariantCulture));
        }
        return sb.Append('"').ToString();
    }

    public static TraceRun RunTrace(byte[] code, IReadOnlyList<string> invalid, int timeout, int hideLayers,
        long? place, Scenario scenario, FuzzData? fuzz, string workdir)
    {
        byte[] src = BuildRunner(code, invalid, hideLayers, place, scenario, fuzz);
        ProcResult r = Proc.Run(src, workdir, (fuzz != null ? Math.Max(timeout, 120) : timeout) * 1000);
        string outText = r.OutText;
        HashSet<int>? fuzzReg = null;
        Match fm = FuzzRegRe.Match(outText);
        if (fm.Success) fuzzReg = Ids(fm.Groups[1].Value);
        if (!outText.Contains("@@TRACE_BEGIN", StringComparison.Ordinal))
        {
            string err = r.ErrText.Trim();
            string detail = err.Length != 0 ? err : outText.Trim();
            return new TraceRun(null, r.TimedOut ? "timeout" : Cut(detail, 300), fuzzReg);
        }
        string body = Split(outText, "@@TRACE_BEGIN", 2)[1];
        body = Split(body, "@@TRACE_END", 2)[0];
        var lines = new List<string>();
        foreach (string raw in body.Split('\n'))
        {
            string l = raw.TrimEnd('\r');
            if (l.Length != 0 && !l.StartsWith("@@C ", StringComparison.Ordinal)) lines.Add(l);
        }
        if (r.TimedOut)
        {
            if (lines.Count != 0 && !outText.EndsWith('\n')) lines.RemoveAt(lines.Count - 1);
            lines.Add("@@timeout");
        }
        return new TraceRun(lines, null, fuzzReg);
    }

    public static List<string> UserPart(IReadOnlyList<string> trace)
    {
        var idx = new List<int>();
        for (int i = 0; i < trace.Count; i++) if (trace[i] == "@@layer") idx.Add(i);
        if (idx.Count == 0) return new List<string>(trace);
        var outp = new List<string>();
        for (int i = 0; i < idx[0]; i++) outp.Add(trace[i]);
        for (int i = idx[idx.Count - 1] + 1; i < trace.Count; i++) outp.Add(trace[i]);
        return outp;
    }

    public static List<string> Norm(IEnumerable<string> trace)
    {
        var outp = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in trace)
        {
            string l = ConcatRe.Replace(raw, "attempt to concatenate");
            l = MissingMethodRe.Replace(l, "attempt to call a nil value");
            l = LocRe.Replace(l, "");
            Match m = PureCallRe.Match(l);
            if (!m.Success) m = PureGetRe.Match(l);
            if (m.Success && PureMethods.Contains(m.Groups[1].Value)) continue;
            bool pure = l.StartsWith("get ", StringComparison.Ordinal) || PureNewRe.IsMatch(l) ||
                (l.Contains(":Create\" ", StringComparison.Ordinal) && l.Contains("TweenService:Create", StringComparison.Ordinal));
            if (pure)
            {
                if (!seen.Add(l)) continue;
            }
            else seen.Clear();
            outp.Add(l);
        }
        return outp;
    }

    public static List<string> UnorderReads(IReadOnlyList<string> trace)
    {
        var outp = new List<string>();
        var run = new List<string>();
        foreach (string l in trace)
        {
            if (IsPure(l))
            {
                run.Add(l);
                continue;
            }
            if (run.Count != 0 && l.StartsWith("error ", StringComparison.Ordinal)) run.Clear();
            if (run.Count != 0)
            {
                Match m = SetRe.Match(l);
                if (m.Success)
                {
                    string read = "get " + m.Groups[1].Value + " " + m.Groups[2].Value;
                    run.RemoveAll(x => x == read);
                }
                outp.AddRange(run.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal));
                run.Clear();
            }
            outp.Add(l);
        }
        if (run.Count != 0) outp.AddRange(run.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal));
        return outp;
    }

    public static bool IsPure(string l) => l.StartsWith("get ", StringComparison.Ordinal) || PureNewRe.IsMatch(l) || ArithRe.IsMatch(l);

    public static string ForErr(string l) => ForErrRe.Replace(l, "error \"invalid 'for'\"");

    public static (List<string> Main, List<string> Tail, bool Halted) SplitHalt(IReadOnlyList<string> t)
    {
        for (int i = 0; i < t.Count; i++)
            if (t[i] == "halt")
                return (Range(t, 0, i), Range(t, i + 1, t.Count - i - 1), true);
        return (new List<string>(t), new List<string>(), false);
    }

    public static byte[] HookedOriginal(byte[] origBytes, bool fuzz)
    {
        string src = Encoding.Latin1.GetString(origBytes);
        (string pre, string chunk) = SplitPrefix(src);
        Match m = EntryRe.Match(chunk);
        if (!m.Success) return origBytes;
        string a = m.Groups[1].Value;
        string b = m.Groups[2].Value;
        if (fuzz)
        {
            var r = new Regex(@"return\s*([A-Za-z_]\w*)\(\s*" + Regex.Escape(a) + @"\s*,\s*" + Regex.Escape(b) + @"\s*\)");
            Match mm = r.Match(chunk, m.Index + m.Length);
            if (mm.Success)
            {
                string name = mm.Groups[1].Value;
                chunk = chunk.Substring(0, mm.Index) + " " + name + "=__MVWRAPF(" + name + "," + a + ") " + chunk.Substring(mm.Index);
            }
        }
        chunk = chunk.Substring(0, m.Index + m.Length) + " __MVHOOK(" + a + "," + b + ",0) " + chunk.Substring(m.Index + m.Length);
        return Encoding.Latin1.GetBytes(pre + chunk);
    }

    public static HashSet<int> Ids(string text)
    {
        var result = new HashSet<int>();
        foreach (string part in text.Split(','))
            if (part.Length != 0 && int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v)) result.Add(v);
        return result;
    }

    public static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max);

    public static bool SamePrefix(IReadOnlyList<string> a, IReadOnlyList<string> b, int n)
    {
        for (int i = 0; i < n; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private static (string Prefix, string Chunk) SplitPrefix(string src)
    {
        Match m = ChunkRe.Match(src);
        return m.Success ? (src.Substring(0, m.Index), src.Substring(m.Index)) : ("", src);
    }

    private static string[] Split(string text, string marker, int count) => text.Split(new[] { marker }, count, StringSplitOptions.None);

    private static List<string> Range(IReadOnlyList<string> t, int start, int count)
    {
        var outp = new List<string>(count);
        for (int i = 0; i < count; i++) outp.Add(t[start + i]);
        return outp;
    }
}
