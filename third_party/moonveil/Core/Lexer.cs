#nullable enable
using System.Globalization;
using System.Numerics;
using System.Text;

namespace MoonVeil.Core.Ast;

public enum TokenType
{
    Name,
    Kw,
    Number,
    String,
    Op,
    Interp,
    Eof
}

public readonly struct InterpPart
{
    public readonly bool IsExpr;
    public readonly string Text;

    public InterpPart(bool isExpr, string text)
    {
        IsExpr = isExpr;
        Text = text;
    }
}

public sealed class Token
{
    public TokenType Type;
    public string? Text;
    public object? Value;
    public int Pos;

    public Token(TokenType type, string? text, object? value, int pos)
    {
        Type = type;
        Text = text;
        Value = value;
        Pos = pos;
    }
}

public sealed class LuaSyntaxError : Exception
{
    public LuaSyntaxError(string message) : base(message) { }
}

public static class LuaLexer
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if",
        "in", "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while"
    };

    private static readonly string[] Operators =
    {
        "...", "..=", "//=", "..", "==", "~=", "<=", ">=", "::", "+=", "-=", "*=", "/=", "%=",
        "^=", "//", "->", "-", "+", "*", "/", "%", "^", "#", "<", ">", "=", "(", ")", "{", "}",
        "[", "]", ";", ":", ",", ".", "?", "|", "&", "~", "`"
    };

    private static readonly char[] EscapeChars =
    {
        'n', 't', 'r', 'a', 'b', 'f', 'v', '\\', '"', '\'', '\n'
    };

    private static readonly string[] EscapeValues =
    {
        "\n", "\t", "\r", "\a", "\b", "\f", "\v", "\\", "\"", "'", "\n"
    };

    public static List<Token> Tokenize(string src)
    {
        var toks = new List<Token>();
        int n = src.Length;
        int pos = 0;
        if (n > 0 && src[0] == '#')
        {
            int nl = src.IndexOf('\n');
            pos = nl < 0 ? n : nl;
        }

        while (pos < n)
        {
            char c = src[pos];
            if (c == '`')
            {
                var parts = ReadInterpolatedString(src, pos, out int pos2);
                toks.Add(new Token(TokenType.Interp, null, parts, pos));
                pos = pos2;
                continue;
            }

            if (IsSpace(c))
            {
                pos++;
                while (pos < n && IsSpace(src[pos])) pos++;
                continue;
            }

            if (c == '-' && pos + 1 < n && src[pos + 1] == '-')
            {
                int p = pos + 2;
                int limit = Math.Min(n, p + 100);
                if (p < limit && src[p] == '[')
                {
                    int q = p + 1;
                    while (q < limit && src[q] == '=') q++;
                    if (q < limit && src[q] == '[')
                    {
                        string close = "]" + new string('=', q - p - 1) + "]";
                        int e = src.IndexOf(close, q + 1, StringComparison.Ordinal);
                        pos = e < 0 ? n : e + close.Length;
                        continue;
                    }
                }
                int nl = src.IndexOf('\n', p);
                pos = nl < 0 ? n : nl + 1;
                continue;
            }

            if (IsNameStart(c))
            {
                int start = pos++;
                while (pos < n && IsNamePart(src[pos])) pos++;
                string v = src.Substring(start, pos - start);
                toks.Add(new Token(Keywords.Contains(v) ? TokenType.Kw : TokenType.Name, v, null, start));
                continue;
            }

            int numLen = MatchNumber(src, pos);
            if (numLen > 0)
            {
                string text = src.Substring(pos, numLen);
                toks.Add(new Token(TokenType.Number, text, ParseNumber(text), pos));
                pos += numLen;
                continue;
            }

            if (c == '[')
            {
                int q = pos + 1;
                while (q < n && src[q] == '=') q++;
                if (q < n && src[q] == '[')
                {
                    int level = q - pos - 1;
                    string close = "]" + new string('=', level) + "]";
                    int start = q + 1;
                    int e = src.IndexOf(close, start, StringComparison.Ordinal);
                    if (e < 0) throw new LuaSyntaxError("unfinished long string");
                    StringBuilder rawBuf = new();
                    AppendRaw(rawBuf, src, start, e - start);
                    string s = rawBuf.ToString();
                    if (s.StartsWith("\r\n", StringComparison.Ordinal)) s = s.Substring(2);
                    else if (s.StartsWith("\n", StringComparison.Ordinal)) s = s.Substring(1);
                    toks.Add(new Token(TokenType.String, null, s, pos));
                    pos = e + close.Length;
                    continue;
                }
            }

            if (c == '"' || c == '\'')
            {
                var pair = ReadShortString(src, pos + 1, c);
                toks.Add(new Token(TokenType.String, null, pair.Value, pos));
                pos = pair.End;
                continue;
            }

            string? op = MatchOperator(src, pos);
            if (op is not null)
            {
                toks.Add(new Token(TokenType.Op, op, null, pos));
                pos += op.Length;
                continue;
            }

            throw new LuaSyntaxError($"unexpected char '{c}' at {pos}");
        }

        toks.Add(new Token(TokenType.Eof, null, null, n));
        return toks;
    }

    private static bool IsSpace(char c) =>
        c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\f' || c == '\v';

    private static bool IsNameStart(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_';

    private static bool IsNamePart(char c) => IsNameStart(c) || (c >= '0' && c <= '9');

    private static bool IsHex(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static bool IsDigit(char c) => c >= '0' && c <= '9';

    private static string? MatchOperator(string src, int pos)
    {
        for (int k = 0; k < Operators.Length; k++)
        {
            string op = Operators[k];
            if (pos + op.Length <= src.Length &&
                string.CompareOrdinal(src, pos, op, 0, op.Length) == 0)
                return op;
        }
        return null;
    }

    private static int MatchNumber(string src, int pos)
    {
        int n = src.Length;
        if (pos + 2 <= n && src[pos] == '0' && (src[pos + 1] == 'x' || src[pos + 1] == 'X'))
        {
            int i = pos + 2;
            while (i < n && (IsHex(src[i]) || src[i] == '_')) i++;
            if (i < n && src[i] == '.')
            {
                i++;
                while (i < n && (IsHex(src[i]) || src[i] == '_')) i++;
            }
            if (i < n && (src[i] == 'p' || src[i] == 'P'))
            {
                int j = i + 1;
                if (j < n && (src[j] == '+' || src[j] == '-')) j++;
                int ds = j;
                while (j < n && IsDigit(src[j])) j++;
                if (j > ds) i = j;
            }
            return i - pos;
        }
        if (pos + 2 <= n && src[pos] == '0' && (src[pos + 1] == 'b' || src[pos + 1] == 'B'))
        {
            int i = pos + 2;
            while (i < n && (src[i] == '0' || src[i] == '1' || src[i] == '_')) i++;
            if (i > pos + 2) return i - pos;
        }
        if (pos < n && IsDigit(src[pos]))
        {
            int i = pos + 1;
            while (i < n && (IsDigit(src[i]) || src[i] == '_')) i++;
            if (i < n && src[i] == '.')
            {
                i++;
                while (i < n && (IsDigit(src[i]) || src[i] == '_')) i++;
            }
            if (i < n && (src[i] == 'e' || src[i] == 'E'))
            {
                int j = i + 1;
                if (j < n && (src[j] == '+' || src[j] == '-')) j++;
                int ds = j;
                while (j < n && IsDigit(src[j])) j++;
                if (j > ds) i = j;
            }
            return i - pos;
        }
        if (pos + 1 < n && src[pos] == '.' && IsDigit(src[pos + 1]))
        {
            int i = pos + 2;
            while (i < n && (IsDigit(src[i]) || src[i] == '_')) i++;
            if (i < n && (src[i] == 'e' || src[i] == 'E'))
            {
                int j = i + 1;
                if (j < n && (src[j] == '+' || src[j] == '-')) j++;
                int ds = j;
                while (j < n && IsDigit(src[j])) j++;
                if (j > ds) i = j;
            }
            return i - pos;
        }
        return 0;
    }

    public static object ParseNumber(string text)
    {
        string t = text.Replace("_", "");
        string tl = t.ToLowerInvariant();
        if (tl.StartsWith("0b", StringComparison.Ordinal))
        {
            BigInteger v = BigInteger.Zero;
            for (int i = 2; i < tl.Length; i++)
            {
                if (tl[i] != '0' && tl[i] != '1')
                    throw new LuaSyntaxError("invalid binary literal");
                v = (v << 1) + (tl[i] == '1' ? BigInteger.One : BigInteger.Zero);
            }
            return Shrink(v);
        }
        if (tl.StartsWith("0x", StringComparison.Ordinal))
        {
            if (tl.Contains('.') || tl.Contains('p'))
                return ParseHexFloat(tl);
            BigInteger v = BigInteger.Zero;
            for (int i = 2; i < tl.Length; i++)
            {
                int d = HexValue(tl[i]);
                if (d < 0) throw new LuaSyntaxError("invalid hex literal");
                v = (v << 4) + d;
            }
            return Shrink(v);
        }
        if (tl.Contains('.') || tl.Contains('e'))
            return double.Parse(tl, NumberStyles.Float, CultureInfo.InvariantCulture);
        return Shrink(BigInteger.Parse(tl, CultureInfo.InvariantCulture));
    }

    private static object Shrink(BigInteger v)
    {
        if (v >= long.MinValue && v <= long.MaxValue) return (long)v;
        return v;
    }

    private static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        return -1;
    }

    private static double ParseHexFloat(string tl)
    {
        int p = tl.IndexOf('p');
        string mant = p < 0 ? tl.Substring(2) : tl.Substring(2, p - 2);
        int exp = 0;
        if (p >= 0)
            exp = int.Parse(tl.Substring(p + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        int dot = mant.IndexOf('.');
        string digits = dot < 0 ? mant : mant.Remove(dot, 1);
        int fracDigits = dot < 0 ? 0 : mant.Length - dot - 1;
        BigInteger m = BigInteger.Zero;
        for (int i = 0; i < digits.Length; i++)
        {
            int d = HexValue(digits[i]);
            if (d < 0) throw new LuaSyntaxError("invalid hex float");
            m = (m << 4) + d;
        }
        double md = (double)m;
        return Math.ScaleB(md, exp - 4 * fracDigits);
    }

    public static (string Value, int End) ReadShortString(string src, int pos, char q)
    {
        var outBuf = new StringBuilder();
        int i = pos;
        int n = src.Length;
        while (true)
        {
            if (i >= n) throw new LuaSyntaxError("unfinished string");
            char c = src[i];
            if (c == q) return (outBuf.ToString(), i + 1);
            if (c == '\n') throw new LuaSyntaxError("unfinished string");
            if (c != '\\')
            {
                int j = i;
                while (j < n && src[j] != q && src[j] != '\\' && src[j] != '\n') j++;
                AppendRaw(outBuf, src, i, j - i);
                i = j;
                continue;
            }

            i++;
            if (i >= n) throw new LuaSyntaxError("unfinished string");
            c = src[i];
            int ei = Array.IndexOf(EscapeChars, c);
            if (ei >= 0)
            {
                outBuf.Append(EscapeValues[ei]);
                i++;
            }
            else if (c == '\r')
            {
                outBuf.Append('\n');
                i++;
                if (i < n && src[i] == '\n') i++;
            }
            else if (c == 'x')
            {
                if (i + 2 >= n) throw new LuaSyntaxError("invalid escape \\x");
                outBuf.Append((char)Convert.ToInt32(src.Substring(i + 1, 2), 16));
                i += 3;
            }
            else if (c == 'z')
            {
                i++;
                while (i < n && IsSpace(src[i])) i++;
            }
            else if (c == 'u')
            {
                int close = src.IndexOf('}', i);
                if (close < 0) throw new LuaSyntaxError("invalid escape \\u");
                int cp = Convert.ToInt32(src.Substring(i + 2, close - i - 2), 16);
                AppendUtf8BytesAsLatin1(outBuf, cp);
                i = close + 1;
            }
            else if (IsDigit(c))
            {
                int j = i;
                while (j < n && j < i + 3 && IsDigit(src[j])) j++;
                int val = int.Parse(src.Substring(i, j - i), CultureInfo.InvariantCulture) & 0xFF;
                outBuf.Append((char)val);
                i = j;
            }
            else
            {
                throw new LuaSyntaxError($"invalid escape \\{c}");
            }
        }
    }

    private static void AppendRaw(StringBuilder sb, string src, int start, int count)
    {
        for (int i = start; i < start + count; i++)
        {
            char c = src[i];
            if (c <= 255) sb.Append(c);
            else if (char.IsHighSurrogate(c) && i + 1 < start + count && char.IsLowSurrogate(src[i + 1]))
            {
                AppendUtf8BytesAsLatin1(sb, char.ConvertToUtf32(c, src[i + 1]));
                i++;
            }
            else AppendUtf8BytesAsLatin1(sb, c);
        }
    }

    private static void AppendUtf8BytesAsLatin1(StringBuilder sb, int cp)
    {
        if (cp >= 0xD800 && cp <= 0xDFFF)
        {
            sb.Append((char)(0xE0 | (cp >> 12)));
            sb.Append((char)(0x80 | ((cp >> 6) & 0x3F)));
            sb.Append((char)(0x80 | (cp & 0x3F)));
            return;
        }
        string s = char.ConvertFromUtf32(cp);
        byte[] bytes = Encoding.UTF8.GetBytes(s);
        for (int i = 0; i < bytes.Length; i++) sb.Append((char)bytes[i]);
    }

    private static List<InterpPart> ReadInterpolatedString(string src, int pos, out int endPos)
    {
        var parts = new List<InterpPart>();
        int i = pos + 1;
        int n = src.Length;
        var seg = new StringBuilder();
        while (true)
        {
            if (i >= n) throw new LuaSyntaxError("unfinished interpolated string");
            char c = src[i];
            if (c == '`' || c == '{')
            {
                string raw = seg.ToString();
                if (raw.Length > 0)
                {
                    var decoded = ReadShortString(raw + '\0', 0, '\0');
                    parts.Add(new InterpPart(false, decoded.Value));
                }
                seg.Clear();
                if (c == '`')
                {
                    endPos = i + 1;
                    return parts;
                }
                int depth = 1;
                int j = i + 1;
                while (j < n && depth > 0)
                {
                    char d = src[j];
                    if (d == '"' || d == '\'')
                    {
                        var skipped = ReadShortString(src, j + 1, d);
                        j = skipped.End;
                        continue;
                    }
                    if (d == '{') depth++;
                    else if (d == '}') depth--;
                    j++;
                }
                if (depth > 0) throw new LuaSyntaxError("unfinished interpolation");
                parts.Add(new InterpPart(true, src.Substring(i + 1, j - i - 2)));
                i = j;
                continue;
            }
            if (c == '\\' && i + 1 < n && (src[i + 1] == '{' || src[i + 1] == '`'))
            {
                seg.Append(src[i + 1]);
                i += 2;
                continue;
            }
            if (c == '\\' && i + 1 < n)
            {
                seg.Append(c).Append(src[i + 1]);
                i += 2;
                continue;
            }
            if (c == '\n') throw new LuaSyntaxError("unfinished interpolated string");
            seg.Append(c);
            i++;
        }
    }
}
