using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MoonVeil.Core.Verify;

internal static class Scenarios
{
    private static readonly Regex CompareStrRe = new(@"(?:==|~=)\s*""([^""\\\n]{1,40})""|""([^""\\\n]{1,40})""\s*(?:==|~=)");
    private static readonly Regex PlaceRe = new(@"(?:PlaceId|GameId)\s*[~=]=\s*(\d{3,})|(\d{3,})\s*[~=]=\s*game\.(?:PlaceId|GameId)");
    private static readonly Regex KeyRe = new(@"\[(\d{6,})\]\s*=");
    private static readonly Regex KeyCodeRe = new(@"Enum\.KeyCode\.([A-Za-z0-9]+)");
    private static readonly HashSet<string> TypeNames = new(StringComparer.Ordinal)
    {
        "string", "number", "table", "function", "boolean", "nil", "userdata", "Instance", "Vector3", "thread"
    };

    public static List<Scenario> For(byte[] newCode)
    {
        string code = Encoding.Latin1.GetString(newCode);
        var outp = new List<Scenario> { new(null, RemoteKind.None) };
        foreach (long pid in PlaceIds(newCode)) outp.Add(new Scenario(pid, RemoteKind.None));
        if (code.Contains("loadstring", StringComparison.Ordinal) && code.Contains("\"function\"", StringComparison.Ordinal))
            outp.Add(new Scenario(null, RemoteKind.Func));
        if (new[] { "request", "identifyexecutor", "hookfunction", "getgenv", "writefile", "readfile",
                "setclipboard", "gethui", "syn", "Drawing" }.Any(k => code.Contains(k, StringComparison.Ordinal)))
            outp.Add(new Scenario(null, RemoteKind.Bare));
        if ((code.Contains("shared.", StringComparison.Ordinal) || code.Contains("_G.", StringComparison.Ordinal)) &&
            code.Contains("loadstring", StringComparison.Ordinal))
            outp.Add(new Scenario(null, RemoteKind.Shared));
        if (code.Contains("Callback", StringComparison.Ordinal) || code.Contains("Func", StringComparison.Ordinal))
            foreach (string sv in ComparedStrings(newCode)) outp.Add(new Scenario(null, RemoteKind.Cb, null, sv));
        if (code.Contains("FindFirstChild", StringComparison.Ordinal) || code.Contains("WaitForChild", StringComparison.Ordinal))
            outp.Add(new Scenario(null, RemoteKind.Absent));
        var keys = new List<string>();
        foreach (Match m in KeyCodeRe.Matches(code))
        {
            string k = m.Groups[1].Value;
            if (!keys.Contains(k, StringComparer.Ordinal) && k != "Unknown") keys.Add(k);
        }
        if (keys.Count != 0 && (code.Contains("InputBegan", StringComparison.Ordinal) || code.Contains("InputEnded", StringComparison.Ordinal)))
            outp.Add(new Scenario(null, RemoteKind.Keys, keys.Take(3).ToArray()));
        return outp;
    }

    public static List<long> PlaceIds(byte[] codeBytes)
    {
        string code = Encoding.Latin1.GetString(codeBytes);
        var ids = new List<long>();
        if (!code.Contains("PlaceId", StringComparison.Ordinal) && !code.Contains("GameId", StringComparison.Ordinal)) return ids;
        foreach (Match m in PlaceRe.Matches(code))
        {
            string text = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long v) && !ids.Contains(v)) ids.Add(v);
        }
        if (code.Contains("[game.PlaceId]", StringComparison.Ordinal) || code.Contains("[game.GameId]", StringComparison.Ordinal))
            foreach (Match m in KeyRe.Matches(code))
                if (long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long v) && !ids.Contains(v)) ids.Add(v);
        return ids.Count <= 4 ? ids : ids.GetRange(0, 4);
    }

    public static List<string> ComparedStrings(byte[] codeBytes)
    {
        string code = Encoding.Latin1.GetString(codeBytes);
        var outp = new List<string>();
        foreach (Match m in CompareStrRe.Matches(code))
        {
            string v = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
            if (v.Length != 0 && !outp.Contains(v, StringComparer.Ordinal) && !v.StartsWith("Enum", StringComparison.Ordinal) &&
                !TypeNames.Contains(v)) outp.Add(v);
        }
        return outp.Count <= 3 ? outp : outp.GetRange(0, 3);
    }

    public static string Label(Scenario s)
    {
        if (s.Place.HasValue) return "PlaceId=" + s.Place.Value.ToString(CultureInfo.InvariantCulture);
        switch (s.Remote)
        {
            case RemoteKind.Shared: return "shared/_G fields provided by remote scripts";
            case RemoteKind.Absent: return "looked-up objects missing";
            case RemoteKind.Keys: return "keys pressed: " + string.Join(", ", s.Keys ?? Array.Empty<string>());
            case RemoteKind.Cb: return "UI callbacks receive " + PyRepr(s.Value ?? "");
            case RemoteKind.Bare: return "without executor functions";
            default: return "remote scripts return a function";
        }
    }

    public static string PyRepr(string s)
    {
        char quote = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var sb = new StringBuilder();
        sb.Append(quote);
        foreach (char c in s)
        {
            if (c == quote || c == '\\') sb.Append('\\').Append(c);
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c == '\t') sb.Append("\\t");
            else if (c < 32 || c == 127) sb.Append("\\x").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
            else sb.Append(c);
        }
        return sb.Append(quote).ToString();
    }
}
