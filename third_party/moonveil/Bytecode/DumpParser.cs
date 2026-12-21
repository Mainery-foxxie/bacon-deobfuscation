using System.Globalization;
using System.Text;
using MoonVeil.Core;

namespace MoonVeil.Core.Bytecode;

internal sealed class DumpRef
{
    public string Kind { get; }
    public int Id { get; }
    public DumpRef(string kind, int id) { Kind = kind; Id = id; }
    public override string ToString() => "<" + Kind + Id.ToString(CultureInfo.InvariantCulture) + ">";
}

public static class DumpParser
{
    public static List<PyMap> ParseLayers(string text)
    {
        const string marker = "@@MVDUMP_BEGIN";
        string[] parts = text.Split(marker, StringSplitOptions.None);
        List<PyMap> layers = new();
        for (int i = 1; i < parts.Length; i++)
        {
            (object? root, _, _) = Parse(marker + parts[i]);
            if (root is PyMap m) layers.Add(m);
        }
        return layers;
    }

    public static (object? Root, object? Extra, Dictionary<int, PyMap> Tables) Parse(string text)
    {
        int a = text.IndexOf("@@MVDUMP_BEGIN", StringComparison.Ordinal);
        int b = text.IndexOf("@@MVDUMP_END", StringComparison.Ordinal);
        if (a < 0 || b < 0) throw new ArgumentException("missing dump markers");
        List<string> lines = SplitLines(text[a..b]);
        Dictionary<int, PyMap> raw = new();
        object? root = null;
        object? extra = null;
        for (int i = 1; i < lines.Count; i++)
        {
            string ln = lines[i];
            if (ln.StartsWith("R ", StringComparison.Ordinal)) root = Val(ln[2..]);
            else if (ln.StartsWith("X ", StringComparison.Ordinal)) extra = Val(ln[2..]);
            else if (ln.StartsWith("T ", StringComparison.Ordinal))
            {
                string[] parts = ln.Split(' ');
                int tid = int.Parse(parts[1], CultureInfo.InvariantCulture);
                PyMap d = new();
                for (int j = 2; j < parts.Length; j++)
                {
                    int eq = parts[j].IndexOf('=');
                    if (eq < 0) throw new ArgumentException("bad table entry");
                    d.Set(Val(parts[j][..eq])!, Val(parts[j][(eq + 1)..])!);
                }
                raw[tid] = d;
            }
        }
        Dictionary<int, PyMap> tables = new();
        foreach (int tid in raw.Keys) tables[tid] = new PyMap();
        object? Res(object? v) => v is DumpRef r && r.Kind == "t" ? tables[r.Id] : v;
        foreach ((int tid, PyMap d) in raw)
        {
            PyMap o = tables[tid];
            for (int i = 0; i < d.Count; i++)
            {
                object? k = d.Keys[i];
                o.Set(k is DumpRef ? k! : Res(k)!, Res(d.Values[i])!);
            }
        }
        return (Res(root), Res(extra), tables);
    }

    private static object? Val(string tok)
    {
        char c = tok[0];
        string r = tok[1..];
        switch (c)
        {
            case 'z': return null;
            case 'T': return true;
            case 'F': return false;
            case 'n':
                if (r == "nan") return double.NaN;
                if (r == "inf") return double.PositiveInfinity;
                if (r == "-inf") return double.NegativeInfinity;
                if (r.Contains('.') || r.Contains('e') || r.Contains('E'))
                    return double.Parse(r, NumberStyles.Float, CultureInfo.InvariantCulture);
                if (long.TryParse(r, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v)) return v;
                return double.Parse(r, NumberStyles.Float, CultureInfo.InvariantCulture);
            case 's': return Encoding.Latin1.GetString(Hex(r));
            case 't': return new DumpRef("t", int.Parse(r, CultureInfo.InvariantCulture));
            case 'f': return new DumpRef("f", int.Parse(r, CultureInfo.InvariantCulture));
            default: return new DumpRef("u", 0);
        }
    }

    private static byte[] Hex(string r)
    {
        StringBuilder sb = new(r.Length);
        foreach (char c in r)
            if (c is not (' ' or '\t' or '\n' or '\r' or '\v' or '\f')) sb.Append(c);
        return Convert.FromHexString(sb.ToString());
    }

    private static List<string> SplitLines(string s)
    {
        List<string> res = new();
        int start = 0;
        for (int i = 0; i < s.Length; i++)
        {
            int step = Break(s[i]) ? 1 : 0;
            if (step == 0) continue;
            if (s[i] == '\r' && i + 1 < s.Length && s[i + 1] == '\n') step = 2;
            res.Add(s[start..i]);
            i += step - 1;
            start = i + 1;
        }
        if (start < s.Length) res.Add(s[start..]);
        return res;
    }

    private static bool Break(char c) => c is '\n' or '\r' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\x85' or '\u2028' or '\u2029';
}
