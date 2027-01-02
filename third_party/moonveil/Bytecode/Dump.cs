using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MoonVeil.Core;
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Bytecode;

public static class Dump
{
    private static readonly Regex EntryRe = new(@"(?:=\(function|local function [A-Za-z_]\w*)\(([A-Za-z_]\w*),([A-Za-z_]\w*)\)\1=([A-Za-z_]\w*)\(\1\)");
    private static readonly Regex ChunkRe = new(@"local\s+[\w,\s]+=\s*(?:type|getmetatable|pairs|bit32\s*\.\s*bxor)(?:\s*,\s*(?:type|getmetatable|pairs|bit32\s*\.\s*bxor)){3}");

    public static (string Pre, string Chunk) Split(string src)
    {
        Match m = ChunkRe.Match(src);
        if (!m.Success) return ("", src);
        string pre = src[..m.Index];
        string chunk = src[m.Index..];
        // A wrapper such as `if game.GameId ~= 123 then ... end` leaves its opener in Pre and its
        // closing `end` in Chunk. Trim as many trailing closers as Pre leaves open so the chunk
        // parses on its own (the wrapper is dropped with the unparseable prefix anyway).
        int open = 0;
        try
        {
            foreach (Token t in LuaLexer.Tokenize(pre))
            {
                if (t.Type != TokenType.Kw) continue;
                if (t.Text is "function" or "if" or "do" or "repeat") open++;
                else if (t.Text is "end" or "until") open--;
            }
            if (open > 0)
            {
                List<Token> toks = LuaLexer.Tokenize(chunk);
                for (int i = toks.Count - 1; i >= 0 && open > 0; i--)
                {
                    if (toks[i].Type != TokenType.Kw) continue;
                    if (toks[i].Text is not ("end" or "until")) continue;
                    chunk = chunk[..toks[i].Pos];
                    open--;
                }
            }
        }
        catch (LuaSyntaxError)
        {
        }
        return (pre, chunk);
    }

    public static bool HasEntry(string chunk) => EntryRe.IsMatch(chunk);

    public static string? Patch(string src, int which)
    {
        (_, string chunk) = Split(src);
        Match m = EntryRe.Match(chunk);
        if (!m.Success) return null;
        string a = m.Groups[1].Value;
        string b = m.Groups[2].Value;
        string hook = " __MVHOOK(" + a + "," + b + "," + which.ToString(CultureInfo.InvariantCulture) + ") ";
        int end = m.Index + m.Length;
        return chunk[..end] + hook + chunk[end..];
    }

    public static (int Count, string Err) Run(string path, string workdir, int maxLayers = 6, int timeout = 60)
    {
        string src = ReadLatin1(path);
        string? p = Patch(src, maxLayers);
        if (p is null) return (-1, "no entry");
        string pre = ReadLatin1(Prelude());
        string name = Path.GetFileNameWithoutExtension(path);
        Directory.CreateDirectory(workdir);
        string scr = Path.Combine(workdir, name + ".dump.luau");
        File.WriteAllBytes(scr, Bytes(pre + "\n" + p));
        using Process proc = new();
        proc.StartInfo.FileName = Luau.Exe;
        proc.StartInfo.ArgumentList.Add(scr);
        proc.StartInfo.UseShellExecute = false;
        proc.StartInfo.CreateNoWindow = true;
        proc.StartInfo.RedirectStandardOutput = true;
        proc.StartInfo.RedirectStandardError = true;
        proc.Start();
        using MemoryStream ob = new();
        using MemoryStream eb = new();
        Task ot = proc.StandardOutput.BaseStream.CopyToAsync(ob);
        Task et = proc.StandardError.BaseStream.CopyToAsync(eb);
        bool timedOut = !proc.WaitForExit((int)Math.Min((long)timeout * 1000, int.MaxValue));
        if (timedOut)
        {
            try { proc.Kill(true); } catch (InvalidOperationException) { }
            proc.WaitForExit();
        }
        Task.WaitAll(ot, et);
        string outText = Encoding.Latin1.GetString(ob.ToArray());
        string errText = timedOut ? "TIMEOUT" : Encoding.Latin1.GetString(eb.ToArray());
        File.WriteAllBytes(Path.Combine(workdir, name + ".dump.txt"), Bytes(outText));
        string err = errText.Trim();
        int nl = err.IndexOf('\n');
        if (nl >= 0) err = err[..nl];
        if (err.Length > 160) err = err[..160];
        return (Count(outText, "@@MVDUMP_END"), err);
    }

    private static string ReadLatin1(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Encoding.Latin1.GetString(bytes, start, bytes.Length - start).Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private static byte[] Bytes(string s) => Encoding.Latin1.GetBytes(s.Replace("\n", Environment.NewLine));

    public static string Prelude()
    {
        string[] roots = { AppContext.BaseDirectory, Path.GetDirectoryName(typeof(Dump).Assembly.Location) ?? "" };
        foreach (string root in roots)
        {
            string dir = root;
            while (true)
            {
                string p = Path.Combine(dir, "dump_prelude.luau");
                if (File.Exists(p)) return p;
                p = Path.Combine(dir, "MoonVeil", "dump_prelude.luau");
                if (File.Exists(p)) return p;
                string? up = Path.GetDirectoryName(dir);
                if (up is null || up == dir) break;
                dir = up;
            }
        }
        throw new FileNotFoundException("dump_prelude.luau");
    }

    private static int Count(string s, string pat)
    {
        int n = 0;
        for (int i = s.IndexOf(pat, StringComparison.Ordinal); i >= 0; i = s.IndexOf(pat, i + pat.Length, StringComparison.Ordinal)) n++;
        return n;
    }
}
