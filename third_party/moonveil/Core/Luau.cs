namespace MoonVeil.Core;

public static class Luau
{
    public static string Exe { get; } = Find();

    private static string Find()
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (path is null) return "luau";
        string current = Directory.GetCurrentDirectory();
        string[] exts = OperatingSystem.IsWindows() ? new[] { "", ".exe" } : new[] { "" };
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (dir.Length == 0) continue;
            try
            {
                if (Path.GetFullPath(dir).Equals(current, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) continue;
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (string ext in exts)
            {
                string candidate = Path.Combine(dir, "luau" + ext);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return "luau";
    }
}
