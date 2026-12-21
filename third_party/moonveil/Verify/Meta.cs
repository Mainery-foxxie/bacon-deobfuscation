using System.Globalization;
using System.Text.Json;

namespace MoonVeil.Core.Verify;

internal sealed record VerifyResult(string Status, string Detail);

internal sealed record SampleMeta(string? Status, string? Mode, string? Version, int Layers, string[] Notes,
    string[] Invalid, string? Error, int[] FuzzIds, bool HasProtoKey, string ProtoKeyLiteral)
{
    public static readonly SampleMeta Empty = new(null, null, null, 0, Array.Empty<string>(), Array.Empty<string>(), null,
        Array.Empty<int>(), false, "");
}

internal static class Meta
{
    public static SampleMeta Read(string metaDir, string baseName)
    {
        string path = Path.Combine(metaDir, baseName + ".json");
        if (!File.Exists(path)) return SampleMeta.Empty;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = doc.RootElement;
        int layers = GetInt(root, "layers");
        string[] notes = GetStrings(root, "notes");
        string[] invalid = GetStrings(root, "invalid");
        int[] fuzzIds = GetInts(root, "fuzz_ids");
        bool hasKey = root.TryGetProperty("proto_key", out JsonElement key) && key.ValueKind != JsonValueKind.Null;
        return new SampleMeta(GetString(root, "status"), GetString(root, "mode"), GetString(root, "version"),
            layers, notes, invalid, GetString(root, "error"), fuzzIds, hasKey, hasKey ? Literal(key) : "");
    }

    public static string Literal(JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String: return "\"" + e.GetString() + "\"";
            case JsonValueKind.Number:
                if (e.TryGetInt64(out long v)) return v.ToString(CultureInfo.InvariantCulture);
                double d = e.GetDouble();
                if (d == Math.Floor(d) && d >= long.MinValue && d <= long.MaxValue)
                    return ((long)d).ToString(CultureInfo.InvariantCulture);
                return d.ToString(CultureInfo.InvariantCulture);
            case JsonValueKind.True: return "True";
            case JsonValueKind.False: return "False";
            case JsonValueKind.Null: return "None";
            default: return e.GetRawText();
        }
    }

    public static List<KeyValuePair<string, VerifyResult>> ReadVerify(string metaDir)
    {
        string path = Path.Combine(metaDir, "verify.json");
        var result = new List<KeyValuePair<string, VerifyResult>>();
        if (!File.Exists(path)) return result;
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        foreach (JsonProperty p in doc.RootElement.EnumerateObject())
        {
            string status = p.Value.TryGetProperty("status", out JsonElement s) ? s.GetString() ?? "" : "";
            string detail = p.Value.TryGetProperty("detail", out JsonElement d) ? d.GetString() ?? "" : "";
            result.Add(new KeyValuePair<string, VerifyResult>(p.Name, new VerifyResult(status, detail)));
        }
        return result;
    }

    public static void WriteVerify(string metaDir, IReadOnlyList<KeyValuePair<string, VerifyResult>> results)
    {
        Directory.CreateDirectory(metaDir);
        using var stream = File.Create(Path.Combine(metaDir, "verify.json"));
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, IndentSize = 1 });
        writer.WriteStartObject();
        foreach (KeyValuePair<string, VerifyResult> kv in results)
        {
            writer.WriteStartObject(kv.Key);
            writer.WriteString("status", kv.Value.Status);
            writer.WriteString("detail", kv.Value.Detail);
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
        writer.Flush();
        stream.WriteByte((byte)'\n');
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static int GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement e) && e.TryGetInt32(out int v) ? v : 0;

    private static string[] GetStrings(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement e) || e.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        return e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToArray();
    }

    private static int[] GetInts(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement e) || e.ValueKind != JsonValueKind.Array) return Array.Empty<int>();
        return e.EnumerateArray().Where(x => x.TryGetInt32(out _)).Select(x => x.GetInt32()).ToArray();
    }
}
