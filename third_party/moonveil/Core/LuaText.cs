#nullable enable
using System.Globalization;
using System.Numerics;
using System.Text;
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Rendering;

public static class LuaText
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly UTF8Encoding LooseUtf8 = new(false, false);

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if",
        "in", "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while"
    };

    public static bool IsIdent(string? s)
    {
        if (s is null || s.Length == 0) return false;
        char c = s[0];
        if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '_')) return false;
        for (int i = 1; i < s.Length; i++)
        {
            char d = s[i];
            if (!((d >= 'A' && d <= 'Z') || (d >= 'a' && d <= 'z') || (d >= '0' && d <= '9') || d == '_'))
                return false;
        }
        return !Keywords.Contains(s);
    }

    public static int PyLen(string s)
    {
        int count = 0;
        for (int i = 0; i < s.Length; i++)
        {
            count++;
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
        }
        return count;
    }

    public static int ExpandTabWidth(string s)
    {
        int col = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '\t') col += 4 - (col % 4);
            else if (c == '\n' || c == '\r') col = 0;
            else col++;
        }
        return col;
    }

    public static string LongBracket(string s)
    {
        int level = 0;
        while (true)
        {
            string close = "]" + new string('=', level) + "]";
            if (!s.Contains(close, StringComparison.Ordinal)) break;
            level++;
        }
        string eq = new string('=', level);
        return "[" + eq + "[\n" + s + "]" + eq + "]";
    }

    public static string? SourceStringLiteral(string s)
    {
        int newlines = 0;
        for (int i = 0; i < s.Length; i++) if (s[i] == '\n') newlines++;
        if (newlines < 1 || PyLen(s) < 48) return null;

        byte[] raw = new byte[s.Length];
        for (int i = 0; i < s.Length; i++) raw[i] = (byte)s[i];
        string utf8;
        try { utf8 = StrictUtf8.GetString(raw); }
        catch (DecoderFallbackException) { return null; }

        List<Stat> chunk;
        try { chunk = LuaParser.Parse(s); }
        catch (LuaSyntaxError) { return null; }

        foreach (var st in AstOps.WalkBlock(chunk))
        {
            switch (st)
            {
                case Assign or Local or LocalFunction or FunctionStat or If or While or Repeat
                    or NumFor or GenFor or Do or Return:
                    return LongBracket(s);
            }
        }
        return null;
    }

    public static string QuoteString(string s)
    {
        byte[] raw = new byte[s.Length];
        for (int i = 0; i < s.Length; i++) raw[i] = (byte)s[i];
        string text;
        bool utf8Ok;
        try
        {
            text = StrictUtf8.GetString(raw);
            utf8Ok = true;
        }
        catch (DecoderFallbackException)
        {
            text = s;
            utf8Ok = false;
        }

        char q = text.IndexOf('"') >= 0 && text.IndexOf('\'') < 0 ? '\'' : '"';
        int[] cps = ToCodePoints(text);
        var sb = new StringBuilder();
        sb.Append(q);
        for (int idx = 0; idx < cps.Length; idx++)
        {
            int o = cps[idx];
            string ch = char.ConvertFromUtf32(o);
            bool digitNext = idx + 1 < cps.Length && IsDigitCp(cps[idx + 1]);
            if (o == q)
            {
                sb.Append('\\').Append(q);
            }
            else if (o == '\\')
            {
                sb.Append("\\\\");
            }
            else if (o == '\n')
            {
                sb.Append("\\n");
            }
            else if (o == '\t')
            {
                sb.Append("\\t");
            }
            else if (o == '\r')
            {
                sb.Append("\\r");
            }
            else if (o < 32 || o == 127)
            {
                sb.Append('\\').Append(digitNext ? o.ToString("D3", CultureInfo.InvariantCulture)
                                                 : o.ToString(CultureInfo.InvariantCulture));
            }
            else if (o >= 128 && !utf8Ok)
            {
                sb.Append('\\').Append(digitNext ? o.ToString("D3", CultureInfo.InvariantCulture)
                                                 : o.ToString(CultureInfo.InvariantCulture));
            }
            else if (o >= 128 && (o < 0xA0 || o == 0x2028 || o == 0x2029 || o == 0xFEFF ||
                                  (o >= 0xD800 && o < 0xE000)))
            {
                var bytes = Utf8Bytes(o);
                for (int j = 0; j < bytes.Count; j++)
                {
                    int b = bytes[j];
                    bool last = j == bytes.Count - 1;
                    sb.Append('\\').Append(last && digitNext ? b.ToString("D3", CultureInfo.InvariantCulture)
                                                            : b.ToString(CultureInfo.InvariantCulture));
                }
            }
            else
            {
                sb.Append(ch);
            }
        }
        sb.Append(q);
        return sb.ToString();
    }

    private static int[] ToCodePoints(string s)
    {
        var result = new List<int>(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                result.Add(char.ConvertToUtf32(s[i], s[i + 1]));
                i++;
            }
            else result.Add(s[i]);
        }
        return result.ToArray();
    }

    private static bool IsDigitCp(int cp)
    {
        if (cp >= '0' && cp <= '9') return true;
        string s = char.ConvertFromUtf32(cp);
        var cat = CharUnicodeInfo.GetUnicodeCategory(s, 0);
        return cat == UnicodeCategory.DecimalDigitNumber;
    }

    private static List<int> Utf8Bytes(int cp)
    {
        var result = new List<int>(4);
        if (cp >= 0xD800 && cp <= 0xDFFF)
        {
            result.Add(0xE0 | (cp >> 12));
            result.Add(0x80 | ((cp >> 6) & 0x3F));
            result.Add(0x80 | (cp & 0x3F));
            return result;
        }
        byte[] bytes = LooseUtf8.GetBytes(char.ConvertFromUtf32(cp));
        for (int i = 0; i < bytes.Length; i++) result.Add(bytes[i]);
        return result;
    }

    public static string FormatNumber(object v)
    {
        if (v is bool b) v = b ? 1 : 0;
        if (v is long l) return l.ToString(CultureInfo.InvariantCulture);
        if (v is int i) return i.ToString(CultureInfo.InvariantCulture);
        if (v is BigInteger bi) return bi.ToString(CultureInfo.InvariantCulture);
        if (v is double d) return FormatDouble(d);
        if (v is float f) return FormatDouble(f);
        if (v is decimal dec) return dec.ToString(CultureInfo.InvariantCulture);
        if (v is ulong ul) return ul.ToString(CultureInfo.InvariantCulture);
        if (v is uint ui) return ui.ToString(CultureInfo.InvariantCulture);
        return v.ToString() ?? "";
    }

    private static string FormatDouble(double v)
    {
        if (double.IsNaN(v)) return "(0/0)";
        if (double.IsPositiveInfinity(v)) return "math.huge";
        if (double.IsNegativeInfinity(v)) return "-math.huge";
        if (v == Math.Floor(v) && Math.Abs(v) < 9223372036854775808.0)
        {
            if (v == 0.0 && IsNegativeZero(v)) return "-0";
            return ((long)v).ToString(CultureInfo.InvariantCulture);
        }
        string r = PyRepr(v);
        if (r.IndexOf('e') >= 0 || r.IndexOf('E') >= 0)
        {
            string g = PyG17(v);
            if (double.TryParse(g, NumberStyles.Float, CultureInfo.InvariantCulture, out double back) && back == v)
                r = g;
        }
        return r;
    }

    public static bool IsNegativeZero(double d) => d == 0.0 && 1.0 / d < 0.0;

    public static string PyRepr(double v) =>
        FormatFloat(v.ToString("R", CultureInfo.InvariantCulture), -4, 16, false, true);

    public static string PyG17(double v) =>
        FormatFloat(v.ToString("G17", CultureInfo.InvariantCulture), -4, 17, true, false);

    private static string FormatFloat(string s, int sciLow, int sciHigh, bool trimZeros, bool dotZero)
    {
        string sign = "";
        if (s.Length > 0 && (s[0] == '-' || s[0] == '+'))
        {
            if (s[0] == '-') sign = "-";
            s = s.Substring(1);
        }
        int e = s.IndexOfAny(new[] { 'e', 'E' });
        int exp = 0;
        if (e >= 0)
        {
            exp = int.Parse(s.Substring(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            s = s.Substring(0, e);
        }
        int dot = s.IndexOf('.');
        int intDigits = dot < 0 ? s.Length : dot;
        string digits = dot < 0 ? s : s.Remove(dot, 1);
        int point = intDigits + exp;
        while (digits.Length > 1 && digits[0] == '0')
        {
            digits = digits.Substring(1);
            point--;
        }
        if (digits.Length == 0) digits = "0";

        int exponent = point - 1;
        if (exponent < sciLow || exponent >= sciHigh)
        {
            string mant = digits.Substring(0, 1);
            if (digits.Length > 1)
            {
                string frac = digits.Substring(1);
                if (trimZeros) frac = frac.TrimEnd('0');
                if (frac.Length > 0) mant += "." + frac;
            }
            string absExp = Math.Abs(exponent).ToString(CultureInfo.InvariantCulture);
            if (absExp.Length < 2) absExp = "0" + absExp;
            return sign + mant + "e" + (exponent < 0 ? "-" : "+") + absExp;
        }

        string fixedText;
        if (point <= 0)
            fixedText = "0." + new string('0', -point) + digits;
        else if (point >= digits.Length)
            fixedText = digits + new string('0', point - digits.Length) + (dotZero ? ".0" : "");
        else
            fixedText = digits.Substring(0, point) + "." + digits.Substring(point);

        if (trimZeros && fixedText.IndexOf('.') >= 0)
            fixedText = fixedText.TrimEnd('0').TrimEnd('.');
        return sign + fixedText;
    }

    public static bool IsNegativeNumber(object? value)
    {
        if (value is double d) return d < 0.0 || IsNegativeZero(d);
        if (value is float f) return f < 0.0f || (f == 0.0f && 1.0f / f < 0.0f);
        if (value is long l) return l < 0;
        if (value is int i) return i < 0;
        if (value is BigInteger bi) return bi.Sign < 0;
        if (value is decimal dec) return dec < 0;
        return false;
    }
}
