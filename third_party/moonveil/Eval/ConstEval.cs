#nullable enable
using System.Globalization;
using System.Numerics;
using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Eval;

public sealed class NotConst : Exception
{
    public NotConst(string msg) : base(msg) { }
}

public static class LuaValues
{
    public const double U32 = 4294967296.0;
    private const double Two53 = 9007199254740992.0;
    private const ulong UMod = 4294967296UL;

    public static bool IsNum(object? v) => v is long or int or double or float or short or byte or sbyte or ushort or uint or ulong or decimal or BigInteger;

    public static double D(object v) => v switch
    {
        double d => d,
        float f => f,
        long l => l,
        int i => i,
        short s => s,
        byte b => b,
        sbyte s => s,
        ushort u => u,
        uint u => u,
        ulong u => u,
        decimal m => (double)m,
        BigInteger bi => (double)bi,
        _ => throw new NotConst("number expected")
    };

    public static object Num(object v)
    {
        if (v is bool) throw new NotConst("bool");
        double f = D(v);
        if (double.IsFinite(f) && Math.Truncate(f) == f && Math.Abs(f) < Two53) return (long)f;
        return f;
    }

    public static object LuaDiv(object a, object b)
    {
        double x = D(a);
        double y = D(b);
        if (y == 0.0)
        {
            if (x == 0.0 || double.IsNaN(x)) return double.NaN;
            return Math.CopySign(double.PositiveInfinity, x) * Math.CopySign(1.0, y);
        }
        return Num(x / y);
    }

    public static object LuaMod(object a, object b)
    {
        double x = D(a);
        double y = D(b);
        if (y == 0.0 || double.IsNaN(x) || double.IsInfinity(x) && double.IsInfinity(y)) return double.NaN;
        if (double.IsInfinity(y)) return double.IsNaN(x) ? double.NaN : Num(x - Math.Floor(x / y) * y);
        return Num(x - Math.Floor(x / y) * y);
    }

    public static object LuaIdiv(object a, object b)
    {
        object r = LuaDiv(a, b);
        if (r is double d && !double.IsFinite(d)) return d;
        return Num(Math.Floor(D(r)));
    }

    public static object LuaPow(object a, object b)
    {
        double x = D(a);
        double y = D(b);
        double r = Math.Pow(x, y);
        if (double.IsFinite(r)) return Num(r);
        if (double.IsNaN(r) && x < 0.0 && Math.Truncate(y) != y) return double.NaN;
        return r;
    }

    public static object Arith(string op, object a, object b)
    {
        if (!IsNum(a) || !IsNum(b)) throw new NotConst("arith on non-number");
        if (op == "+") return Num(D(a) + D(b));
        if (op == "-") return Num(D(a) - D(b));
        if (op == "*") return Num(D(a) * D(b));
        if (op == "/") return LuaDiv(a, b);
        if (op == "%") return LuaMod(a, b);
        if (op == "//") return LuaIdiv(a, b);
        if (op == "^") return LuaPow(a, b);
        throw new NotConst(op);
    }

    public static uint ToU32(object v)
    {
        if (v is bool || !IsNum(v)) throw new NotConst("bit32 on non-number");
        if (v is double d)
        {
            if (!double.IsFinite(d)) return 0;
            if (Math.Abs(d) < 9223372036854775808.0) return unchecked((uint)(long)d);
            BigInteger bi = new BigInteger(Math.Truncate(d));
            BigInteger m = bi % (BigInteger)UMod;
            if (m.Sign < 0) m += UMod;
            return (uint)m;
        }
        if (v is BigInteger big)
        {
            BigInteger m = big % (BigInteger)UMod;
            if (m.Sign < 0) m += UMod;
            return (uint)m;
        }
        return unchecked((uint)Convert.ToInt64(v, CultureInfo.InvariantCulture));
    }

    private static int ToInt(object v)
    {
        if (v is bool b) return b ? 1 : 0;
        double d = Math.Truncate(D(v));
        if (d >= int.MaxValue) return int.MaxValue;
        if (d <= int.MinValue) return int.MinValue;
        return (int)d;
    }

    public static object Bit32Call(string name, List<object?> args)
    {
        if (name == "bxor")
        {
            uint r = 0;
            for (int i = 0; i < args.Count; i++) r ^= ToU32(args[i]!);
            return (long)r;
        }
        if (name == "band")
        {
            uint r = uint.MaxValue;
            for (int i = 0; i < args.Count; i++) r &= ToU32(args[i]!);
            return (long)r;
        }
        if (name == "bor")
        {
            uint r = 0;
            for (int i = 0; i < args.Count; i++) r |= ToU32(args[i]!);
            return (long)r;
        }
        if (name == "bnot") return (long)~ToU32(args[0]!);
        if (name == "lshift")
        {
            uint x = ToU32(args[0]!);
            int d = ToInt(args[1]!);
            if (d < 0) return d <= -32 ? 0L : (long)(x >> -d);
            return d >= 32 ? 0L : (long)(x << d);
        }
        if (name == "rshift")
        {
            uint x = ToU32(args[0]!);
            int d = ToInt(args[1]!);
            if (d < 0) return d <= -32 ? 0L : (long)(x << -d);
            return d >= 32 ? 0L : (long)(x >> d);
        }
        if (name == "arshift")
        {
            uint x = ToU32(args[0]!);
            long sx = (x & 0x80000000U) != 0 ? (long)x - (long)UMod : x;
            int d = ToInt(args[1]!);
            if (d >= 32) d = 31;
            if (d >= 0) return (long)(uint)(sx >> d);
            if (-d >= 32) return 0L;
            return (long)(uint)(sx << -d);
        }
        if (name == "lrotate" || name == "rrotate")
        {
            uint x = ToU32(args[0]!);
            int d = ToInt(args[1]!);
            if (name == "rrotate") d = -d;
            d = ((d % 32) + 32) % 32;
            return (long)((x << d) | (d == 0 ? 0U : x >> (32 - d)));
        }
        if (name == "btest")
        {
            uint r = uint.MaxValue;
            for (int i = 0; i < args.Count; i++) r &= ToU32(args[i]!);
            return r != 0;
        }
        if (name == "extract")
        {
            uint x = ToU32(args[0]!);
            int f = ToInt(args[1]!);
            int w = args.Count > 2 ? ToInt(args[2]!) : 1;
            uint mask = w <= 0 ? 0U : w >= 32 ? uint.MaxValue : (1U << w) - 1;
            if (f >= 32) return 0L;
            if (f < 0) return (long)mask;
            return (long)((x >> f) & mask);
        }
        if (name == "replace")
        {
            uint x = ToU32(args[0]!);
            uint v = ToU32(args[1]!);
            int f = ToInt(args[2]!);
            int w = args.Count > 3 ? ToInt(args[3]!) : 1;
            if (f >= 32 || w <= 0) return (long)x;
            uint bits = w >= 32 ? uint.MaxValue : (1U << w) - 1;
            uint m = f >= 32 ? 0U : bits << f;
            return (long)((x & ~m) | ((v << f) & m));
        }
        if (name == "countlz") return 32 - BitOperations.LeadingZeroCount(ToU32(args[0]!));
        if (name == "countrz")
        {
            uint x = ToU32(args[0]!);
            return x == 0 ? 32 : BitOperations.TrailingZeroCount(x);
        }
        throw new NotConst("bit32." + name);
    }

    public static bool LuaEq(object? a, object? b)
    {
        if (a is bool || b is bool) return a is bool x && b is bool y && x == y;
        if (IsNum(a) && IsNum(b)) return D(a!) == D(b!);
        return Equals(a, b) && a?.GetType() == b?.GetType();
    }

    public static bool FalseVal(object? v) => v is null || v is bool b && !b;
    public static bool Truthy(object? v) => !FalseVal(v);
}

public sealed class Evaluator
{
    public Dictionary<string, string> Aliases { get; }
    public Dictionary<string, object?> Values { get; }
    public Dictionary<string, Func<List<object?>, object?>> Funcs { get; }

    public Evaluator(Dictionary<string, string>? aliases = null,
                     Dictionary<string, object?>? values = null,
                     Dictionary<string, Func<List<object?>, object?>>? funcs = null)
    {
        Aliases = aliases ?? new Dictionary<string, string>();
        Values = values ?? new Dictionary<string, object?>();
        Funcs = funcs ?? new Dictionary<string, Func<List<object?>, object?>>();
    }

    private string? BuiltinOf(Expr e)
    {
        if (e is Name n) return Aliases.TryGetValue(n.Text, out string? a) ? a : null;
        if (e is Paren p) return BuiltinOf(p.Expr);
        if (e is Index ix && ix.Key is String ks)
        {
            Expr baseExpr = ix.Obj;
            while (baseExpr is Paren pp) baseExpr = pp.Expr;
            if (baseExpr is Name bn && (bn.Text == "bit32" || bn.Text == "math" || bn.Text == "string")
                && !Values.ContainsKey(bn.Text) && !Aliases.ContainsKey(bn.Text))
                return bn.Text + "." + ks.Value;
        }
        return null;
    }

    public object? Eval(Expr e)
    {
        switch (e)
        {
            case Number num:
                return num.Value is BigInteger bi && bi >= long.MinValue && bi <= long.MaxValue ? (long)bi : num.Value;
            case String str:
                return str.Value;
            case TrueE:
                return true;
            case FalseE:
                return false;
            case Nil:
                return null;
            case Paren p:
                return Eval(p.Expr);
            case Name n:
                if (Values.TryGetValue(n.Text, out object? nv)) return nv;
                throw new NotConst(n.Text);
            case UnOp u:
            {
                object? v = Eval(u.Operand);
                if (u.Op == "-")
                {
                    if (!LuaValues.IsNum(v)) throw new NotConst("neg");
                    if (v is long l && l == 0) return 0L;
                    return LuaValues.Num(-LuaValues.D(v!));
                }
                if (u.Op == "not") return LuaValues.FalseVal(v);
                if (u.Op == "#")
                {
                    if (v is string s) return (long)s.Length;
                    throw new NotConst("#");
                }
                break;
            }
            case BinOp b:
            {
                if (b.Op == "and")
                {
                    object? a = Eval(b.Left);
                    return LuaValues.FalseVal(a) ? a : Eval(b.Right);
                }
                if (b.Op == "or")
                {
                    object? a = Eval(b.Left);
                    return LuaValues.FalseVal(a) ? Eval(b.Right) : a;
                }
                object? x = Eval(b.Left);
                object? y = Eval(b.Right);
                if (b.Op is "+" or "-" or "*" or "/" or "%" or "//" or "^") return LuaValues.Arith(b.Op, x!, y!);
                if (b.Op == "..")
                {
                    if (LuaValues.IsNum(x) || LuaValues.IsNum(y)) throw new NotConst("concat number");
                    if (x is string xs && y is string ys) return xs + ys;
                    throw new NotConst("..");
                }
                if (b.Op == "==") return LuaValues.LuaEq(x, y);
                if (b.Op == "~=") return !LuaValues.LuaEq(x, y);
                if (b.Op is "<" or "<=" or ">" or ">=")
                {
                    if (x is bool || y is bool) throw new NotConst("cmp");
                    if (LuaValues.IsNum(x) && LuaValues.IsNum(y)) return Compare(LuaValues.D(x!), LuaValues.D(y!), b.Op);
                    if (x is string xstr && y is string ystr) return Compare(string.CompareOrdinal(xstr, ystr), 0, b.Op);
                    throw new NotConst("cmp");
                }
                break;
            }
            case IfExpr ie:
            {
                for (int i = 0; i < ie.Conds.Count && i < ie.Values.Count; i++)
                    if (!LuaValues.FalseVal(Eval(ie.Conds[i]))) return Eval(ie.Values[i]);
                return Eval(ie.Orelse);
            }
            case Call c:
            {
                Expr f = c.Func;
                while (f is Paren fp) f = fp.Expr;
                if (f is Name fn && Funcs.TryGetValue(fn.Text, out Func<List<object?>, object?>? ff))
                {
                    var args = new List<object?>(c.Args.Count);
                    for (int i = 0; i < c.Args.Count; i++) args.Add(Eval(c.Args[i]));
                    return ff(args);
                }
                string? path = BuiltinOf(f);
                if (path != null && path.StartsWith("bit32.", StringComparison.Ordinal))
                {
                    var args = new List<object?>(c.Args.Count);
                    for (int i = 0; i < c.Args.Count; i++)
                    {
                        object? a = Eval(c.Args[i]);
                        if (!LuaValues.IsNum(a)) throw new NotConst("bit32 arg");
                        args.Add(a);
                    }
                    return LuaValues.Bit32Call(path.Substring(6), args);
                }
                break;
            }
        }
        throw new NotConst(e.GetType().Name);
    }

    private static bool Compare(double a, double b, string op) => op switch
    {
        "<" => a < b,
        "<=" => a <= b,
        ">" => a > b,
        ">=" => a >= b,
        _ => throw new NotConst(op)
    };

    public static Expr ValueToExpr(object? v)
    {
        if (v is null) return new Nil();
        if (v is bool b) return b ? new TrueE() : new FalseE();
        if (v is string s) return new String(s);
        if (!LuaValues.IsNum(v)) throw new NotConst("value");
        double d = LuaValues.D(v);
        if (v is double dd)
        {
            if (double.IsNaN(dd)) return new BinOp("/", new Number(0L), new Number(0L));
            if (double.IsInfinity(dd))
            {
                Expr huge = new Index(new Name("math", null), new String("huge"));
                return dd < 0.0 ? new UnOp("-", huge) : huge;
            }
            if (Math.Truncate(dd) == dd && Math.Abs(dd) < 9007199254740992.0 && !(dd == 0.0 && double.IsNegative(dd)))
                return new Number((long)dd);
        }
        bool neg = v is long l0 ? l0 < 0 : d < 0.0 || d == 0.0 && double.IsNegative(d);
        if (neg)
        {
            object pos = v is long l && l != long.MinValue ? -l : (object)(-d);
            return new UnOp("-", new Number(pos));
        }
        return new Number(v);
    }
}
