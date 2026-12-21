#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Eval;
using MoonVeil.Core.Flow;

namespace MoonVeil.Core.Passes;

public sealed class PureFolder
{
    private static readonly HashSet<string> Roots = new(StringComparer.Ordinal)
    {
        "bit32", "string", "math", "table", "coroutine", "utf8", "buffer", "os", "debug"
    };

    private static readonly HashSet<string> Globals = new(StringComparer.Ordinal)
    {
        "type", "typeof", "pairs", "ipairs", "next", "select", "tostring", "tonumber", "getmetatable",
        "setmetatable", "rawget", "rawset", "rawequal", "rawlen", "unpack", "pcall", "xpcall", "error",
        "assert", "getfenv", "setfenv", "newproxy", "print", "require", "loadstring", "gcinfo"
    };

    private static readonly HashSet<string> UnsafeNames = new(StringComparer.Ordinal)
    {
        "getfenv", "setfenv", "print", "require", "loadstring", "newproxy", "os", "debug"
    };

    private static readonly string[] BuiltinNames =
    {
        "string.byte", "string.char", "string.sub", "string.rep", "string.len", "string.reverse",
        "string.lower", "string.upper", "table.concat", "table.insert", "table.remove", "table.unpack",
        "unpack", "table.pack", "table.create", "table.move", "math.floor", "math.ceil", "math.abs",
        "math.max", "math.min", "math.fmod", "math.modf", "math.sqrt", "select", "type", "typeof",
        "tostring", "tonumber", "error", "assert", "rawequal", "rawlen", "rawget", "rawset", "next",
        "pairs", "ipairs", "setmetatable", "getmetatable", "bit32.bxor", "bit32.band", "bit32.bor",
        "bit32.bnot", "bit32.lshift", "bit32.rshift", "bit32.arshift", "bit32.lrotate", "bit32.rrotate",
        "bit32.btest", "bit32.extract", "bit32.replace", "bit32.countlz", "bit32.countrz"
    };

    private readonly List<Stat> _chunk;
    private readonly Dictionary<Var, string> _aliases;
    private readonly AssignCounter _ac;
    private readonly Dictionary<Var, Function> _funcs = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Var, Function> _iife = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Var, object?> _iifeVals = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Function, bool> _pureCache = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Var, object?> _tables = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Var, object?> _extraFree;

    public int Folded { get; private set; }

    public PureFolder(List<Stat> chunk, Dictionary<Var, object?>? extraFree = null)
    {
        _chunk = chunk;
        var (aliases, ac) = Cff.FindAliases(chunk);
        _aliases = aliases;
        _ac = ac;
        foreach (var (v, n) in ac.Writes)
        {
            ac.Values.TryGetValue(v, out var val);
            if (n == 1 && val is not null)
            {
                var c = AstOps.Unparen(val);
                if (c is Function f) _funcs[v] = f;
            }
        }
        foreach (var (v, n) in ac.Writes)
        {
            if (!ac.Values.TryGetValue(v, out var val) || val is null || n != 1) continue;
            var c = AstOps.Unparen(val);
            if (c is Call call && call.Args.Count == 0 && AstOps.Unparen(call.Func) is Function f && f.Params.Count == 0)
                _iife[v] = f;
        }
        _extraFree = extraFree ?? new Dictionary<Var, object?>(ReferenceEqualityComparer.Instance);
    }

    public void Run(List<Stat>? stats = null)
    {
        stats ??= _chunk;
        if (!HasCandidate(stats)) return;
        AstOps.MapExprs(stats, AstOps.WithFunctions(x => x is Call c ? TryFold(c) : null));
    }

    private bool HasCandidate(List<Stat> stats)
    {
        foreach (var e in AstOps.IterNodes(stats))
        {
            if (e is not Call c) continue;
            var f = AstOps.Unparen(c.Func);
            if ((f is Function || (f is Name nm && nm.Var is not null && _funcs.ContainsKey(nm.Var))) && c.Args.All(ConstArg))
                return true;
        }
        return false;
    }

    private static bool ConstArg(Expr e)
    {
        e = AstOps.Unparen(e);
        if (e is Number or Ast.String or TrueE or FalseE or Nil) return true;
        return e is UnOp u && u.Op == "-" && u.Operand is Number;
    }

    private bool IsPureFunc(Function f, HashSet<Function>? stack = null)
    {
        if (_pureCache.TryGetValue(f, out bool cached)) return cached;
        stack ??= new HashSet<Function>(ReferenceEqualityComparer.Instance);
        if (stack.Contains(f)) return true;
        stack.Add(f);
        bool ok = CheckBody(f, stack);
        stack.Remove(f);
        _pureCache[f] = ok;
        return ok;
    }

    private static HashSet<Var> LocalVars(Function f)
    {
        var locs = new HashSet<Var>(ReferenceEqualityComparer.Instance);
        foreach (var p in f.PVars) if (p is not null) locs.Add(p);
        var stack = new Stack<List<Stat>>();
        stack.Push(f.Body);
        while (stack.Count > 0)
        {
            var body = stack.Pop();
            foreach (var st in body)
            {
                switch (st)
                {
                    case Local l:
                        foreach (var v in l.Vars) if (v is not null) locs.Add(v);
                        break;
                    case LocalFunction lf:
                        foreach (var v in lf.Vars) if (v is not null) locs.Add(v);
                        foreach (var p in lf.Func.PVars) if (p is not null) locs.Add(p);
                        stack.Push(lf.Func.Body);
                        break;
                    case NumFor nf:
                        foreach (var v in nf.Vars) if (v is not null) locs.Add(v);
                        break;
                    case GenFor gf:
                        foreach (var v in gf.Vars) if (v is not null) locs.Add(v);
                        break;
                }
                foreach (var b in AstOps.SubBlocks(st)) stack.Push(b);
                if (st is LocalFunction) continue;
                foreach (var e in AstOps.StatExprs(st))
                    foreach (var g in Fold.FuncsIn(e))
                    {
                        foreach (var p in g.PVars) if (p is not null) locs.Add(p);
                        stack.Push(g.Body);
                    }
            }
        }
        return locs;
    }

    private bool CheckBody(Function f, HashSet<Function> stack)
    {
        var locs = LocalVars(f);
        var probe = new List<Stat> { new Return(new List<Expr> { f }) };
        foreach (var e in AstOps.IterNodes(probe))
        {
            if (e is not Name n) continue;
            if (n.Var is null)
            {
                if (!Globals.Contains(n.Text) && !Roots.Contains(n.Text)) return false;
                if (UnsafeNames.Contains(n.Text)) return false;
            }
            else if (!locs.Contains(n.Var))
            {
                if (_aliases.TryGetValue(n.Var, out string? p))
                {
                    string root = p.Split('.')[0];
                    if (UnsafeNames.Contains(root)) return false;
                    continue;
                }
                if (_funcs.TryGetValue(n.Var, out var g) && IsPureFunc(g, new HashSet<Function>(stack, ReferenceEqualityComparer.Instance))) continue;
                if (_iife.TryGetValue(n.Var, out var h) && IsPureFunc(h, new HashSet<Function>(stack, ReferenceEqualityComparer.Instance))) continue;
                if (_extraFree.ContainsKey(n.Var)) continue;
                return false;
            }
        }
        foreach (var st in Fold.IterStats(f.Body))
        {
            if (st is Assign a)
            {
                foreach (var tg in a.Targets)
                    if (tg is Name nm && (nm.Var is null || !locs.Contains(nm.Var))) return false;
            }
            else if (st is CompoundAssign ca)
            {
                if (ca.Target is Name cn && (cn.Var is null || !locs.Contains(cn.Var))) return false;
            }
            else if (st is FunctionStat) return false;
        }
        return true;
    }

    private object? Free(Var? v, string? n) => n is not null ? FreeValue(n) : FreeValue(v!);

    private object? FreeValue(object key)
    {
        if (key is string s)
        {
            var b = LuaInterpreter.BuiltinNamed(s);
            if (b is not null) return b;
            if (Roots.Contains(s))
            {
                var t = new LTable();
                foreach (string name in BuiltinNames)
                    if (name.StartsWith(s + ".", StringComparison.Ordinal))
                    {
                        var fb = LuaInterpreter.BuiltinNamed(name);
                        if (fb is not null) t.Set(name.Substring(s.Length + 1), fb);
                    }
                return t;
            }
            throw new NotConst("global " + s);
        }
        var v = (Var)key;
        if (_aliases.TryGetValue(v, out string? p))
        {
            var b = LuaInterpreter.BuiltinNamed(p);
            if (b is not null) return b;
            if (Roots.Contains(p)) return FreeValue(p);
            throw new NotConst("alias " + p);
        }
        if (_funcs.TryGetValue(v, out var f)) return new Closure(f, new Env());
        if (_iife.TryGetValue(v, out var g))
        {
            if (!_iifeVals.TryGetValue(v, out object? val))
            {
                var interp = new LuaInterpreter(Free);
                interp.Run(new List<Stat>(), new Env(), 200000);
                var r = interp.Call(new Closure(g, new Env()), new List<object?>());
                val = r.Count > 0 ? r[0] : null;
                _iifeVals[v] = val;
            }
            return val;
        }
        if (_extraFree.TryGetValue(v, out object? extra)) return extra;
        if (_tables.TryGetValue(v, out object? tab)) return tab;
        if (_ac.Writes.TryGetValue(v, out int n) && n == 1 && _ac.Values.TryGetValue(v, out var val0) && val0 is not null)
        {
            var c = AstOps.Unparen(val0);
            if (c is Table)
            {
                var interp = new LuaInterpreter(Free);
                interp.Run(new List<Stat>(), new Env(), 200000);
                object? t = interp.Eval(c, new Env());
                _tables[v] = t;
                return t;
            }
        }
        throw new NotConst("free var");
    }

    private Expr? TryFold(Call call)
    {
        var f = AstOps.Unparen(call.Func);
        Function? fn = f as Function;
        if (fn is null && f is Name nm && nm.Var is not null && _funcs.TryGetValue(nm.Var, out var g)) fn = g;
        if (fn is null || !call.Args.All(ConstArg) || !IsPureFunc(fn)) return null;
        var interp = new LuaInterpreter(Free);
        try
        {
            interp.Run(new List<Stat>(), new Env(), 2000000);
            var env = new Env();
            var args = new List<object?>();
            foreach (var a in call.Args) args.Add(interp.Eval(a, env));
            var res = interp.Call(new Closure(fn, new Env()), args);
            if (res.Count != 1) return null;
            object? val = res[0];
            if (val is not null && val is not bool && !LuaValues.IsNum(val) && val is not string) return null;
            Folded++;
            return Evaluator.ValueToExpr(val);
        }
        catch (Exception e) when (e is NotConst or LuaError or BudgetEx or KeyNotFoundException or ArgumentException or InvalidOperationException or OverflowException or DivideByZeroException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}
