#nullable enable
using System.Numerics;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;
using static MoonVeil.Core.Ast.AstOps;

namespace MoonVeil.Core.Vm;

public sealed class Disguise
{
    public object? Field;
    public object? Magic;
    public object? Newop;
    public Dictionary<object, object?> Xors = new(NumComparer.Instance);

    public Disguise(object? field, object? magic, object? newop, Dictionary<object, object?> xors)
    {
        Field = field;
        Magic = magic;
        Newop = newop;
        Xors = xors;
    }
}

public sealed class NumComparer : IEqualityComparer<object>
{
    public static readonly NumComparer Instance = new();

    public new bool Equals(object? x, object? y) => VmOps.NumEq(x, y);

    public int GetHashCode(object o) => o is null ? 0 : VmOps.NumDbl(o).GetHashCode();
}

public static class VmOps
{
    private static readonly HashSet<string> KeepStrings = new()
    {
        "function", "table", "string", "number", "__iter", "#", "", "userdata", "boolean", "nil",
        "__index", "__newindex", "__call", "thread",
    };

    private static readonly HashSet<string> BuiltinRoots = new()
    {
        "bit32", "string", "math", "table", "coroutine", "utf8", "buffer", "os", "debug",
    };

    private static readonly HashSet<string> BuiltinGlobals = new()
    {
        "type", "typeof", "pairs", "ipairs", "next", "select", "tostring", "tonumber", "getmetatable",
        "setmetatable", "rawget", "rawset", "rawequal", "rawlen", "unpack", "pcall", "xpcall", "error",
        "assert", "getfenv", "setfenv", "newproxy", "print", "require", "loadstring", "gcinfo",
    };

    public static double NumDbl(object v) => v switch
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
        _ => Convert.ToDouble(v),
    };

    public static bool NumEq(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        try { return NumDbl(a) == NumDbl(b); }
        catch { return false; }
    }

    public static object? ToNum(double d)
    {
        if (double.IsFinite(d) && d == Math.Truncate(d) && Math.Abs(d) < 9007199254740992.0) return (long)d;
        return d;
    }

    private static object? NegNum(object? v)
    {
        if (v is null) return null;
        if (v is BigInteger bi) return -bi;
        return -NumDbl(v);
    }

    private static long? AsInt(object? v)
    {
        if (v is BigInteger bi)
            return bi >= long.MinValue && bi <= long.MaxValue ? (long)bi : (bi.Sign > 0 ? long.MaxValue : long.MinValue);
        if (v is long l) return l;
        if (v is int i) return i;
        if (v is short s) return s;
        if (v is byte b) return b;
        if (v is uint u) return u;
        if (v is ushort us) return us;
        if (v is sbyte sb) return sb;
        return null;
    }

    public static object? VmNumVal(Expr e)
    {
        switch (e)
        {
            case Number n: return n.Value;
            case Paren p: return VmNumVal(p.Expr);
            case UnOp { Op: "-" } u:
                var v = VmNumVal(u.Operand);
                return v is null ? null : NegNum(v);
            default: return null;
        }
    }

    public static object? NumKey(Expr k)
    {
        k = Unparen(k);
        if (k is Number n) return n.Value;
        if (k is UnOp { Op: "-" } u && Unparen(u.Operand) is Number n2) return NegNum(n2.Value);
        return null;
    }

    private static List<Stat> VmMapBlock(List<Stat> stats, Func<Expr, Expr?> fn)
    {
        foreach (var st in stats) VmMapStat(st, fn);
        return stats;
    }

    private static void VmMapStat(Stat st, Func<Expr, Expr?> fn)
    {
        switch (st)
        {
            case Local l:
                for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = fn(l.Exprs[i]);
                break;
            case Assign a:
                for (int i = 0; i < a.Targets.Count; i++) a.Targets[i] = fn(a.Targets[i]);
                for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = fn(a.Exprs[i]);
                break;
            case CompoundAssign ca:
                ca.Target = fn(ca.Target);
                ca.Expr = fn(ca.Expr);
                break;
            case CallStat cs:
                cs.Call = (Call)fn(cs.Call);
                break;
            case Return ret:
                for (int i = 0; i < ret.Exprs.Count; i++) ret.Exprs[i] = fn(ret.Exprs[i]);
                break;
            case While w:
                w.Cond = fn(w.Cond);
                break;
            case Repeat r:
                r.Cond = fn(r.Cond);
                break;
            case If nif:
                for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = fn(nif.Tests[i]);
                break;
            case NumFor nf:
                nf.Start = fn(nf.Start);
                nf.Stop = fn(nf.Stop);
                if (nf.Step is not null) nf.Step = fn(nf.Step);
                break;
            case GenFor gf:
                for (int i = 0; i < gf.Exprs.Count; i++) gf.Exprs[i] = fn(gf.Exprs[i]);
                break;
            case LocalFunction lf:
                VmMapBlock(lf.Func.Body, fn);
                break;
            case FunctionStat fs:
                fs.Target = fn(fs.Target);
                VmMapBlock(fs.Func.Body, fn);
                break;
        }
        foreach (var b in SubBlocks(st)) VmMapBlock(b, fn);
    }

    private static Expr VmMapExpr(Expr e, Func<Expr, Expr?> fn)
    {
        switch (e)
        {
            case BinOp b:
                b.Left = VmMapExpr(b.Left, fn);
                b.Right = VmMapExpr(b.Right, fn);
                break;
            case UnOp u:
                u.Operand = VmMapExpr(u.Operand, fn);
                break;
            case Index ix:
                ix.Obj = VmMapExpr(ix.Obj, fn);
                ix.Key = VmMapExpr(ix.Key, fn);
                break;
            case Call c:
                c.Func = VmMapExpr(c.Func, fn);
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = VmMapExpr(c.Args[i], fn);
                break;
            case Method m:
                m.Obj = VmMapExpr(m.Obj, fn);
                for (int i = 0; i < m.Args.Count; i++) m.Args[i] = VmMapExpr(m.Args[i], fn);
                break;
            case Paren p:
                p.Expr = VmMapExpr(p.Expr, fn);
                break;
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = VmMapExpr(ie.Conds[i], fn);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = VmMapExpr(ie.Values[i], fn);
                if (ie.Orelse is not null) ie.Orelse = VmMapExpr(ie.Orelse, fn);
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var f = t.Fields[i];
                    var key = f.Kind == "expr" && f.Key is Expr ke ? VmMapExpr(ke, fn) : f.Key;
                    t.Fields[i] = new TableField(f.Kind, key, VmMapExpr((Expr)f.Value, fn));
                }
                break;
        }
        return fn(e) ?? e;
    }

    private static List<Stat> IterAll(List<Stat> stats)
    {
        var res = new List<Stat>();
        var stack = new Stack<List<Stat>>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            var body = stack.Pop();
            foreach (var st in body)
            {
                res.Add(st);
                foreach (var b in SubBlocks(st)) stack.Push(b);
            }
        }
        return res;
    }

    private static List<Stat> IterStatsLike(List<Stat> stats)
    {
        var res = new List<Stat>();
        var stack = new Stack<List<Stat>>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            var body = stack.Pop();
            foreach (var st in body)
            {
                res.Add(st);
                foreach (var b in SubBlocks(st)) stack.Push(b);
                foreach (var e in StatExprs(st))
                    foreach (var f in ExprFuncs(e)) stack.Push(f.Body);
            }
        }
        return res;
    }

    private static List<Function> ExprFuncs(Expr e)
    {
        var res = new List<Function>();
        var stack = new Stack<Expr>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Function f)
            {
                res.Add(f);
                continue;
            }
            foreach (var child in ChildrenList(x))
                if (child is Expr ce) stack.Push(ce);
        }
        return res;
    }

    private static (object? Field, object? Key)? IsInstField(Expr e, InterpInfo info)
    {
        e = Unparen(e);
        if (e is Index ix && Unparen(ix.Obj) is Name n && n.Var == info.Inst)
            return (NumKey(ix.Key), null);
        return null;
    }

    private static (object? Field, object? Key)? XorField(Expr e, InterpInfo info, Dictionary<Var, string> aliases)
    {
        e = Unparen(e);
        if (e is Call c && c.Args.Count == 2 && Unparen(c.Func) is Name fn && fn.Var is not null &&
            aliases.TryGetValue(fn.Var, out var path) && path == "bit32.bxor")
        {
            var f = IsInstField(c.Args[0], info);
            var k = VmNumVal(c.Args[1]);
            if (f is not null && k is not null) return (f.Value.Field, k);
        }
        return null;
    }

    private static (object? Field, object? Magic)? MatchDisguiseBody(List<Stat> stats, InterpInfo info, Dictionary<Var, string> aliases)
    {
        var body = new List<Stat>(stats);
        if (body.Count == 2) body.Add(new Continue());
        if (body.Count != 3 || body[2] is not Continue) return null;
        if (body[0] is not CompoundAssign { Op: "-" } s0 || s0.Target is not Name tn || tn.Var != info.Pc ||
            NumVal(s0.Expr) != 1) return null;
        if (body[1] is not Assign s1 || s1.Targets.Count != 1 || s1.Targets[0] is not Index tg) return null;
        if (Unparen(tg.Obj) is not Name on || on.Var != info.Code || Unparen(tg.Key) is not Name kn || kn.Var != info.Pc) return null;
        if (s1.Exprs.Count == 0 || s1.Exprs[0] is not Table tb) return null;
        object? newop = null;
        var xors = new Dictionary<object, object?>(NumComparer.Instance);
        foreach (var fld in tb.Fields)
        {
            var fv = (Expr)fld.Value;
            var kv = fld.Key is Expr ke ? VmNumVal(ke) : null;
            if (kv is null) return null;
            if (NumEq(kv, info.Opkey))
            {
                newop = VmNumVal(fv);
                continue;
            }
            var x = XorField(fv, info, aliases);
            if (x is not null)
            {
                xors[kv] = ("xor", x.Value.Field, x.Value.Key);
            }
            else
            {
                var cv = VmNumVal(fv);
                if (cv is not null)
                {
                    xors[kv] = ("const", cv);
                }
                else
                {
                    var inf = IsInstField(fv, info);
                    if (inf is null) return null;
                    xors[kv] = ("xor", inf.Value.Field, 0);
                }
            }
        }
        if (newop is null) return null;
        return (newop, xors.Count > 0 ? xors : null);
    }

    private static (object? Field, object? Magic)? CFieldCmp(Expr c, InterpInfo info, string op)
    {
        c = Unparen(c);
        if (c is BinOp b && b.Op == op)
        {
            var f = IsInstField(b.Left, info);
            var m = VmNumVal(b.Right);
            if (f is not null && m is not null) return (f.Value.Field, m);
        }
        return null;
    }

    public static (List<Stat> Stats, List<Disguise> Rules) StripDisguises(List<Stat> stats, InterpInfo info, Dictionary<Var, string> aliases)
    {
        var rules = new List<Disguise>();
        var cur = new List<Stat>(stats);
        bool changed = true;
        while (changed && cur.Count > 0)
        {
            changed = false;
            var st = cur[0];
            if (st is Local { Exprs.Count: 0 })
            {
                cur.RemoveAt(0);
                changed = true;
                continue;
            }
            if (st is If nif && nif.Tests.Count >= 1)
            {
                var c = nif.Tests[0];
                var body = nif.Blocks[0];
                var m = CFieldCmp(c, info, "==");
                if (m is not null)
                {
                    var d = MatchDisguiseBody(body, info, aliases);
                    if (d is not null)
                    {
                        rules.Add(new Disguise(m.Value.Field, m.Value.Magic, d.Value.Field, d.Value.Magic as Dictionary<object, object?> ?? new Dictionary<object, object?>(NumComparer.Instance)));
                        var rest = new List<Stat>();
                        if (nif.Tests.Count > 1)
                            rest.Add(new If(nif.Tests.GetRange(1, nif.Tests.Count - 1), nif.Blocks.GetRange(1, nif.Blocks.Count - 1), nif.Orelse));
                        else if (nif.Orelse is not null) rest.AddRange(nif.Orelse);
                        var tail = cur.Skip(1).ToList();
                        cur = rest;
                        cur.AddRange(tail);
                        changed = true;
                        continue;
                    }
                }
                m = CFieldCmp(c, info, "~=");
                if (m is not null && nif.Tests.Count == 1 && nif.Orelse is null)
                {
                    var d = MatchDisguiseBody(cur.Skip(1).ToList(), info, aliases);
                    if (d is not null)
                    {
                        rules.Add(new Disguise(m.Value.Field, m.Value.Magic, d.Value.Field, d.Value.Magic as Dictionary<object, object?> ?? new Dictionary<object, object?>(NumComparer.Instance)));
                        cur = new List<Stat>(body);
                        changed = true;
                        continue;
                    }
                }
            }
        }
        return (cur, rules);
    }

    private static void NegLiterals(List<Stat> stats)
    {
        VmMapBlock(stats, e => VmMapExpr(e, x =>
        {
            if (x is UnOp { Op: "-" } u && u.Operand is Number n)
                return new Number(NegNum(n.Value)!);
            return null;
        }));
    }

    private static void LocalsToAssign(List<Stat> stats)
    {
        var outList = new List<Stat>();
        foreach (var st in stats)
        {
            foreach (var b in SubBlocks(st)) LocalsToAssign(b);
            switch (st)
            {
                case Local l:
                    if (l.Exprs.Count > 0)
                    {
                        var targets = new List<Expr>(l.Names.Count);
                        for (int i = 0; i < l.Names.Count; i++)
                            targets.Add(new Name(l.Names[i], i < l.Vars.Count ? l.Vars[i] : null));
                        outList.Add(new Assign(targets, new List<Expr>(l.Exprs)));
                    }
                    continue;
                case CompoundAssign { Op: ".." } ca when Unparen(ca.Target) is Name nm:
                    outList.Add(new Assign(new List<Expr> { new Name(nm.Text, nm.Var) },
                        new List<Expr> { new BinOp("..", new Name(nm.Text, nm.Var), ca.Expr) }));
                    continue;
            }
            outList.Add(st);
        }
        stats.Clear();
        stats.AddRange(outList);
    }

    private static void StripParens(List<Stat> stats)
    {
        VmMapBlock(stats, e => VmMapExpr(e, x =>
            x is Paren p && p.Expr is not Call and not Method and not Vararg ? p.Expr : null));
    }

    private static bool IsErrorCall(Stat st) =>
        st is CallStat cs && Unparen(cs.Call.Func) is Name n && n.Text == "error";

    private static bool Terminates(List<Stat> stats)
    {
        if (stats.Count == 0) return false;
        var last = stats[^1];
        if (last is Continue or Break or Return || IsErrorCall(last)) return true;
        if (last is If nif && nif.Orelse is not null)
            return nif.Blocks.All(Terminates) && Terminates(nif.Orelse);
        return false;
    }

    private static (Expr Cond, bool Neg) NegateCond(Expr c)
    {
        if (c is UnOp { Op: "not" } u) return (u.Operand, true);
        if (c is BinOp { Op: "~=" } b) return (new BinOp("==", b.Left, b.Right), true);
        return (c, false);
    }

    private static List<Stat> NormBlock(List<Stat> stats, bool top = false)
    {
        var outList = new List<Stat>();
        int i = 0;
        var src = new List<Stat>(stats);
        while (i < src.Count)
        {
            var st = src[i];
            var t = st.Kind;
            if (IsErrorCall(st))
            {
                outList.Add(st);
                return outList;
            }
            if (st is If nif)
            {
                var tests = new List<Expr>(nif.Tests);
                var blocks = nif.Blocks.Select(b => NormBlock(b)).ToList();
                List<Stat>? orelse = nif.Orelse is not null && nif.Orelse.Count > 0 ? NormBlock(nif.Orelse) : null;
                var rest = src.GetRange(i + 1, src.Count - i - 1);
                if (tests.Count == 1 && orelse is null && Terminates(blocks[0]) && rest.Count > 0)
                {
                    orelse = NormBlock(rest, top);
                    rest.Clear();
                }
                if (tests.Count == 1 && orelse is not null)
                {
                    var tup = NegateCond(tests[0]);
                    if (tup.Neg)
                    {
                        var b0 = blocks[0];
                        tests = new List<Expr> { tup.Cond };
                        blocks = new List<List<Stat>> { orelse };
                        orelse = b0;
                    }
                }
                if (tests.Count == 1 && blocks[0].Count == 0 && orelse is not null)
                {
                    var c = tests[0];
                    tests = new List<Expr> { new UnOp("not", c) };
                    blocks = new List<List<Stat>> { orelse };
                    orelse = null;
                }
                outList.Add(new If(tests, blocks, orelse is not null && orelse.Count > 0 ? orelse : null));
                if (rest.Count == 0)
                {
                    if (top && !Terminates(outList)) outList.Add(new Continue());
                    return outList;
                }
                i++;
                continue;
            }
            if (st is Do d) d.Body = NormBlock(d.Body);
            else if (st is While w) w.Body = NormBlock(w.Body);
            else if (st is Repeat r) r.Body = NormBlock(r.Body);
            else if (st is NumFor nf) nf.Body = NormBlock(nf.Body);
            else if (st is GenFor gf) gf.Body = NormBlock(gf.Body);
            outList.Add(st);
            if (t is NodeKind.Continue or NodeKind.Break or NodeKind.Return) return outList;
            i++;
        }
        if (top && !Terminates(outList)) outList.Add(new Continue());
        return outList;
    }

    private static void SplitMulti(List<Stat> stats)
    {
        List<Stat> fix(List<Stat> lst)
        {
            var outList = new List<Stat>();
            foreach (var st in lst)
            {
                if (st is Assign a && a.Targets.Count > 1 && a.Targets.Count == a.Exprs.Count &&
                    a.Exprs.All(e => e is not Call and not Method and not Vararg))
                {
                    for (int i = 0; i < a.Targets.Count; i++)
                        outList.Add(new Assign(new List<Expr> { a.Targets[i] }, new List<Expr> { a.Exprs[i] }));
                }
                else
                {
                    foreach (var b in SubBlocks(st)) fix(b);
                    outList.Add(st);
                }
            }
            lst.Clear();
            lst.AddRange(outList);
            return lst;
        }
        fix(stats);
    }

    private static List<object> AbstractNumbers(List<Stat> stats, InterpInfo info)
    {
        var keys = new List<object>();
        object KName(object v)
        {
            if (!keys.Any(k => NumEq(k, v))) keys.Add(v);
            return "N" + (keys.FindIndex(k => NumEq(k, v)) + 1);
        }
        bool PlainReg(Expr o) => Unparen(o) is Name n && n.Text is "R" or "UPV" or "PROTOS" or "CODE";
        VmMapBlock(stats, e => VmMapExpr(e, x =>
        {
            if (x is Index ix && ix.Key is Number nk)
            {
                var v = nk.Value;
                var iv = AsInt(v);
                bool small = NumEq(v, 1) || NumEq(v, 2) || NumEq(v, 3);
                if (iv is not null && (Math.Abs(iv.Value) >= 256 || (iv.Value > 3 && !PlainReg(ix.Obj))))
                    return new Index(ix.Obj, new Name((string)KName(v), null));
                if (small && !PlainReg(ix.Obj))
                    return new Index(ix.Obj, new Name("b", null));
            }
            if (x is Table t)
            {
                var nf = new List<TableField>(t.Fields.Count);
                foreach (var f in t.Fields)
                {
                    var kind = f.Kind;
                    var k = f.Key;
                    var v = f.Value;
                    if (kind == "expr" && k is Number kn)
                    {
                        var kv = kn.Value;
                        var iv = AsInt(kv);
                        if (iv is not null && Math.Abs(iv.Value) >= 256) k = new Name((string)KName(kv), null);
                        else if (NumEq(kv, 1) || NumEq(kv, 2) || NumEq(kv, 3)) k = new Name("b", null);
                        if (v is Number nv && (NumEq(nv.Value, 1) || NumEq(nv.Value, 2) || NumEq(nv.Value, 3)))
                            v = new Name("b", null);
                    }
                    nf.Add(new TableField(kind, k, v));
                }
                nf.Sort((a, bb) => string.CompareOrdinal(
                    a.Kind == "expr" ? Printer.ToSource(new List<Stat> { new Return(new List<Expr> { (Expr)a.Value }) }) : "",
                    bb.Kind == "expr" ? Printer.ToSource(new List<Stat> { new Return(new List<Expr> { (Expr)bb.Value }) }) : ""));
                t.Fields = nf;
            }
            return null;
        }));
        foreach (var st in IterStatsLike(stats))
        {
            if (st is Assign a && a.Targets.Count == 1 && a.Targets[0] is Index ix && ix.Key is Name kn &&
                kn.Text == "b" && a.Exprs.Count > 0 && a.Exprs[0] is Number n &&
                (NumEq(n.Value, 1) || NumEq(n.Value, 2) || NumEq(n.Value, 3)))
                a.Exprs[0] = new Name("b", null);
        }
        return keys;
    }

    private static void MergeElseif(List<Stat> stats)
    {
        foreach (var st in IterAll(stats))
        {
            if (st is not If nif) continue;
            while (nif.Orelse is not null && nif.Orelse.Count == 1 && nif.Orelse[0] is If inner)
            {
                nif.Tests.AddRange(inner.Tests);
                nif.Blocks.AddRange(inner.Blocks);
                nif.Orelse = inner.Orelse;
            }
        }
    }

    public sealed class Canon
    {
        public readonly InterpInfo Info;
        public readonly Dictionary<Var, string> Aliases;
        public readonly Dictionary<Var, string> Roles;
        public readonly Dictionary<Var, string> Temps = new();
        public readonly List<object> Fields = new();
        public readonly List<string> Strings = new();
        public readonly List<(string Name, object? Key)> Xorkeys = new();
        public List<object> Numkeys = new();
        public object? Newop;

        public Canon(InterpInfo info, Dictionary<Var, string> aliases, Dictionary<Var, string> roles)
        {
            Info = info;
            Aliases = aliases;
            Roles = roles;
        }

        private string Field(object f)
        {
            if (!Fields.Any(x => NumEq(x, f))) Fields.Add(f);
            return "F" + (Fields.FindIndex(x => NumEq(x, f)) + 1);
        }

        private string NameOf(Name e)
        {
            var v = e.Var;
            if (v is null) return e.Text;
            if (Roles.TryGetValue(v, out var role)) return role;
            if (Aliases.TryGetValue(v, out var alias)) return alias;
            if (!Temps.ContainsKey(v)) Temps[v] = "T" + (Temps.Count + 1);
            return Temps[v];
        }

        private string NameForDecl(string text, Var? v) => v is not null ? NameOf(new Name(text, v)) : text;

        private Expr? Fn(Expr x)
        {
            switch (x)
            {
                case Name n:
                    return new Name(NameOf(n), null);
                case Index ix:
                    var o = Unparen(ix.Obj);
                    var kv = NumKey(ix.Key);
                    if (o is Name on && on.Text == "I" && kv is not null)
                        return new Name(NumEq(kv, Info.Opkey) ? "I.OP" : "I." + Field(kv), null);
                    return null;
                case Call c:
                    var fn = Unparen(c.Func);
                    if (fn is Name fName && fName.Text == "bit32.bxor" && c.Args.Count == 2)
                    {
                        var a0 = Unparen(c.Args[0]);
                        var key = VmNumVal(c.Args[1]);
                        if (a0 is Name an && an.Text.StartsWith("I.F", StringComparison.Ordinal) && key is not null)
                        {
                            Xorkeys.Add((an.Text, key));
                            return new Call(new Name("XOR", null), new List<Expr> { a0 });
                        }
                    }
                    return null;
                case Ast.String s:
                    if (KeepStrings.Contains(s.Value)) return null;
                    if (!Strings.Contains(s.Value)) Strings.Add(s.Value);
                    return new Name("S" + (Strings.IndexOf(s.Value) + 1), null);
                default:
                    return null;
            }
        }

        private Expr Visit(Expr x)
        {
            if (x is Function f)
            {
                VmMapBlock(f.Body, e => VmMapExpr(e, Visit));
                for (int i = 0; i < f.Params.Count; i++) f.Params[i] = "P";
                f.PVars.Clear();
            }
            return Fn(x) ?? x;
        }

        public string Rewrite(List<Stat> stats)
        {
            var st2 = stats.Select(s => (Stat)Clone(s)).ToList();
            VmMapBlock(st2, e => VmMapExpr(e, Visit));
            foreach (var node in IterStatsLike(st2))
            {
                switch (node)
                {
                    case NumFor nf:
                        nf.VarName = NameForDecl(nf.VarName, nf.Vars.Count > 0 ? nf.Vars[0] : null);
                        break;
                    case GenFor gf:
                        for (int i = 0; i < gf.Names.Count; i++)
                            gf.Names[i] = NameForDecl(gf.Names[i], i < gf.Vars.Count ? gf.Vars[i] : null);
                        break;
                    case Local l:
                        for (int i = 0; i < l.Names.Count; i++)
                            l.Names[i] = NameForDecl(l.Names[i], i < l.Vars.Count ? l.Vars[i] : null);
                        break;
                }
            }
            LocalsToAssign(st2);
            NegLiterals(st2);
            StripParens(st2);
            SplitMulti(st2);
            st2 = NormBlock(st2, true);
            MergeElseif(st2);
            Numkeys = AbstractNumbers(st2, Info);
            foreach (var st in IterStatsLike(st2))
            {
                if (st is Assign a && a.Targets.Count == 1 && a.Targets[0] is Name n &&
                    n.Text == "I.OP" && a.Exprs.Count > 0 && a.Exprs[0] is Number num)
                {
                    Newop = num.Value;
                    a.Exprs[0] = new Name("OPV", null);
                }
            }
            VmMapBlock(st2, e => VmMapExpr(e, x =>
            {
                if (x is BinOp b && IsCmp(b.Op) && b.Left is BinOp lb && IsCmp(lb.Op))
                    b.Left = new Paren(b.Left);
                return null;
            }));
            return Printer.ToSource(st2);
        }

        private static bool IsCmp(string op) => op is "<" or ">" or "<=" or ">=" or "==" or "~=";
    }

    public static Dictionary<Var, string> InterpRoles(InterpInfo info, Dictionary<Var, string> chunkAliases)
    {
        var roles = new Dictionary<Var, string>
        {
            [info.R] = "R", [info.Inst] = "I", [info.Pc] = "PC", [info.Code] = "CODE",
            [info.Protos] = "PROTOS", [info.Va] = "VA", [info.Op] = "OP",
        };
        if (info.Top is not null) roles[info.Top] = "TOP";
        foreach (var (v, mode) in info.Weak)
        {
            if (v is null) continue;
            if (mode == "vs") roles[v] = "OPEN";
            else if (mode == "ks") roles[v] = "ITERCO";
        }
        return roles;
    }

    public static List<Function> EnclosingChain(List<Stat> chunk, Function target)
    {
        var path = new List<Function>();
        bool VisitStats(List<Stat> stats, List<Function> chain)
        {
            foreach (var st in stats)
            {
                foreach (var f in ExprFuncsFromStat(st))
                {
                    if (ReferenceEquals(f, target))
                    {
                        path.AddRange(chain);
                        return true;
                    }
                    if (VisitStats(f.Body, new List<Function>(chain) { f })) return true;
                }
                foreach (var b in SubBlocks(st))
                    if (VisitStats(b, chain)) return true;
            }
            return false;
        }
        VisitStats(chunk, new List<Function>());
        return path;
    }

    private static List<Function> ExprFuncsFromStat(Stat st)
    {
        var res = new List<Function>();
        foreach (var e in StatExprs(st)) res.AddRange(ExprFuncs(e));
        return res;
    }

    private static Dictionary<Var, Expr> DefsIn(List<Stat> stats)
    {
        var res = new Dictionary<Var, Expr>();
        foreach (var st in IterAll(stats))
        {
            switch (st)
            {
                case Local l:
                    for (int i = 0; i < l.Names.Count && i < l.Exprs.Count; i++)
                        if (i < l.Vars.Count && !res.ContainsKey(l.Vars[i])) res[l.Vars[i]] = l.Exprs[i];
                    break;
                case LocalFunction lf:
                    if (lf.Vars.Count > 0 && !res.ContainsKey(lf.Vars[0])) res[lf.Vars[0]] = lf.Func;
                    break;
                case Assign a when a.Targets.Count == a.Exprs.Count:
                    for (int i = 0; i < a.Targets.Count; i++)
                        if (a.Targets[i] is Name n && n.Var is not null && !res.ContainsKey(n.Var)) res[n.Var] = a.Exprs[i];
                    break;
            }
        }
        return res;
    }

    private static bool IsPackFunc(Function f)
    {
        if (!f.IsVararg || f.Body.Count != 1 || f.Body[0] is not Return ret || ret.Exprs.Count != 2) return false;
        if (ret.Exprs[0] is not Table t || t.Fields.Count != 1 || t.Fields[0].Value is not Vararg) return false;
        var c = Unparen(ret.Exprs[1]);
        return c is Call call && call.Args.Count == 2 && call.Args[0] is String s && s.Value == "#" && call.Args[1] is Vararg;
    }

    public static Dictionary<Var, string> ClassifyFree(InterpInfo info, List<Stat> chunk, Dictionary<Var, string> aliases)
    {
        var roles = InterpRoles(info, aliases);
        var f = info.Func;
        var chain = EnclosingChain(chunk, f);
        if (chain.Count > 0)
        {
            var parent = chain[^1];
            if (parent.Params.Count >= 2)
            {
                roles[parent.PVars[0]] = "PROTO";
                roles[parent.PVars[1]] = "UPV";
            }
            foreach (var (v, ex0) in DefsIn(parent.Body))
            {
                var ex = Unparen(ex0);
                if (ex is Function fn)
                {
                    if (IsPackFunc(fn)) roles[v] = "PACK";
                    else if (fn.Params.Count == 3 && fn.Body.Count == 2 && fn.Body[1] is Return ret && ret.Exprs.Count == 2)
                        roles[v] = "UNPACK";
                }
            }
        }
        if (chain.Count >= 2)
        {
            var gp = chain[^2];
            foreach (var (v, ex0) in DefsIn(gp.Body))
            {
                var ex = Unparen(ex0);
                if (ReferenceEquals(ex, chain[^1])) roles[v] = "WRAP";
                else if (ex is Call c && c.Args.Count == 0 && Unparen(c.Func) is Name n && n.Var is not null &&
                         aliases.TryGetValue(n.Var, out var path) && path == "getfenv")
                    roles[v] = "ENV";
            }
            foreach (var st in gp.Body)
                if (st is LocalFunction lf && ReferenceEquals(lf.Func, chain[^1]) && lf.Vars.Count > 0)
                    roles[lf.Vars[0]] = "WRAP";
        }
        return roles;
    }

    public static Dictionary<Var, string> FindAliases(List<Stat> stats)
    {
        var ac = new AliasCounter();
        ac.Scan(stats);
        var env = new HashSet<Var>();
        foreach (var (v, n) in ac.Writes)
        {
            if (n != 1 || !ac.Values.TryGetValue(v, out var val) || val is null) continue;
            var c = Unparen(val);
            if (c is Call call && call.Args.Count == 0 && Unparen(call.Func) is Name fn && fn.Var is null && fn.Text == "getfenv")
                env.Add(v);
        }
        var al = new Dictionary<Var, string>();
        foreach (var (v, n) in ac.Writes)
        {
            if (n != 1 || !ac.Values.TryGetValue(v, out var val) || val is null) continue;
            var path = BuiltinPath(val, env);
            if (path is not null) al[v] = path;
        }
        return al;
    }

    private static string? BuiltinPath(Expr e, HashSet<Var> env)
    {
        e = Unparen(e);
        if (e is Name n && n.Var is null && (BuiltinGlobals.Contains(n.Text) || BuiltinRoots.Contains(n.Text)))
            return n.Text;
        if (e is Index ix && ix.Key is String sk)
        {
            string k = sk.Value;
            var o = Unparen(ix.Obj);
            if (o is Name on && on.Var is not null && env.Contains(on.Var) && (BuiltinGlobals.Contains(k) || BuiltinRoots.Contains(k)))
                return k;
            if (o is Name on2 && on2.Var is null && BuiltinRoots.Contains(on2.Text)) return on2.Text + "." + k;
            if (o is Index ix2 && ix2.Key is String sk2 && Unparen(ix2.Obj) is Name on3 && on3.Var is not null &&
                env.Contains(on3.Var) && BuiltinRoots.Contains(sk2.Value))
                return sk2.Value + "." + k;
        }
        return null;
    }

    private sealed class AliasCounter
    {
        public readonly Dictionary<Var, int> Writes = new();
        public readonly Dictionary<Var, Expr?> Values = new();

        private void W(Var? v, Expr? val)
        {
            if (v is null) return;
            Writes[v] = Writes.TryGetValue(v, out int n) ? n + 1 : 1;
            Values[v] = val;
        }

        public void Scan(List<Stat> stats)
        {
            foreach (var st in stats)
            {
                switch (st)
                {
                    case Local l:
                    {
                        int ne = l.Exprs.Count;
                        bool multi = ne > 0 && Unparen(l.Exprs[^1]) is Call or Method or Vararg && l.Exprs[^1] is not Paren;
                        for (int i = 0; i < l.Names.Count; i++)
                        {
                            bool single = i < ne - 1 || (i == ne - 1 && !(multi && l.Names.Count > ne));
                            var v = i < l.Vars.Count ? l.Vars[i] : null;
                            if (single && i < ne) W(v, l.Exprs[i]);
                            else if (i >= ne - 1 && multi) W(v, null);
                        }
                        break;
                    }
                    case Assign a:
                    {
                        int ne = a.Exprs.Count;
                        bool multi = ne > 0 && a.Exprs[^1] is Call or Method or Vararg;
                        for (int i = 0; i < a.Targets.Count; i++)
                        {
                            if (a.Targets[i] is not Name n || n.Var is null) continue;
                            bool single = i < ne - 1 || (i == ne - 1 && !(multi && a.Targets.Count > ne));
                            W(n.Var, single && i < ne ? a.Exprs[i] : null);
                        }
                        break;
                    }
                    case CompoundAssign ca:
                        if (Unparen(ca.Target) is Name cn) W(cn.Var, null);
                        break;
                    case LocalFunction lf:
                        if (lf.Vars.Count > 0) W(lf.Vars[0], lf.Func);
                        break;
                    case NumFor nf:
                        if (nf.Vars.Count > 0) W(nf.Vars[0], null);
                        break;
                    case GenFor gf:
                        foreach (var v in gf.Vars) W(v, null);
                        break;
                }
                foreach (var b in SubBlocks(st)) Scan(b);
                foreach (var e in StatExprs(st)) ScanExpr(e);
            }
        }

        private void ScanExpr(Expr e)
        {
            foreach (var f in ExprFuncs(e))
            {
                foreach (var v in f.PVars)
                {
                    W(v, null);
                    W(v, null);
                }
                Scan(f.Body);
            }
        }
    }
}
