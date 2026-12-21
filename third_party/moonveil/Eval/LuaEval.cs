#nullable enable
using System.Globalization;
using System.Numerics;
using System.Text;
using MoonVeil.Core;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;

namespace MoonVeil.Core.Eval;

public sealed class LuaError : Exception
{
    public object? Value { get; }
    public LuaError(object? value) : base(Text(value))
    {
        Value = value;
    }

    private static string Text(object? v) => v is string s ? s : v is null ? "nil" : LuaValues.IsNum(v) ? LuaInterpreter.ToStrNum(v) : v.ToString() ?? "";
}

public sealed class BudgetEx : Exception
{
    public BudgetEx(string msg) : base(msg) { }
}

public sealed class BreakEx : Exception { }
public sealed class ContinueEx : Exception { }

public sealed class ReturnEx : Exception
{
    public List<object?> Vals { get; }
    public ReturnEx(List<object?> vals) { Vals = vals; }
}

public sealed class Cell
{
    public object? V;
    public Cell(object? v = null) { V = v; }
}

public sealed class Closure
{
    public Function Func { get; }
    public Env Env { get; }
    public Closure(Function func, Env env) { Func = func; Env = env; }
}

public sealed class Builtin
{
    public string Name { get; }
    public Func<List<object?>, List<object?>> Fn { get; }
    public Builtin(string name, Func<List<object?>, List<object?>> fn) { Name = name; Fn = fn; }
}

public sealed class LTable
{
    private readonly PyMap _hash = new();
    public object? Meta;

    private static object Key(object k)
    {
        if (k is double d && double.IsFinite(d) && Math.Truncate(d) == d)
        {
            if (Math.Abs(d) < 9223372036854775808.0) return (long)d;
            return new BigInteger(Math.Truncate(d));
        }
        return k;
    }

    public object? Get(object? k) => k is null ? null : _hash.Get(Key(k));

    public void Set(object? k, object? v)
    {
        if (k is null) throw new LuaError("table index is nil");
        if (k is double d && double.IsNaN(d)) throw new LuaError("table index is NaN");
        object key = Key(k);
        if (v is null) _hash.Remove(key);
        else _hash.Set(key, v);
    }

    public int Length()
    {
        int n = 0;
        while (_hash.Has((long)(n + 1))) n++;
        return n;
    }

    public IReadOnlyList<object> Keys => _hash.Keys;
}

public sealed class Env
{
    public Dictionary<Var, Cell> Cells { get; } = new();
    public Dictionary<string, Cell> Names { get; } = new();
    public Env? Parent { get; }
    public List<object?> Varargs { get; }

    public Env(Env? parent = null, List<object?>? varargs = null)
    {
        Parent = parent;
        Varargs = varargs ?? parent?.Varargs ?? new List<object?>();
    }

    public Cell? Find(Var v)
    {
        for (Env? e = this; e is not null; e = e.Parent)
            if (e.Cells.TryGetValue(v, out Cell? c)) return c;
        return null;
    }

    public Cell? FindName(string name)
    {
        for (Env? e = this; e is not null; e = e.Parent)
            if (e.Names.TryGetValue(name, out Cell? c)) return c;
        return null;
    }
}

public sealed class LuaInterpreter
{
    public Func<Var?, string?, object?> Free { get; }
    public int Budget { get; private set; }

    public LuaInterpreter(Func<Var?, string?, object?>? free = null)
    {
        Free = free ?? ((v, n) => throw new NotConst(n ?? v?.Name ?? "name"));
    }

    public void Run(List<Stat> stats, Env env, int budget)
    {
        Budget = budget;
        Block(stats, env);
    }

    public void Tick(int n = 1)
    {
        Budget -= n;
        if (Budget < 0) throw new BudgetEx("step budget exceeded");
    }

    public static string LuaType(object? v)
    {
        if (v is null) return "nil";
        if (v is bool) return "boolean";
        if (LuaValues.IsNum(v)) return "number";
        if (v is string) return "string";
        if (v is LTable) return "table";
        if (v is Closure or Builtin) return "function";
        return "userdata";
    }

    public static string ToStrNum(object v)
    {
        if (v is long l) return l.ToString(CultureInfo.InvariantCulture);
        double d = LuaValues.D(v);
        if (double.IsNaN(d)) return "nan";
        if (double.IsPositiveInfinity(d)) return "inf";
        if (double.IsNegativeInfinity(d)) return "-inf";
        if (Math.Truncate(d) == d && Math.Abs(d) < 1e16) return ((long)d).ToString(CultureInfo.InvariantCulture);
        return PyG14(d);
    }

    private static string PyG14(double v)
    {
        string s = v.ToString("G14", CultureInfo.InvariantCulture);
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
        if (exponent < -4 || exponent >= 14)
        {
            string mant = digits.Substring(0, 1);
            if (digits.Length > 1)
            {
                string frac = digits.Substring(1).TrimEnd('0');
                if (frac.Length > 0) mant += "." + frac;
            }
            string absExp = Math.Abs(exponent).ToString(CultureInfo.InvariantCulture);
            if (absExp.Length < 2) absExp = "0" + absExp;
            return sign + mant + "e" + (exponent < 0 ? "-" : "+") + absExp;
        }
        string fixedText;
        if (point <= 0) fixedText = "0." + new string('0', -point) + digits;
        else if (point >= digits.Length) fixedText = digits + new string('0', point - digits.Length);
        else fixedText = digits.Substring(0, point) + "." + digits.Substring(point);
        if (fixedText.IndexOf('.') >= 0) fixedText = fixedText.TrimEnd('0').TrimEnd('.');
        return sign + fixedText;
    }

    public static object? ToNumberStr(string s)
    {
        string t = s.Trim();
        if (t.Length == 0) return null;
        string tl = t.ToLowerInvariant();
        bool neg = false;
        if (tl.StartsWith('-'))
        {
            neg = true;
            tl = tl.Substring(1);
        }
        object v;
        if (tl.StartsWith("0x", StringComparison.Ordinal))
        {
            string hex = tl.Substring(2);
            if (hex.Length == 0 || hex.Any(c => !Uri.IsHexDigit(c))) return null;
            BigInteger bi = BigInteger.Zero;
            for (int i = 0; i < hex.Length; i++) bi = (bi << 4) + Convert.ToInt32(hex[i].ToString(), 16);
            v = bi;
        }
        else
        {
            if (tl is "inf" or "nan" or "infinity" || tl.EndsWith("inf", StringComparison.Ordinal) || tl.EndsWith("nan", StringComparison.Ordinal))
                return null;
            if (!double.TryParse(tl, NumberStyles.Float, CultureInfo.InvariantCulture, out double dv)) return null;
            v = dv;
        }
        object r = LuaValues.Num(v);
        if (!neg) return r;
        return LuaValues.Num(-LuaValues.D(r!));
    }

    private static object? Arg(List<object?> a, int i) => i < a.Count ? a[i] : null;

    private static object IntVal(object? v)
    {
        if (v is string str) v = ToNumberStr(str);
        if (!LuaValues.IsNum(v)) throw new LuaError("number expected");
        if (v is double d) return Math.Floor(d) >= 9223372036854775808.0 || Math.Floor(d) < -9223372036854775808.0
            ? (object)new BigInteger(Math.Floor(d)) : (object)(long)Math.Floor(d);
        if (v is BigInteger bi) return bi;
        return Convert.ToInt64(v, CultureInfo.InvariantCulture);
    }

    private static long Int(object? v) => Convert.ToInt64(IntVal(v), CultureInfo.InvariantCulture);

    private static string Str(object? v)
    {
        if (v is string s) return s;
        if (LuaValues.IsNum(v)) return ToStrNum(v!);
        throw new LuaError("string expected");
    }

    private static string AsciiLower(string s)
    {
        char[] c = s.ToCharArray();
        for (int i = 0; i < c.Length; i++) if (c[i] >= 'A' && c[i] <= 'Z') c[i] = (char)(c[i] + 32);
        return new string(c);
    }

    private static string AsciiUpper(string s)
    {
        char[] c = s.ToCharArray();
        for (int i = 0; i < c.Length; i++) if (c[i] >= 'a' && c[i] <= 'z') c[i] = (char)(c[i] - 32);
        return new string(c);
    }

    private static List<object?> SByte(List<object?> a)
    {
        string s = Str(Arg(a, 0));
        int i = Arg(a, 1) is null ? 1 : (int)Int(Arg(a, 1));
        int j = Arg(a, 2) is null ? i : (int)Int(Arg(a, 2));
        int n = s.Length;
        if (i < 0) i = n + i + 1;
        if (j < 0) j = n + j + 1;
        i = Math.Max(i, 1);
        j = Math.Min(j, n);
        var outp = new List<object?>();
        for (int k = i; k <= j; k++) outp.Add((long)(byte)s[k - 1]);
        return outp;
    }

    private static List<object?> SChar(List<object?> a)
    {
        var sb = new StringBuilder(a.Count);
        for (int i = 0; i < a.Count; i++) sb.Append((char)(byte)Convert.ToInt64(IntVal(a[i]), CultureInfo.InvariantCulture));
        return new List<object?> { sb.ToString() };
    }

    private static List<object?> SSub(List<object?> a)
    {
        string s = Str(Arg(a, 0));
        int n = s.Length;
        int i = Arg(a, 1) is null ? 1 : (int)Int(Arg(a, 1));
        int j = Arg(a, 2) is null ? -1 : (int)Int(Arg(a, 2));
        if (i < 0) i = Math.Max(n + i + 1, 1);
        else if (i == 0) i = 1;
        if (j < 0) j = n + j + 1;
        else if (j > n) j = n;
        if (i > j) return new List<object?> { "" };
        return new List<object?> { s.Substring(i - 1, j - i + 1) };
    }

    private static List<object?> SRep(List<object?> a)
    {
        string s = Str(Arg(a, 0));
        long n = Int(Arg(a, 1));
        string sep = Arg(a, 2) is null ? "" : Str(Arg(a, 2));
        if (n <= 0) return new List<object?> { "" };
        if ((long)s.Length * n > 50_000_000L) throw new BudgetEx("rep too large");
        var sb = new StringBuilder();
        for (long k = 0; k < n; k++)
        {
            if (k > 0) sb.Append(sep);
            sb.Append(s);
        }
        return new List<object?> { sb.ToString() };
    }

    private static List<object?> TConcat(List<object?> a)
    {
        if (Arg(a, 0) is not LTable t) throw new LuaError("table expected");
        string sep = Arg(a, 1) is null ? "" : Str(Arg(a, 1));
        long i = Arg(a, 2) is null ? 1 : Int(Arg(a, 2));
        long j = Arg(a, 3) is null ? t.Length() : Int(Arg(a, 3));
        var parts = new List<string>();
        for (long k = i; k <= j; k++)
        {
            object? v = t.Get(k);
            if (v is string s) parts.Add(s);
            else if (LuaValues.IsNum(v)) parts.Add(ToStrNum(v!));
            else throw new LuaError("invalid value in table.concat");
        }
        return new List<object?> { string.Join(sep, parts) };
    }

    private static List<object?> TInsert(List<object?> a)
    {
        if (a[0] is not LTable t) throw new LuaError("table expected");
        if (a.Count == 2) t.Set((long)t.Length() + 1, a[1]);
        else
        {
            long pos = Int(a[1]);
            long n = t.Length();
            for (long k = n; k >= pos; k--) t.Set(k + 1, t.Get(k));
            t.Set(pos, a[2]);
        }
        return new List<object?>();
    }

    private static List<object?> TRemove(List<object?> a)
    {
        if (a[0] is not LTable t) throw new LuaError("table expected");
        long n = t.Length();
        long pos = a.Count > 1 && a[1] is not null ? Int(a[1]) : n;
        if (n == 0) return new List<object?> { null };
        object? v = t.Get(pos);
        for (long k = pos; k < n; k++) t.Set(k, t.Get(k + 1));
        t.Set(n, null);
        return new List<object?> { v };
    }

    private static List<object?> TUnpack(List<object?> a)
    {
        if (a[0] is not LTable t) throw new LuaError("table expected");
        long i = Arg(a, 1) is null ? 1 : Int(Arg(a, 1));
        long j = Arg(a, 2) is null ? t.Length() : Int(Arg(a, 2));
        if (j - i > 1_000_000) throw new BudgetEx("unpack too large");
        var outp = new List<object?>();
        for (long k = i; k <= j; k++) outp.Add(t.Get(k));
        return outp;
    }

    private static List<object?> TPack(List<object?> a)
    {
        var t = new LTable();
        for (int i = 0; i < a.Count; i++) t.Set((long)i + 1, a[i]);
        t.Set("n", (long)a.Count);
        return new List<object?> { t };
    }

    private static List<object?> TCreate(List<object?> a)
    {
        var t = new LTable();
        if (a.Count > 1 && a[1] is not null)
            for (long k = 1; k <= Int(a[0]); k++) t.Set(k, a[1]);
        return new List<object?> { t };
    }

    private static List<object?> TMove(List<object?> a)
    {
        if (a[0] is not LTable src) throw new LuaError("table expected");
        long f = Int(a[1]);
        long e = Int(a[2]);
        long tpos = Int(a[3]);
        LTable dst = a.Count > 4 && a[4] is not null ? a[4] as LTable ?? throw new LuaError("table expected") : src;
        if (e >= f)
        {
            if (tpos > f || tpos > e || !ReferenceEquals(dst, src))
                for (long k = 0; k <= e - f; k++) dst.Set(tpos + k, src.Get(f + k));
            else
                for (long k = e - f; k >= 0; k--) dst.Set(tpos + k, src.Get(f + k));
        }
        return new List<object?> { dst };
    }

    private static List<object?> MathFloor(List<object?> a)
    {
        object v = a[0]!;
        if (v is long) return new List<object?> { v };
        double d = LuaValues.D(v);
        return new List<object?> { double.IsFinite(d) ? LuaValues.Num(Math.Floor(d)) : v };
    }

    private static List<object?> MathCeil(List<object?> a)
    {
        object v = a[0]!;
        if (v is long) return new List<object?> { v };
        double d = LuaValues.D(v);
        return new List<object?> { double.IsFinite(d) ? LuaValues.Num(Math.Ceiling(d)) : v };
    }

    private static List<object?> MathAbs(List<object?> a)
    {
        object v = a[0]!;
        if (v is long l) return new List<object?> { l == long.MinValue ? -(double)l : (object)-l };
        return new List<object?> { LuaValues.Num(Math.Abs(LuaValues.D(v))) };
    }

    private static int Cmp(object? a, object? b)
    {
        if (LuaValues.IsNum(a) && LuaValues.IsNum(b)) return LuaValues.D(a!).CompareTo(LuaValues.D(b!));
        if (a is string x && b is string y) return string.CompareOrdinal(x, y);
        throw new LuaError("attempt to compare");
    }

    private static List<object?> MathMax(List<object?> a)
    {
        object? r = a[0];
        for (int i = 1; i < a.Count; i++) if (Cmp(a[i], r) > 0) r = a[i];
        return new List<object?> { r };
    }

    private static List<object?> MathMin(List<object?> a)
    {
        object? r = a[0];
        for (int i = 1; i < a.Count; i++) if (Cmp(a[i], r) < 0) r = a[i];
        return new List<object?> { r };
    }

    private static List<object?> MathFmod(List<object?> a)
    {
        double x = LuaValues.D(a[0]!);
        double y = LuaValues.D(a[1]!);
        return new List<object?> { y != 0.0 ? LuaValues.Num(x % y) : double.NaN };
    }

    private static List<object?> MathModf(List<object?> a)
    {
        double x = LuaValues.D(a[0]!);
        double i = Math.Truncate(x);
        double f = double.IsFinite(x) ? x - i : 0.0;
        return new List<object?> { LuaValues.Num(i), LuaValues.Num(f) };
    }

    private static List<object?> MathSqrt(List<object?> a) => new() { LuaValues.Num(Math.Sqrt(LuaValues.D(a[0]!))) };

    private static List<object?> BSelect(List<object?> a)
    {
        object? n = a[0];
        if (n is string s && s == "#") return new List<object?> { (long)(a.Count - 1) };
        long k = Int(n);
        if (k < 0) k = (a.Count - 1) + k + 1;
        long start = k - 1;
        if (start < 0) start = Math.Max((a.Count - 1) + start, 0);
        if (start > a.Count - 1) start = a.Count - 1;
        var outp = new List<object?>();
        for (long i = start; i < a.Count; i++) outp.Add(a[(int)i]);
        return outp;
    }

    private static List<object?> BType(List<object?> a) => new() { LuaType(Arg(a, 0)) };

    private static List<object?> BTostring(List<object?> a)
    {
        object? v = Arg(a, 0);
        if (v is string) return new List<object?> { v };
        if (LuaValues.IsNum(v)) return new List<object?> { ToStrNum(v!) };
        if (v is null) return new List<object?> { "nil" };
        if (v is bool bb) return new List<object?> { bb ? "true" : "false" };
        throw new NotConst("tostring of reference");
    }

    private static BigInteger ParseBase(string s, int b)
    {
        s = s.Trim();
        bool neg = false;
        if (s.StartsWith('-'))
        {
            neg = true;
            s = s.Substring(1);
        }
        else if (s.StartsWith('+')) s = s.Substring(1);
        if (b == 16 && (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))) s = s.Substring(2);
        else if (b == 2 && s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
        else if (b == 8 && s.StartsWith("0o", StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
        s = s.Replace("_", "");
        if (s.Length == 0) throw new FormatException();
        BigInteger v = BigInteger.Zero;
        for (int i = 0; i < s.Length; i++)
        {
            int d = char.IsDigit(s[i]) ? s[i] - '0' : char.ToLowerInvariant(s[i]) - 'a' + 10;
            if (d < 0 || d >= b) throw new FormatException();
            v = v * b + d;
        }
        return neg ? -v : v;
    }

    private static List<object?> BTonumber(List<object?> a)
    {
        object? v = Arg(a, 0);
        object? b = Arg(a, 1);
        if (b is not null && !LuaValues.LuaEq(b, 10L))
        {
            try { return new List<object?> { LuaValues.Num(ParseBase(Str(v), (int)Int(b))) }; }
            catch (FormatException) { return new List<object?> { null }; }
            catch (OverflowException) { return new List<object?> { null }; }
        }
        if (LuaValues.IsNum(v)) return new List<object?> { v };
        if (v is string s) return new List<object?> { ToNumberStr(s) };
        return new List<object?> { null };
    }

    private static List<object?> BError(List<object?> a) => throw new LuaError(Arg(a, 0));

    private static List<object?> BAssert(List<object?> a)
    {
        if (LuaValues.FalseVal(Arg(a, 0))) throw new LuaError(a.Count > 1 ? a[1] : "assertion failed!");
        return new List<object?>(a);
    }

    private static List<object?> BRawEqual(List<object?> a) =>
        new() { a[0] is LTable ? ReferenceEquals(a[0], a[1]) : LuaValues.LuaEq(a[0], a[1]) };

    private static List<object?> BRawLen(List<object?> a)
    {
        object v = a[0]!;
        return new List<object?> { (long)(v is string s ? s.Length : v is LTable t ? t.Length() : 0) };
    }

    private static List<object?> BRawGet(List<object?> a) => new() { a[0] is LTable t ? t.Get(a[1]) : null };

    private static List<object?> BRawSet(List<object?> a)
    {
        if (a[0] is not LTable t) throw new LuaError("table expected");
        t.Set(a[1], a[2]);
        return new List<object?> { t };
    }

    private static List<object?> BNext(List<object?> a)
    {
        if (a[0] is not LTable t) throw new LuaError("table expected");
        IReadOnlyList<object> keys = t.Keys;
        int idx;
        if (a.Count < 2 || a[1] is null) idx = 0;
        else
        {
            idx = -1;
            for (int i = 0; i < keys.Count; i++)
                if (LuaValues.LuaEq(keys[i], a[1])) { idx = i + 1; break; }
            if (idx < 0) throw new LuaError("invalid key to next");
        }
        if (idx >= keys.Count) return new List<object?> { null };
        object kk = keys[idx];
        return new List<object?> { kk, t.Get(kk) };
    }

    private static List<object?> BPairs(List<object?> a) => new() { BUILTINS["next"], a[0], null };

    private static List<object?> IPairsIter(List<object?> a)
    {
        if (a[0] is not LTable t) throw new LuaError("table expected");
        object i = a[1] is long l ? l + 1 : (object)LuaValues.Num(LuaValues.D(a[1]!) + 1.0);
        object? v = t.Get(i);
        return v is null ? new List<object?> { null } : new List<object?> { i, v };
    }

    private static List<object?> BIpairs(List<object?> a) => new() { new Builtin("ipairs_iter", IPairsIter), a[0], 0L };

    private static List<object?> BSetMeta(List<object?> a)
    {
        if (a[0] is not LTable t) throw new LuaError("table expected");
        t.Meta = Arg(a, 1);
        return new List<object?> { t };
    }

    private static List<object?> BGetMeta(List<object?> a) => new() { a[0] is LTable t ? t.Meta : null };

    private static readonly Dictionary<string, Builtin> BUILTINS = new();
    private static readonly Dictionary<string, Builtin> STRING_LIB = new();
    private static readonly Builtin NextB = new("next", BNext);

    static LuaInterpreter()
    {
        void Add(string name, Func<List<object?>, List<object?>> fn) => BUILTINS.Add(name, new Builtin(name, fn));
        Add("string.byte", SByte);
        Add("string.char", SChar);
        Add("string.sub", SSub);
        Add("string.rep", SRep);
        Add("string.len", a => new List<object?> { (long)Str(Arg(a, 0)).Length });
        Add("string.reverse", a => { char[] c = Str(Arg(a, 0)).ToCharArray(); Array.Reverse(c); return new List<object?> { new string(c) }; });
        Add("string.lower", a => new List<object?> { AsciiLower(Str(Arg(a, 0))) });
        Add("string.upper", a => new List<object?> { AsciiUpper(Str(Arg(a, 0))) });
        Add("table.concat", TConcat);
        Add("table.insert", TInsert);
        Add("table.remove", TRemove);
        Add("table.unpack", TUnpack);
        Add("unpack", TUnpack);
        Add("table.pack", TPack);
        Add("table.create", TCreate);
        Add("table.move", TMove);
        Add("math.floor", MathFloor);
        Add("math.ceil", MathCeil);
        Add("math.abs", MathAbs);
        Add("math.max", MathMax);
        Add("math.min", MathMin);
        Add("math.fmod", MathFmod);
        Add("math.modf", MathModf);
        Add("math.sqrt", MathSqrt);
        Add("select", BSelect);
        Add("type", BType);
        Add("typeof", BType);
        Add("tostring", BTostring);
        Add("tonumber", BTonumber);
        Add("error", BError);
        Add("assert", BAssert);
        Add("rawequal", BRawEqual);
        Add("rawlen", BRawLen);
        Add("rawget", BRawGet);
        Add("rawset", BRawSet);
        Add("next", BNext);
        Add("pairs", BPairs);
        Add("ipairs", BIpairs);
        Add("setmetatable", BSetMeta);
        Add("getmetatable", BGetMeta);
        string[] bits = { "bxor", "band", "bor", "bnot", "lshift", "rshift", "arshift", "lrotate", "rrotate", "btest", "extract", "replace", "countlz", "countrz" };
        for (int i = 0; i < bits.Length; i++)
        {
            string name = bits[i];
            Add("bit32." + name, a => new List<object?> { LuaValues.Bit32Call(name, a) });
        }
        BUILTINS["next"] = NextB;
        foreach (KeyValuePair<string, Builtin> kv in BUILTINS)
            if (kv.Key.StartsWith("string.", StringComparison.Ordinal)) STRING_LIB[kv.Key.Substring(7)] = kv.Value;
    }

    public static Builtin? BuiltinNamed(string name) => BUILTINS.TryGetValue(name, out Builtin? b) ? b : null;

    public List<object?> Call(object? f, List<object?> args)
    {
        Tick();
        if (f is Builtin b) return b.Fn(new List<object?>(args));
        if (f is Closure cl)
        {
            Function fn = cl.Func;
            var env = new Env(cl.Env, new List<object?>());
            for (int i = 0; i < fn.Params.Count; i++)
            {
                object? val = i < args.Count ? args[i] : null;
                if (i < fn.PVars.Count) env.Cells[fn.PVars[i]] = new Cell(val);
                else env.Names[fn.Params[i]] = new Cell(val);
            }
            if (fn.IsVararg) env.Varargs.AddRange(args.Skip(fn.Params.Count));
            try { Block(fn.Body, env); }
            catch (ReturnEx r) { return r.Vals; }
            return new List<object?>();
        }
        if (f is LTable t && t.Meta is not null)
        {
            object? h = t.Meta is LTable m ? m.Get("__call") : null;
            if (h is not null)
            {
                var a2 = new List<object?> { f };
                a2.AddRange(args);
                return Call(h, a2);
            }
        }
        throw new LuaError("attempt to call a " + LuaType(f) + " value");
    }

    public object? Index(object? o, object? k)
    {
        Tick();
        if (o is LTable t)
        {
            object? v = t.Get(k!);
            if (v is null && t.Meta is LTable meta)
            {
                object? h = meta.Get("__index");
                if (h is LTable ht) return Index(ht, k);
                if (h is not null) return First(Call(h, new List<object?> { o, k }));
            }
            return v;
        }
        if (o is string)
        {
            if (k is not string method) return null;
            if (STRING_LIB.TryGetValue(method, out Builtin? b)) return b;
            throw new NotConst("string method " + method);
        }
        throw new LuaError("attempt to index a " + LuaType(o) + " value");
    }

    public void SetIndex(object? o, object? k, object? v)
    {
        Tick();
        if (o is LTable t)
        {
            if (t.Meta is LTable meta && t.Get(k!) is null && meta.Get("__newindex") is not null)
                throw new NotConst("__newindex");
            t.Set(k, v);
            return;
        }
        throw new LuaError("attempt to index a " + LuaType(o) + " value");
    }

    private static object? First(List<object?> vals) => vals.Count > 0 ? vals[0] : null;

    public List<object?> Multi(Expr e, Env env)
    {
        if (e is Ast.Call || e is Method) return Callexpr(e, env);
        if (e is Vararg) return new List<object?>(env.Varargs);
        return new List<object?> { Eval(e, env) };
    }

    public List<object?> Explist(List<Expr> exprs, Env env)
    {
        var outp = new List<object?>();
        for (int i = 0; i < exprs.Count; i++)
        {
            if (i == exprs.Count - 1) outp.AddRange(Multi(exprs[i], env));
            else outp.Add(Eval(exprs[i], env));
        }
        return outp;
    }

    public List<object?> Callexpr(Expr e, Env env)
    {
        if (e is Method m)
        {
            object? o = Eval(m.Obj, env);
            object? f = Index(o, m.Name);
            var args = new List<object?> { o };
            args.AddRange(Explist(m.Args, env));
            return Call(f, args);
        }
        if (e is Call c)
        {
            object? f = Eval(c.Func, env);
            return Call(f, Explist(c.Args, env));
        }
        throw new NotConst("call");
    }

    private object? Lookup(Name e, Env env)
    {
        if (e.Var is not null)
        {
            Cell? c = env.Find(e.Var);
            return c is not null ? c.V : Free(e.Var, null);
        }
        Cell? nc = env.FindName(e.Text);
        return nc is not null ? nc.V : Free(null, e.Text);
    }

    public object? Eval(Expr e, Env env)
    {
        switch (e)
        {
            case Number num:
                return num.Value;
            case String str:
                return str.Value;
            case Name n:
                return Lookup(n, env);
            case TrueE:
                return true;
            case FalseE:
                return false;
            case Nil:
                return null;
            case Paren p:
                return Eval(p.Expr, env);
            case Vararg:
                return env.Varargs.Count > 0 ? env.Varargs[0] : null;
            case Index ix:
                return Index(Eval(ix.Obj, env), Eval(ix.Key, env));
            case Ast.Call:
            case Method:
                return First(Callexpr(e, env));
            case Function f:
                return new Closure(f, env);
            case BinOp b:
            {
                if (b.Op == "and")
                {
                    object? a = Eval(b.Left, env);
                    return LuaValues.Truthy(a) ? Eval(b.Right, env) : a;
                }
                if (b.Op == "or")
                {
                    object? a = Eval(b.Left, env);
                    return LuaValues.Truthy(a) ? a : Eval(b.Right, env);
                }
                object? x = Eval(b.Left, env);
                object? y = Eval(b.Right, env);
                Tick();
                return Binop(b.Op, x, y);
            }
            case UnOp u:
            {
                object? v = Eval(u.Operand, env);
                if (u.Op == "not") return LuaValues.FalseVal(v);
                if (u.Op == "-")
                {
                    if (v is string s) v = ToNumberStr(s);
                    if (!LuaValues.IsNum(v)) throw new LuaError("attempt to perform arithmetic on a " + LuaType(v) + " value");
                    return LuaValues.Num(-LuaValues.D(v!));
                }
                if (u.Op == "#")
                {
                    if (v is string str) return (long)str.Length;
                    if (v is LTable t) return (long)t.Length();
                    throw new LuaError("attempt to get length");
                }
                break;
            }
            case Table table:
            {
                var tb = new LTable();
                long n = 1;
                int nf = table.Fields.Count;
                for (int i = 0; i < nf; i++)
                {
                    TableField fld = table.Fields[i];
                    if (fld.Kind == "pos")
                    {
                        if (i == nf - 1)
                        {
                            List<object?> vals = Multi((Expr)fld.Value, env);
                            for (int j = 0; j < vals.Count; j++) tb.Set(n++, vals[j]);
                        }
                        else tb.Set(n++, Eval((Expr)fld.Value, env));
                    }
                    else tb.Set(Eval((Expr)fld.Key!, env), Eval((Expr)fld.Value, env));
                }
                return tb;
            }
            case IfExpr ie:
            {
                for (int i = 0; i < ie.Conds.Count && i < ie.Values.Count; i++)
                    if (LuaValues.Truthy(Eval(ie.Conds[i], env))) return Eval(ie.Values[i], env);
                return Eval(ie.Orelse, env);
            }
        }
        throw new NotConst(e.GetType().Name);
    }

    public object? Binop(string op, object? a, object? b)
    {
        if (op is "+" or "-" or "*" or "/" or "%" or "//" or "^")
        {
            if (a is string sa) a = ToNumberStr(sa);
            if (b is string sb) b = ToNumberStr(sb);
            if (!LuaValues.IsNum(a) || !LuaValues.IsNum(b)) throw new LuaError("attempt to perform arithmetic");
            return LuaValues.Arith(op, a!, b!);
        }
        if (op == "..")
        {
            if (LuaValues.IsNum(a)) a = ToStrNum(a!);
            if (LuaValues.IsNum(b)) b = ToStrNum(b!);
            if (a is not string x || b is not string y) throw new LuaError("attempt to concatenate");
            if ((long)x.Length + y.Length > 64_000_000L) throw new BudgetEx("string too large");
            return x + y;
        }
        if (op == "==")
        {
            if (a is LTable or Closure or Builtin || b is LTable or Closure or Builtin) return ReferenceEquals(a, b);
            return LuaValues.LuaEq(a, b);
        }
        if (op == "~=") return !Truthy(Binop("==", a, b));
        if (op is "<" or "<=" or ">" or ">=")
        {
            if (a is bool || b is bool || !(LuaValues.IsNum(a) && LuaValues.IsNum(b) || a is string && b is string))
                throw new LuaError("attempt to compare");
            int c = Cmp(a, b);
            return op switch
            {
                "<" => c < 0,
                "<=" => c <= 0,
                ">" => c > 0,
                ">=" => c >= 0,
                _ => throw new NotConst(op)
            };
        }
        throw new NotConst(op);
    }

    private static bool Truthy(object? v) => LuaValues.Truthy(v);

    private void Assign(Expr target, object? value, Env env)
    {
        if (target is Name n)
        {
            if (n.Var is null) throw new NotConst("global write");
            Cell? c = env.Find(n.Var);
            if (c is null) throw new NotConst("free variable write");
            c.V = value;
            return;
        }
        if (target is Index ix)
        {
            SetIndex(Eval(ix.Obj, env), Eval(ix.Key, env), value);
            return;
        }
        throw new NotConst("assign");
    }

    public void Block(List<Stat> stats, Env env)
    {
        for (int i = 0; i < stats.Count; i++) Stat(stats[i], env);
    }

    public void Stat(Stat st, Env env)
    {
        Tick();
        switch (st)
        {
            case Local l:
            {
                List<object?> vals = l.Exprs.Count > 0 ? Explist(l.Exprs, env) : new List<object?>();
                for (int i = 0; i < l.Names.Count; i++)
                {
                    object? v = i < vals.Count ? vals[i] : null;
                    if (i < l.Vars.Count) env.Cells[l.Vars[i]] = new Cell(v);
                    else env.Names[l.Names[i]] = new Cell(v);
                }
                break;
            }
            case Assign a:
            {
                var refs = new List<(object?, object?)?>(a.Targets.Count);
                for (int i = 0; i < a.Targets.Count; i++)
                    refs.Add(a.Targets[i] is Index ix ? (Eval(ix.Obj, env), Eval(ix.Key, env)) : ((object?, object?)?)null);
                List<object?> vals = Explist(a.Exprs, env);
                for (int i = 0; i < a.Targets.Count; i++)
                {
                    object? v = i < vals.Count ? vals[i] : null;
                    var r = refs[i];
                    if (r is null) Assign(a.Targets[i], v, env);
                    else SetIndex(r.Value.Item1, r.Value.Item2, v);
                }
                break;
            }
            case CompoundAssign ca:
            {
                if (ca.Target is Index ix)
                {
                    object? o = Eval(ix.Obj, env);
                    object? k = Eval(ix.Key, env);
                    object? cur = Index(o, k);
                    SetIndex(o, k, Binop(ca.Op, cur, Eval(ca.Expr, env)));
                }
                else
                {
                    object? cur = Eval(ca.Target, env);
                    Assign(ca.Target, Binop(ca.Op, cur, Eval(ca.Expr, env)), env);
                }
                break;
            }
            case CallStat cs:
                Callexpr(cs.Call, env);
                break;
            case LocalFunction lf:
            {
                var c = new Cell();
                if (lf.Vars.Count > 0) env.Cells[lf.Vars[0]] = c;
                else env.Names[lf.Name] = c;
                c.V = new Closure(lf.Func, env);
                break;
            }
            case FunctionStat fs:
                Assign(fs.Target, new Closure(fs.Func, env), env);
                break;
            case Return ret:
                throw new ReturnEx(Explist(ret.Exprs, env));
            case If nif:
            {
                for (int i = 0; i < nif.Tests.Count && i < nif.Blocks.Count; i++)
                {
                    if (LuaValues.Truthy(Eval(nif.Tests[i], env)))
                    {
                        Block(nif.Blocks[i], new Env(env));
                        return;
                    }
                }
                if (nif.Orelse is not null) Block(nif.Orelse, new Env(env));
                break;
            }
            case While w:
                while (LuaValues.Truthy(Eval(w.Cond, env)))
                {
                    try { Block(w.Body, new Env(env)); }
                    catch (BreakEx) { break; }
                    catch (ContinueEx) { }
                }
                break;
            case Repeat rp:
                while (true)
                {
                    var e2 = new Env(env);
                    try { Block(rp.Body, e2); }
                    catch (BreakEx) { break; }
                    catch (ContinueEx) { }
                    if (LuaValues.Truthy(Eval(rp.Cond, e2))) break;
                }
                break;
            case NumFor nf:
            {
                object a = Eval(nf.Start, env)!;
                object b = Eval(nf.Stop, env)!;
                object c = nf.Step is not null ? Eval(nf.Step, env)! : 1L;
                if (!LuaValues.IsNum(a) || !LuaValues.IsNum(b) || !LuaValues.IsNum(c)) throw new LuaError("'for' value must be a number");
                double step = LuaValues.D(c);
                if (step == 0.0) throw new LuaError("'for' step is zero");
                object i = a;
                while (step > 0.0 && LuaValues.D(i) <= LuaValues.D(b) || step < 0.0 && LuaValues.D(i) >= LuaValues.D(b))
                {
                    var e2 = new Env(env);
                    if (nf.Vars.Count > 0) e2.Cells[nf.Vars[0]] = new Cell(i);
                    else e2.Names[nf.VarName] = new Cell(i);
                    try { Block(nf.Body, e2); }
                    catch (BreakEx) { break; }
                    catch (ContinueEx) { }
                    i = LuaValues.Num(LuaValues.D(i) + step);
                    Tick();
                }
                break;
            }
            case GenFor gf:
            {
                List<object?> vals = Explist(gf.Exprs, env);
                object? f = vals.Count > 0 ? vals[0] : null;
                object? s = vals.Count > 1 ? vals[1] : null;
                object? ctl = vals.Count > 2 ? vals[2] : null;
                if (f is LTable)
                {
                    object? tbl = f;
                    f = NextB;
                    s = tbl;
                    ctl = null;
                }
                while (true)
                {
                    List<object?> rs = Call(f, new List<object?> { s, ctl });
                    if (rs.Count == 0 || rs[0] is null) break;
                    ctl = rs[0];
                    var e2 = new Env(env);
                    for (int i = 0; i < gf.Names.Count; i++)
                    {
                        object? v = i < rs.Count ? rs[i] : null;
                        if (i < gf.Vars.Count) e2.Cells[gf.Vars[i]] = new Cell(v);
                        else e2.Names[gf.Names[i]] = new Cell(v);
                    }
                    try { Block(gf.Body, e2); }
                    catch (BreakEx) { break; }
                    catch (ContinueEx) { }
                }
                break;
            }
            case Do d:
                Block(d.Body, new Env(env));
                break;
            case Break:
                throw new BreakEx();
            case Continue:
                throw new ContinueEx();
            case Comment:
                break;
            default:
                throw new NotConst("stat " + st.GetType().Name);
        }
    }
}
