#nullable enable
using System.Diagnostics;
using System.Globalization;
using System.Text;
using MoonVeil.Core;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;

namespace MoonVeil.Core.Eval;

public static class LuauFolder
{
    private static readonly HashSet<string> SafeGlobals = new(StringComparer.Ordinal)
    {
        "string", "math", "bit32", "table", "utf8", "buffer", "select", "type", "typeof", "tostring",
        "tonumber", "ipairs", "pairs", "next", "unpack", "rawget", "rawset", "rawequal", "rawlen",
        "error", "assert", "pcall", "setmetatable", "getmetatable"
    };

    private static readonly HashSet<string> BuiltinRoots = new(StringComparer.Ordinal)
    {
        "bit32", "string", "math", "table", "coroutine", "utf8", "buffer", "os", "debug"
    };

    private static readonly HashSet<string> BuiltinGlobals = new(StringComparer.Ordinal)
    {
        "type", "typeof", "pairs", "ipairs", "next", "select", "tostring", "tonumber", "getmetatable",
        "setmetatable", "rawget", "rawset", "rawequal", "rawlen", "unpack", "pcall", "xpcall", "error",
        "assert", "getfenv", "setfenv", "newproxy", "print", "require", "loadstring", "gcinfo"
    };

    private static readonly HashSet<string> AllowedCalls = new(StringComparer.Ordinal)
    {
        "string.char", "string.sub", "string.rep", "string.reverse", "string.upper", "string.lower",
        "string.byte", "bit32.bxor", "string.format", "table.concat"
    };

    public static int Run(List<Stat> chunk)
    {
        var H = new Helpers(chunk);
        List<Expr> cands = Collect(chunk, H);
        if (cands.Count == 0) return 0;
        var need = new HashSet<Var>();
        for (int i = 0; i < cands.Count; i++) Deps(cands[i], H, need);
        var stmts = new List<Stat>();
        var seen = new HashSet<Stat>();
        for (int i = 0; i < chunk.Count; i++)
        {
            Stat st = chunk[i];
            var vs = new HashSet<Var>();
            if (st is Local l)
                for (int j = 0; j < l.Vars.Count; j++) vs.Add(l.Vars[j]);
            else if (st is LocalFunction lf)
                for (int j = 0; j < lf.Vars.Count; j++) vs.Add(lf.Vars[j]);
            bool hit = false;
            foreach (Var v in vs) if (need.Contains(v)) { hit = true; break; }
            if (!hit || !seen.Add(st)) continue;
            if (st is Local ml && ml.Names.Count > 1)
            {
                for (int j = 0; j < ml.Names.Count; j++)
                {
                    Var? v = j < ml.Vars.Count ? ml.Vars[j] : null;
                    if (v is null || !need.Contains(v)) continue;
                    var attrs = new List<string?>();
                    if (j < ml.Attribs.Count) attrs.Add(ml.Attribs[j]);
                    stmts.Add(new Local(new List<string> { ml.Names[j] },
                        new List<Expr> { ml.Exprs[j] }, attrs, new List<Var> { v }));
                }
            }
            else stmts.Add(st);
        }

        var saves = new List<Action>();
        var savedVars = new HashSet<Var>();
        void RenameVar(Var v) => v.Name = "_v" + v.Id.ToString(CultureInfo.InvariantCulture);

        var renameTargets = new List<Node>();
        renameTargets.AddRange(AstOps.WalkBlock(stmts));
        for (int i = 0; i < cands.Count; i++) renameTargets.AddRange(AstOps.Walk(cands[i]));
        for (int i = 0; i < renameTargets.Count; i++)
        {
            if (renameTargets[i] is Name nm && nm.Var is not null)
            {
                Var v = nm.Var;
                if (!savedVars.Contains(v))
                {
                    string oldVar = v.Name;
                    saves.Add(() => v.Name = oldVar);
                    savedVars.Add(v);
                    RenameVar(v);
                }
                string old = nm.Text;
                saves.Add(() => nm.Text = old);
                nm.Text = "_v" + v.Id.ToString(CultureInfo.InvariantCulture);
            }
        }
        var allStats = new List<Stat>();
        allStats.AddRange(AstOps.WalkBlock(stmts).OfType<Stat>());
        for (int i = 0; i < cands.Count; i++)
        {
            foreach (Node node in AstOps.Walk(cands[i]))
                if (node is Function f) allStats.AddRange(AstOps.WalkBlock(f.Body).OfType<Stat>());
        }
        for (int i = 0; i < allStats.Count; i++)
        {
            Stat s = allStats[i];
            if (s is Local sl)
            {
                for (int j = 0; j < sl.Vars.Count && j < sl.Names.Count; j++)
                {
                    Var v = sl.Vars[j];
                    if (!savedVars.Contains(v)) continue;
                    int k = j;
                    string old = sl.Names[k];
                    saves.Add(() => sl.Names[k] = old);
                    sl.Names[k] = "_v" + v.Id.ToString(CultureInfo.InvariantCulture);
                }
            }
            else if (s is LocalFunction sf && sf.Vars.Count > 0 && savedVars.Contains(sf.Vars[0]))
            {
                string old = sf.Name;
                saves.Add(() => sf.Name = old);
                sf.Name = "_v" + sf.Vars[0].Id.ToString(CultureInfo.InvariantCulture);
            }
            else if (s is NumFor nf && nf.Vars.Count > 0 && savedVars.Contains(nf.Vars[0]))
            {
                string old = nf.VarName;
                saves.Add(() => nf.VarName = old);
                nf.VarName = "_v" + nf.Vars[0].Id.ToString(CultureInfo.InvariantCulture);
            }
            else if (s is GenFor gf)
            {
                for (int j = 0; j < gf.Vars.Count && j < gf.Names.Count; j++)
                {
                    Var v = gf.Vars[j];
                    if (!savedVars.Contains(v)) continue;
                    int k = j;
                    string old = gf.Names[k];
                    saves.Add(() => gf.Names[k] = old);
                    gf.Names[k] = "_v" + v.Id.ToString(CultureInfo.InvariantCulture);
                }
            }
        }
        var fnStats = new List<Function>();
        for (int i = 0; i < renameTargets.Count; i++) if (renameTargets[i] is Function f) fnStats.Add(f);
        for (int i = 0; i < fnStats.Count; i++)
        {
            Function f = fnStats[i];
            for (int j = 0; j < f.PVars.Count && j < f.Params.Count; j++)
            {
                Var v = f.PVars[j];
                if (!savedVars.Contains(v)) continue;
                int k = j;
                string old = f.Params[k];
                saves.Add(() => f.Params[k] = old);
                f.Params[k] = "_v" + v.Id.ToString(CultureInfo.InvariantCulture);
            }
        }

        string script;
        try
        {
            var lines = new List<string>
            {
                "require = function() error(\"require is disabled\", 0) end",
                "local __hex = function(s) return (string.gsub(s, \".\", function(c) return string.format(\"%02x\", string.byte(c)) end)) end",
                "local function __out(i, ok, v)",
                "  if not ok then print(i .. \" E\") return end",
                "  local t = type(v)",
                "  if t == \"string\" then print(i .. \" S \" .. __hex(v))",
                "  elseif t == \"number\" then print(i .. \" N \" .. string.format(\"%.17g\", v))",
                "  elseif t == \"boolean\" then print(i .. \" B \" .. tostring(v))",
                "  else print(i .. \" X\") end",
                "end",
                Printer.ToSource(stmts)
            };
            for (int i = 0; i < cands.Count; i++)
                lines.Add("__out(" + i.ToString(CultureInfo.InvariantCulture) + ", pcall(function() return " + Printer.ExprToSource(cands[i]) + " end))");
            script = string.Join("\n", lines);
        }
        finally
        {
            for (int i = saves.Count - 1; i >= 0; i--) saves[i]();
        }

        string outText = RunLuau(script);
        var results = new Dictionary<int, Expr>();
        string[] outLines = outText.Split('\n');
        for (int i = 0; i < outLines.Length; i++)
        {
            string[] parts = outLines[i].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0].Length == 0 || !parts[0].All(char.IsDigit)) continue;
            int idx = int.Parse(parts[0], CultureInfo.InvariantCulture);
            if (parts[1] == "S")
            {
                string hex = parts.Length > 2 ? parts[2] : "";
                var sb = new StringBuilder(hex.Length / 2);
                for (int j = 0; j + 1 < hex.Length; j += 2)
                    sb.Append((char)int.Parse(hex.Substring(j, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                results[idx] = new Ast.String(sb.ToString());
            }
            else if (parts[1] == "N")
            {
                double v = double.Parse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture);
                object n = v == Math.Truncate(v) && Math.Abs(v) < 9007199254740992.0 ? (object)(long)v : v;
                results[idx] = new Number(n);
            }
            else if (parts[1] == "B") results[idx] = parts[2] == "true" ? new TrueE() : new FalseE();
        }
        if (results.Count == 0) return 0;
        var repl = new Dictionary<Expr, Expr>();
        for (int i = 0; i < cands.Count; i++)
            if (results.TryGetValue(i, out Expr? r)) repl[cands[i]] = r;
        Func<Expr, Expr?> fn = x => repl.TryGetValue(x, out Expr? r) ? r : null;
        FMapExprs(chunk, FWithFunctions(fn));
        return repl.Count;
    }

    private static string RunLuau(string script)
    {
        string dir = Path.GetTempPath();
        string path = Path.Combine(dir, "mvfold_" + Guid.NewGuid().ToString("N") + ".luau");
        File.WriteAllBytes(path, Encoding.Latin1.GetBytes(script));
        try
        {
            var psi = new ProcessStartInfo(Luau.Exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(path);
            using Process? p = Process.Start(psi);
            if (p is null) return "";
            string stdout = p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            if (!p.WaitForExit(60_000))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                return "";
            }
            return stdout;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            return "";
        }
        finally
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private static void Deps(Expr e, Helpers h, HashSet<Var> acc)
    {
        if (e is null) return;
        var hit = new List<Name>();
        foreach (Node node in AstOps.Walk(e))
            if (node is Name nm && nm.Var is not null && (h.Pure.Contains(nm.Var) || h.Alias.ContainsKey(nm.Var) || h.Cache.ContainsKey(nm.Var)))
                hit.Add(nm);
        for (int i = 0; i < hit.Count; i++)
        {
            Var v = hit[i].Var!;
            if (!acc.Add(v)) continue;
            if (h.Funcs.TryGetValue(v, out var pair)) Deps(pair.Func, h, acc);
        }
    }

    private static Expr FUnparen(Expr e)
    {
        while (e is Paren p) e = p.Expr;
        return e;
    }

    private static string? BuiltinPath(Expr e0)
    {
        Expr e = FUnparen(e0);
        if (e is Name n && n.Var is null && (BuiltinGlobals.Contains(n.Text) || BuiltinRoots.Contains(n.Text))) return n.Text;
        if (e is Index ix && ix.Key is String ks)
        {
            Expr o = FUnparen(ix.Obj);
            if (o is Name on && on.Var is null && BuiltinRoots.Contains(on.Text)) return on.Text + "." + ks.Value;
        }
        return null;
    }

    private static List<Expr> FStatExprs(Stat st)
    {
        switch (st)
        {
            case Local l: return l.Exprs;
            case Assign a:
            {
                var outp = new List<Expr>(a.Targets.Count + a.Exprs.Count);
                outp.AddRange(a.Targets);
                outp.AddRange(a.Exprs);
                return outp;
            }
            case CallStat cs: return new List<Expr> { cs.Call };
            case If nif: return nif.Tests;
            case Return ret: return ret.Exprs;
            case CompoundAssign ca: return new List<Expr> { ca.Target, ca.Expr };
            case While w: return new List<Expr> { w.Cond };
            case Repeat rp: return new List<Expr> { rp.Cond };
            case NumFor nf:
            {
                var outp = new List<Expr> { nf.Start, nf.Stop };
                if (nf.Step is not null) outp.Add(nf.Step);
                return outp;
            }
            case GenFor gf: return gf.Exprs;
            case LocalFunction lf: return new List<Expr> { lf.Func };
            case FunctionStat fs: return new List<Expr> { fs.Target, fs.Func };
            default: return new List<Expr>();
        }
    }

    private static List<List<Stat>> FSubBlocks(Stat st)
    {
        switch (st)
        {
            case Do d: return new List<List<Stat>> { d.Body };
            case While w: return new List<List<Stat>> { w.Body };
            case Repeat r: return new List<List<Stat>> { r.Body };
            case NumFor nf: return new List<List<Stat>> { nf.Body };
            case GenFor gf: return new List<List<Stat>> { gf.Body };
            case If nif:
            {
                var outp = new List<List<Stat>>(nif.Blocks);
                if (nif.Orelse is not null) outp.Add(nif.Orelse);
                return outp;
            }
            default: return new List<List<Stat>>();
        }
    }

    private static IEnumerable<Stat> FIterStats(IReadOnlyList<Stat> stats)
    {
        var stack = new Stack<IReadOnlyList<Stat>>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            IReadOnlyList<Stat> list = stack.Pop();
            for (int i = 0; i < list.Count; i++)
            {
                Stat st = list[i];
                yield return st;
                List<List<Stat>> blocks = FSubBlocks(st);
                for (int j = blocks.Count - 1; j >= 0; j--) stack.Push(blocks[j]);
                List<Expr> exprs = FStatExprs(st);
                for (int j = 0; j < exprs.Count; j++)
                {
                    foreach (Node node in AstOps.Walk(exprs[j]))
                        if (node is Function f) stack.Push(f.Body);
                }
            }
        }
    }

    private static List<Expr> FChildrenExprs(Expr e)
    {
        var outp = new List<Expr>();
        List<Node> kids = AstOps.ChildrenList(e);
        for (int i = 0; i < kids.Count; i++) if (kids[i] is Expr child) outp.Add(child);
        return outp;
    }

    private static Expr FWalkExpr(Expr e, Func<Expr, Expr?> fn)
    {
        List<Expr> kids = FChildrenExprs(e);
        for (int i = 0; i < kids.Count; i++)
        {
            Expr r = FWalkExpr(kids[i], fn);
            ReplaceChild(e, kids[i], r);
        }
        return fn(e) ?? e;
    }

    private static void ReplaceChild(Expr parent, Expr old, Expr replacement)
    {
        if (ReferenceEquals(old, replacement)) return;
        switch (parent)
        {
            case Index ix:
                if (ReferenceEquals(ix.Obj, old)) ix.Obj = replacement;
                if (ReferenceEquals(ix.Key, old)) ix.Key = replacement;
                break;
            case Call c:
                if (ReferenceEquals(c.Func, old)) c.Func = replacement;
                for (int i = 0; i < c.Args.Count; i++) if (ReferenceEquals(c.Args[i], old)) c.Args[i] = replacement;
                break;
            case Method m:
                if (ReferenceEquals(m.Obj, old)) m.Obj = replacement;
                for (int i = 0; i < m.Args.Count; i++) if (ReferenceEquals(m.Args[i], old)) m.Args[i] = replacement;
                break;
            case BinOp b:
                if (ReferenceEquals(b.Left, old)) b.Left = replacement;
                if (ReferenceEquals(b.Right, old)) b.Right = replacement;
                break;
            case UnOp u:
                if (ReferenceEquals(u.Operand, old)) u.Operand = replacement;
                break;
            case Paren p:
                if (ReferenceEquals(p.Expr, old)) p.Expr = replacement;
                break;
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) if (ReferenceEquals(ie.Conds[i], old)) ie.Conds[i] = replacement;
                for (int i = 0; i < ie.Values.Count; i++) if (ReferenceEquals(ie.Values[i], old)) ie.Values[i] = replacement;
                if (ReferenceEquals(ie.Orelse, old)) ie.Orelse = replacement;
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    TableField fld = t.Fields[i];
                    Node? key = ReferenceEquals(fld.Key, old) ? replacement : fld.Key;
                    Node val = ReferenceEquals(fld.Value, old) ? replacement : fld.Value;
                    t.Fields[i] = new TableField(fld.Kind, key, val);
                }
                break;
        }
    }

    private static void FMapExprs(List<Stat> stats, Func<Expr, Expr?> fn)
    {
        for (int i = 0; i < stats.Count; i++)
        {
            Stat st = stats[i];
            switch (st)
            {
                case Local l:
                    for (int j = 0; j < l.Exprs.Count; j++) l.Exprs[j] = fn(l.Exprs[j]) ?? l.Exprs[j];
                    break;
                case Assign a:
                    for (int j = 0; j < a.Targets.Count; j++) a.Targets[j] = fn(a.Targets[j]) ?? a.Targets[j];
                    for (int j = 0; j < a.Exprs.Count; j++) a.Exprs[j] = fn(a.Exprs[j]) ?? a.Exprs[j];
                    break;
                case CompoundAssign ca:
                    ca.Target = fn(ca.Target) ?? ca.Target;
                    ca.Expr = fn(ca.Expr) ?? ca.Expr;
                    break;
                case CallStat cs:
                    cs.Call = (Call)(fn(cs.Call) ?? cs.Call);
                    break;
                case Return ret:
                    for (int j = 0; j < ret.Exprs.Count; j++) ret.Exprs[j] = fn(ret.Exprs[j]) ?? ret.Exprs[j];
                    break;
                case While w:
                    w.Cond = fn(w.Cond) ?? w.Cond;
                    break;
                case Repeat r:
                    r.Cond = fn(r.Cond) ?? r.Cond;
                    break;
                case If nif:
                    for (int j = 0; j < nif.Tests.Count; j++) nif.Tests[j] = fn(nif.Tests[j]) ?? nif.Tests[j];
                    break;
                case NumFor nf:
                    nf.Start = fn(nf.Start) ?? nf.Start;
                    nf.Stop = fn(nf.Stop) ?? nf.Stop;
                    if (nf.Step is not null) nf.Step = fn(nf.Step) ?? nf.Step;
                    break;
                case GenFor gf:
                    for (int j = 0; j < gf.Exprs.Count; j++) gf.Exprs[j] = fn(gf.Exprs[j]) ?? gf.Exprs[j];
                    break;
                case LocalFunction lf:
                    FMapExprs(lf.Func.Body, fn);
                    break;
                case FunctionStat fs:
                    fs.Target = fn(fs.Target) ?? fs.Target;
                    FMapExprs(fs.Func.Body, fn);
                    break;
            }
            List<List<Stat>> blocks = FSubBlocks(st);
            for (int j = 0; j < blocks.Count; j++) FMapExprs(blocks[j], fn);
        }
    }

    private static Func<Expr, Expr?> FWithFunctions(Func<Expr, Expr?> fn)
    {
        Func<Expr, Expr?>? rec = null;
        rec = e => FWalkExpr(e, x =>
        {
            if (x is Function f) FMapExprs(f.Body, rec!);
            return fn(x);
        });
        return rec;
    }

    private static bool HasCall(Expr e)
    {
        foreach (Node node in AstOps.Walk(e))
            if (node is Call) return true;
        return false;
    }

    private static List<Expr> Collect(List<Stat> chunk, Helpers h)
    {
        var cands = new List<Expr>();
        void Walk(Expr e)
        {
            if (h.Evaluable(e) && HasCall(e))
            {
                cands.Add(e);
                return;
            }
            List<Expr> kids = FChildrenExprs(e);
            for (int i = 0; i < kids.Count; i++) Walk(kids[i]);
            if (e is Function f)
                foreach (Stat st in FIterStats(f.Body))
                {
                    List<Expr> exprs = FStatExprs(st);
                    for (int i = 0; i < exprs.Count; i++)
                        if (exprs[i] is not Function) Walk(exprs[i]);
                }
        }
        foreach (Stat st in FIterStats(chunk))
        {
            List<Expr> exprs = FStatExprs(st);
            for (int i = 0; i < exprs.Count; i++)
                if (exprs[i] is not Function) Walk(exprs[i]);
        }
        var seen = new HashSet<Expr>();
        var outp = new List<Expr>();
        for (int i = 0; i < cands.Count; i++) if (seen.Add(cands[i])) outp.Add(cands[i]);
        return outp;
    }

    private sealed class Helpers
    {
        public readonly Dictionary<Var, Stat> Alias = new();
        public readonly Dictionary<Var, Stat> Cache = new();
        public readonly Dictionary<Var, (Stat St, Function Func)> Funcs = new();
        public readonly HashSet<Var> Pure = new();

        public Helpers(IReadOnlyList<Stat> chunk)
        {
            for (int i = 0; i < chunk.Count; i++)
            {
                Stat st = chunk[i];
                if (st is Local l && l.Names.Count == l.Exprs.Count && (l.Attribs.Count == 0 || l.Attribs.All(a => a is null)))
                {
                    for (int j = 0; j < l.Names.Count; j++)
                    {
                        Expr u = FUnparen(l.Exprs[j]);
                        Var v = j < l.Vars.Count ? l.Vars[j] : null!;
                        if (v is null) continue;
                        string? p = BuiltinPath(u);
                        if (p is not null && SafePath(p)) Alias[v] = st;
                        else if (u is Table t && t.Fields.Count == 0) Cache[v] = st;
                        else if (u is Function f) Funcs[v] = (st, f);
                        else if (u is Call c && c.Args.Count == 0 && FUnparen(c.Func) is Function g)
                        {
                            if (g.Body.Count >= 2 && g.Body[^1] is Return) Funcs[v] = (st, g);
                        }
                    }
                }
                else if (st is LocalFunction lf)
                {
                    Var v = lf.Vars.Count > 0 ? lf.Vars[0] : null!;
                    if (v is not null) Funcs[v] = (st, lf.Func);
                }
            }
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (KeyValuePair<Var, (Stat St, Function Func)> kv in Funcs)
                    if (!Pure.Contains(kv.Key) && FuncPure(kv.Value.Func, kv.Key))
                    {
                        Pure.Add(kv.Key);
                        changed = true;
                    }
            }
        }

        private static bool SafePath(string p)
        {
            int dot = p.IndexOf('.');
            string root = dot < 0 ? p : p.Substring(0, dot);
            return SafeGlobals.Contains(root);
        }

        private static List<Name> FreeNames(Function f)
        {
            var inner = new HashSet<Var>();
            foreach (Stat st in FIterStats(f.Body))
            {
                if (st is Local l)
                    for (int i = 0; i < l.Vars.Count; i++) inner.Add(l.Vars[i]);
                else if (st is LocalFunction lf && lf.Vars.Count > 0) inner.Add(lf.Vars[0]);
                else if (st is NumFor nf && nf.Vars.Count > 0) inner.Add(nf.Vars[0]);
                else if (st is GenFor gf)
                    for (int i = 0; i < gf.Vars.Count; i++) inner.Add(gf.Vars[i]);
            }
            foreach (Node node in AstOps.WalkBlock(f.Body))
                if (node is Function g)
                    for (int i = 0; i < g.PVars.Count; i++) inner.Add(g.PVars[i]);
            for (int i = 0; i < f.PVars.Count; i++) inner.Add(f.PVars[i]);
            var free = new List<Name>();
            foreach (Node node in AstOps.WalkBlock(f.Body))
                if (node is Name nm && (nm.Var is null || !inner.Contains(nm.Var))) free.Add(nm);
            return free;
        }

        public bool FuncPure(Function f, Var? self = null)
        {
            List<Name> free = FreeNames(f);
            for (int i = 0; i < free.Count; i++)
            {
                Name n = free[i];
                if (n.Var is null)
                {
                    if (!SafeGlobals.Contains(n.Text)) return false;
                }
                else if (!(n.Var == self || Alias.ContainsKey(n.Var) || Pure.Contains(n.Var) || Cache.ContainsKey(n.Var))) return false;
            }
            foreach (Stat st in FIterStats(f.Body))
                if (st is Assign a)
                    for (int i = 0; i < a.Targets.Count; i++)
                        if (a.Targets[i] is Name nm && nm.Var is not null
                            && (Alias.ContainsKey(nm.Var) || Pure.Contains(nm.Var) || Cache.ContainsKey(nm.Var) || nm.Var == self))
                            return false;
            return true;
        }

        public bool Evaluable(Expr e0)
        {
            Expr e = FUnparen(e0);
            if (e is String or Number or TrueE or FalseE or Nil) return true;
            if (e is UnOp u && u.Op is "-" or "#" or "not") return Evaluable(u.Operand);
            if (e is BinOp b && b.Op is not ("and" or "or")) return Evaluable(b.Left) && Evaluable(b.Right);
            if (e is Call c)
            {
                Expr f = FUnparen(c.Func);
                if (f is Name fn && fn.Var is not null && Pure.Contains(fn.Var)) { }
                else if (f is Function ff && FuncPure(ff)) { }
                else
                {
                    string? p = BuiltinPath(f);
                    if (p is null || !AllowedCalls.Contains(p)) return false;
                }
                for (int i = 0; i < c.Args.Count; i++) if (!Evaluable(c.Args[i])) return false;
                return true;
            }
            return false;
        }
    }
}
