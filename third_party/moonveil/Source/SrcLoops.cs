#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Flow;
using MoonVeil.Core.Passes;

namespace MoonVeil.Core.Source;

internal static class Su
{
    public static Expr Un(Expr e) => AstOps.Unparen(e);
    public static Var? V(Expr? e) => e is null ? null : Un(e) is Name n ? n.Var : null;
    public static bool Nm(Expr e, Var? v) => Un(e) is Name n && ReferenceEquals(n.Var, v);
    public static bool Eq(Var? a, Var? b) => ReferenceEquals(a, b);
    public static bool Ref(object? a, object? b) => ReferenceEquals(a, b);
    public static List<Expr> Tex(Stat s) => AstOps.StatExprs(s).Where(x => x is not null).ToList();
    public static List<List<Stat>> Blo(Stat s) => AstOps.SubBlocks(s).ToList();
    public static IEnumerable<Node> Nod(IEnumerable<Stat> ss) => AstOps.IterNodes(ss);
    public static IEnumerable<Stat> Its(List<Stat> ss) => Fold.IterStats(ss);
    public static List<Function> Fns(Expr e) => Fold.FuncsIn(e);
    public static bool HasAtt(Local l) => l.Attribs.Count > 0;
    public static Var? LV(Local l, int i) => i >= 0 && i < l.Vars.Count ? l.Vars[i] : null;
    public static Var? GV(GenFor g, int i) => i >= 0 && i < g.Vars.Count ? g.Vars[i] : null;
    public static Var? NFV(NumFor n) => n.Vars.Count > 0 ? n.Vars[0] : null;
    public static Var? LFV(LocalFunction f) => f.Vars.Count > 0 ? f.Vars[0] : null;
    public static bool IsLoop(Stat s) => s is While or Repeat or NumFor or GenFor;

    public static Local MkLocal(IReadOnlyList<Var> vs, List<Expr>? exprs = null)
    {
        var names = new List<string>();
        var vars = new List<Var>();
        foreach (var v in vs)
        {
            names.Add(v.Name);
            vars.Add(v);
        }
        return new Local(names, exprs ?? new List<Expr>(), new List<string?>(), vars);
    }

    public static Local MkLocal(Var v, List<Expr>? exprs = null) =>
        MkLocal(new List<Var> { v }, exprs);

    public static void DropNames(Local l, HashSet<Var> drop)
    {
        var names = new List<string>();
        var vars = new List<Var>();
        for (int i = 0; i < l.Names.Count; i++)
        {
            var v = LV(l, i);
            if (v is not null && drop.Contains(v)) continue;
            names.Add(l.Names[i]);
            if (v is not null) vars.Add(v);
        }
        l.Names = names;
        l.Vars = vars;
    }

    public static void DropNames(GenFor g, HashSet<Var> drop)
    {
        var names = new List<string>();
        var vars = new List<Var>();
        for (int i = 0; i < g.Names.Count; i++)
        {
            var v = GV(g, i);
            if (v is not null && drop.Contains(v)) continue;
            names.Add(g.Names[i]);
            if (v is not null) vars.Add(v);
        }
        g.Names = names;
        g.Vars = vars;
    }

    public static Expr Rw(Expr e, Func<Expr, Expr?> fn)
    {
        switch (e)
        {
            case BinOp b:
                b.Left = Rw(b.Left, fn);
                b.Right = Rw(b.Right, fn);
                break;
            case UnOp u:
                u.Operand = Rw(u.Operand, fn);
                break;
            case Index ix:
                ix.Obj = Rw(ix.Obj, fn);
                ix.Key = Rw(ix.Key, fn);
                break;
            case Call c:
                c.Func = Rw(c.Func, fn);
                for (int i = 0; i < c.Args.Count; i++) c.Args[i] = Rw(c.Args[i], fn);
                break;
            case Method m:
                m.Obj = Rw(m.Obj, fn);
                for (int i = 0; i < m.Args.Count; i++) m.Args[i] = Rw(m.Args[i], fn);
                break;
            case Paren p:
                p.Expr = Rw(p.Expr, fn);
                break;
            case Table t:
                for (int i = 0; i < t.Fields.Count; i++)
                {
                    var f = t.Fields[i];
                    t.Fields[i] = new TableField(f.Kind,
                        f.Kind == "expr" && f.Key is Expr k ? Rw(k, fn) : f.Key, Rw((Expr)f.Value, fn));
                }
                break;
            case IfExpr ie:
                for (int i = 0; i < ie.Conds.Count; i++) ie.Conds[i] = Rw(ie.Conds[i], fn);
                for (int i = 0; i < ie.Values.Count; i++) ie.Values[i] = Rw(ie.Values[i], fn);
                if (ie.Orelse is not null) ie.Orelse = Rw(ie.Orelse, fn);
                break;
        }
        return fn(e) ?? e;
    }

    public static void RwTop(Stat st, Func<Expr, Expr?> fn)
    {
        switch (st)
        {
            case Assign a:
                for (int i = 0; i < a.Targets.Count; i++)
                    if (a.Targets[i] is not Name) a.Targets[i] = Rw(a.Targets[i], fn);
                for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = Rw(a.Exprs[i], fn);
                break;
            case Local l:
                for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = Rw(l.Exprs[i], fn);
                break;
            case Return r:
                for (int i = 0; i < r.Exprs.Count; i++) r.Exprs[i] = Rw(r.Exprs[i], fn);
                break;
            case GenFor g:
                for (int i = 0; i < g.Exprs.Count; i++) g.Exprs[i] = Rw(g.Exprs[i], fn);
                break;
            case CallStat cs:
                cs.Call = (Call)Rw(cs.Call, fn);
                break;
            case If nif:
                if (nif.Tests.Count > 0) nif.Tests[0] = Rw(nif.Tests[0], fn);
                break;
            case While w:
                w.Cond = Rw(w.Cond, fn);
                break;
            case Repeat rp:
                rp.Cond = Rw(rp.Cond, fn);
                break;
            case NumFor nf:
                nf.Start = Rw(nf.Start, fn);
                nf.Stop = Rw(nf.Stop, fn);
                if (nf.Step is not null) nf.Step = Rw(nf.Step, fn);
                break;
            case CompoundAssign ca:
                ca.Expr = Rw(ca.Expr, fn);
                if (ca.Target is Index) ca.Target = Rw(ca.Target, fn);
                break;
        }
    }

    public static void Rebind(List<Stat> stats, Dictionary<Var, Var> map)
    {
        foreach (var n in Nod(stats))
            if (n is Name nm && nm.Var is not null && map.TryGetValue(nm.Var, out var nv)) nm.Var = nv;
        foreach (var st in Its(stats))
        {
            switch (st)
            {
                case Local l:
                    for (int i = 0; i < l.Vars.Count; i++)
                        if (map.TryGetValue(l.Vars[i], out var a)) l.Vars[i] = a;
                    break;
                case GenFor g:
                    for (int i = 0; i < g.Vars.Count; i++)
                        if (map.TryGetValue(g.Vars[i], out var b)) g.Vars[i] = b;
                    break;
                case NumFor nf:
                    for (int i = 0; i < nf.Vars.Count; i++)
                        if (map.TryGetValue(nf.Vars[i], out var c)) nf.Vars[i] = c;
                    break;
                case LocalFunction lf:
                    for (int i = 0; i < lf.Vars.Count; i++)
                        if (map.TryGetValue(lf.Vars[i], out var d)) lf.Vars[i] = d;
                    break;
            }
        }
    }

    public static HashSet<Var> MentionedSet(Stat st, bool localFunctions = false)
    {
        var outSet = new HashSet<Var>();
        foreach (var n in Nod(new List<Stat> { st }))
            if (n is Name nm && nm.Var is not null) outSet.Add(nm.Var);
        foreach (var x in Its(new List<Stat> { st }))
        {
            switch (x)
            {
                case Local l:
                    foreach (var v in l.Vars) if (v is not null) outSet.Add(v);
                    break;
                case NumFor nf:
                    if (NFV(nf) is Var a) outSet.Add(a);
                    break;
                case GenFor g:
                    foreach (var v in g.Vars) if (v is not null) outSet.Add(v);
                    break;
                case LocalFunction lf when localFunctions:
                    if (LFV(lf) is Var b) outSet.Add(b);
                    break;
            }
        }
        return outSet;
    }

    public static bool Ment(IEnumerable<Stat> stats, HashSet<Var> vs, bool localFunctions = false)
    {
        foreach (var n in Nod(stats))
            if (n is Name nm && nm.Var is not null && vs.Contains(nm.Var)) return true;
        foreach (var st in Its(stats.ToList()))
        {
            switch (st)
            {
                case Local l:
                    if (l.Vars.Any(v => v is not null && vs.Contains(v))) return true;
                    break;
                case NumFor nf:
                    if (NFV(nf) is Var a && vs.Contains(a)) return true;
                    break;
                case GenFor g:
                    if (g.Vars.Any(v => v is not null && vs.Contains(v))) return true;
                    break;
                case LocalFunction lf when localFunctions:
                    if (LFV(lf) is Var b && vs.Contains(b)) return true;
                    break;
            }
        }
        return false;
    }

    public static bool Ment(IEnumerable<Stat> stats, Var v, bool localFunctions = false) =>
        Ment(stats, new HashSet<Var> { v }, localFunctions);

    public static HashSet<Var> Assigned(List<Stat> stats, bool full = false)
    {
        var outSet = new HashSet<Var>();
        foreach (var st in Its(stats))
        {
            switch (st)
            {
                case Assign a:
                    foreach (var t in a.Targets)
                        if (V(t) is Var v) outSet.Add(v);
                    break;
                case Local l:
                    foreach (var v in l.Vars) if (v is not null) outSet.Add(v);
                    break;
                case CompoundAssign ca when full:
                    if (V(ca.Target) is Var w) outSet.Add(w);
                    break;
                case LocalFunction lf when full:
                    if (LFV(lf) is Var z) outSet.Add(z);
                    break;
                case NumFor nf when full:
                    if (NFV(nf) is Var x) outSet.Add(x);
                    break;
                case GenFor g when full:
                    foreach (var v in g.Vars) if (v is not null) outSet.Add(v);
                    break;
            }
        }
        return outSet;
    }

    public static bool IsPlainDecl(Stat st) => st is Local l && l.Exprs.Count == 0 && !HasAtt(l);

    public static List<Stat> Rest(List<Stat> lst, int from)
    {
        var outList = new List<Stat>();
        for (int i = from; i < lst.Count; i++) outList.Add(lst[i]);
        return outList;
    }
}

public static class SrcLoops
{
    private static (List<Var>? Vars, List<Expr>? Exprs) NamesOf(Stat st)
    {
        if (st is Assign a && a.Targets.All(t => t is Name nm && nm.Var is not null))
            return (a.Targets.OfType<Name>().Select(t => t.Var!).ToList(), a.Exprs);
        if (st is Local l && !Su.HasAtt(l)) return (l.Vars, l.Exprs);
        return (null, null);
    }

    private static bool IsTypeCheck(Expr c, Var f)
    {
        c = Su.Un(c);
        if (c is not BinOp b || b.Op is not ("~=" or "==")) return false;
        var a = Su.Un(b.Left);
        var z = Su.Un(b.Right);
        if (z is Call) (a, z) = (z, a);
        return a is Call ca && ca.Args.Count == 1 && Su.Nm(ca.Args[0], f)
            && z is String s && s.Value == "function";
    }

    private static bool IsNilBreak(Stat st, HashSet<Var> vs)
    {
        if (st is not If nif || nif.Tests.Count != 1 || nif.Orelse is not null) return false;
        var cond = Su.Un(nif.Tests[0]);
        var body = nif.Blocks[0];
        if (body.Count != 1 || body[0] is not Break || cond is not BinOp b || b.Op != "==") return false;
        var a = Su.Un(b.Left);
        var n = Su.Un(b.Right);
        if (a is Nil) (a, n) = (n, a);
        return n is Nil && a is Name nm && nm.Var is not null && vs.Contains(nm.Var);
    }

    private static bool IsCopy(Stat st, Var c, Var k)
    {
        return st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1
            && a.Targets[0] is Name nm && Su.Eq(nm.Var, c) && Su.Nm(a.Exprs[0], k);
    }

    private static (int, GenFor)? MatchGenFor(List<Stat> lst, int i, Occ occ, Liveness live)
    {
        var (tv, exprs) = NamesOf(lst[i]);
        if (tv is null || tv.Count != 3 || exprs is null || exprs.Count == 0) return null;
        var f = tv[0];
        var s = tv[1];
        var c = tv[2];
        if (new HashSet<Var> { f, s, c }.Count != 3) return null;
        int j = i + 1;
        var temps = new HashSet<Var>();
        if (j < lst.Count && lst[j] is If iff && iff.Tests.Count > 0 && IsTypeCheck(iff.Tests[0], f))
        {
            temps = Su.Assigned(new List<Stat> { lst[j] });
            temps.Remove(f);
            temps.Remove(s);
            temps.Remove(c);
            j++;
        }
        if (j >= lst.Count) return null;
        if (lst[j] is not While w || Su.Un(w.Cond) is not TrueE || w.Body.Count < 3) return null;
        var body = w.Body;
        var (kv, ex) = NamesOf(body[0]);
        if (kv is null || ex is null || ex.Count != 1) return null;
        var call = Su.Un(ex[0]);
        if (call is not Call ca || !Su.Nm(ca.Func, f) || ca.Args.Count != 2
            || !Su.Nm(ca.Args[0], s) || !Su.Nm(ca.Args[1], c)) return null;
        var k = kv[0];
        if (Su.Eq(k, f) || Su.Eq(k, s) || Su.Eq(k, c) || kv.Any(x => Su.Eq(x, f) || Su.Eq(x, s) || Su.Eq(x, c)))
            return null;
        var st1 = body[1];
        var st2 = body[2];
        if (!((IsCopy(st1, c, k) && IsNilBreak(st2, new HashSet<Var> { c, k }))
              || (IsNilBreak(st1, new HashSet<Var> { k }) && IsCopy(st2, c, k)))) return null;
        var rest = body.Skip(3).ToList();
        var internalSet = new HashSet<Var> { f, s, c };
        internalSet.UnionWith(temps);
        if (Su.Ment(rest, internalSet)) return null;
        foreach (var x in internalSet.Concat(kv))
        {
            if (occ.Captured.Contains(x))
            {
                if (Su.Ment(Su.Rest(lst, j + 1), x)) return null;
                for (int h = 0; h < i; h++)
                    if (Su.Ment(new List<Stat> { lst[h] }, x) && !Su.IsPlainDecl(lst[h])) return null;
            }
            else if (live.After(w).Contains(x)) return null;
        }
        var map = new Dictionary<Var, Var>();
        var names = new List<string>();
        var vars = new List<Var>();
        foreach (var v in kv)
        {
            var nv = new Var(v.Name, "for", v.Func);
            map[v] = nv;
            names.Add(nv.Name);
            vars.Add(nv);
        }
        Su.Rebind(rest, map);
        return (j + 1, new GenFor(names, new List<Expr>(exprs), rest, vars));
    }

    internal static int ResugarGenFor(List<Stat> stats, Occ occ, Liveness live)
    {
        int n = 0;
        foreach (var st in stats.ToList())
        {
            foreach (var b in Su.Blo(st)) n += ResugarGenFor(b, occ, live);
            foreach (var e in Su.Tex(st))
                foreach (var f in Su.Fns(e)) n += ResugarGenFor(f.Body, occ, live);
        }
        int i = 0;
        while (i < stats.Count)
        {
            var r = MatchGenFor(stats, i, occ, live);
            if (r is not null)
            {
                var (end, gf) = r.Value;
                stats.RemoveRange(i, end - i);
                stats.Insert(i, gf);
                n++;
            }
            i++;
        }
        return n;
    }

    private static bool TopMentions(Stat st, Var v)
    {
        List<Expr> ex;
        switch (st)
        {
            case If nif:
                ex = nif.Tests.ToList();
                break;
            case While w:
                ex = new List<Expr> { w.Cond };
                break;
            case Repeat rp:
                ex = new List<Expr> { rp.Cond };
                break;
            case NumFor nf:
                if (Su.Eq(Su.NFV(nf), v)) return true;
                ex = new List<Expr> { nf.Start, nf.Stop };
                if (nf.Step is not null) ex.Add(nf.Step);
                break;
            case GenFor g:
                if (g.Vars.Any(x => Su.Eq(x, v))) return true;
                ex = g.Exprs.ToList();
                break;
            case Do:
                ex = new List<Expr>();
                break;
            default:
                return true;
        }
        return ex.Count > 0 && Su.Ment(new List<Stat> { new Return(ex) }, v);
    }

    internal static int PushDown(List<Stat> chunk, Occ occ, Liveness live)
    {
        int changed = 0;
        foreach (var st in chunk.ToList())
        {
            foreach (var b in Su.Blo(st)) changed += PushDown(b, occ, live);
            foreach (var e in Su.Tex(st))
                foreach (var f in Su.Fns(e)) changed += PushDown(f.Body, occ, live);
        }
        List<HashSet<Var>>? ment = null;
        for (int i = 0; i < chunk.Count; i++)
        {
            var st = chunk[i];
            if (st is not Local l || l.Exprs.Count > 0 || Su.HasAtt(l)) continue;
            ment ??= chunk.Select(x => Su.MentionedSet(x)).ToList();
            var keep = new List<Var>();
            var keepText = new List<string>();
            for (int k = 0; k < l.Vars.Count; k++)
            {
                var v = l.Vars[k];
                var users = new List<int>();
                for (int j = i + 1; j < chunk.Count; j++)
                    if (ment[j].Contains(v)) users.Add(j);
                if (users.Count != 1 || TopMentions(chunk[users[0]], v))
                {
                    keep.Add(v);
                    keepText.Add(k < l.Names.Count ? l.Names[k] : v.Name);
                    continue;
                }
                var sUser = chunk[users[0]];
                var blocks = Su.Blo(sUser).Where(b => Su.Ment(b, v)).ToList();
                if (Su.IsLoop(sUser))
                {
                    if (occ.Captured.Contains(v) || (blocks.Count > 0 && live.BlockIn(blocks[0]).Contains(v)))
                    {
                        keep.Add(v);
                        keepText.Add(k < l.Names.Count ? l.Names[k] : v.Name);
                        continue;
                    }
                }
                else if (sUser is not If && sUser is not Do)
                {
                    keep.Add(v);
                    keepText.Add(k < l.Names.Count ? l.Names[k] : v.Name);
                    continue;
                }
                foreach (var b in blocks)
                {
                    if (b.Count > 0 && b[0] is Local first && first.Exprs.Count == 0 && !Su.HasAtt(first))
                    {
                        first.Names.Add(v.Name);
                        first.Vars.Add(v);
                    }
                    else b.Insert(0, Su.MkLocal(v));
                }
                changed++;
            }
            l.Names = keepText;
            l.Vars = keep;
        }
        for (int i = chunk.Count - 1; i >= 0; i--)
            if (chunk[i] is Local lx && lx.Vars.Count == 0) chunk.RemoveAt(i);
        return changed;
    }

    private static GenFor? MatchNextLoop(List<Stat> lst, int i)
    {
        if (lst[i] is not While w || Su.Un(w.Cond) is not TrueE || w.Body.Count < 3) return null;
        var body = w.Body;
        var (kv, ex) = NamesOf(body[0]);
        if (kv is null || ex is null || ex.Count != 1 || kv.Count < 1) return null;
        var call = Su.Un(ex[0]);
        if (call is not Call ca || ca.Func is not Name fn || fn.Var is not null || fn.Text != "next"
            || ca.Args.Count != 2 || Su.Un(ca.Args[1]) is not Name cn || cn.Var is null) return null;
        var c = cn.Var;
        var t = Su.Un(ca.Args[0]);
        var k = kv[0];
        if (kv.Any(x => Su.Eq(x, c))) return null;
        var st1 = body[1];
        var st2 = body[2];
        if (!((IsCopy(st1, c, k) && IsNilBreak(st2, new HashSet<Var> { c, k }))
              || (IsNilBreak(st1, new HashSet<Var> { k }) && IsCopy(st2, c, k)))) return null;
        var rest = body.Skip(3).ToList();
        var written = Su.Assigned(rest, true);
        if (written.Contains(c)) return null;
        var tnames = new HashSet<Var>();
        foreach (var n in Su.Nod(new List<Stat> { new Return(new List<Expr> { t }) }))
            if (n is Name nm && nm.Var is not null) tnames.Add(nm.Var);
        if (t is not Name || tnames.Any(written.Contains)) return null;
        int j = i - 1;
        while (j >= 0 && !Su.Ment(new List<Stat> { lst[j] }, c)) j--;
        if (j < 0) return null;
        if (lst[j] is not Local d || !d.Vars.Contains(c) || (d.Exprs.Count > 0 && !d.Exprs.All(x => x is Nil)))
            return null;
        var map = new Dictionary<Var, Var>();
        var names = new List<string>();
        var vars = new List<Var>();
        foreach (var v in kv)
        {
            var nv = new Var(v.Name, "for", v.Func);
            map[v] = nv;
            names.Add(nv.Name);
            vars.Add(nv);
        }
        map[c] = map[k];
        Su.Rebind(rest, map);
        return new GenFor(names, new List<Expr> { new Name("next", null), t }, rest, vars);
    }

    internal static int ResugarNext(List<Stat> stats)
    {
        int n = 0;
        foreach (var st in stats.ToList())
        {
            foreach (var b in Su.Blo(st)) n += ResugarNext(b);
            foreach (var e in Su.Tex(st))
                foreach (var f in Su.Fns(e)) n += ResugarNext(f.Body);
        }
        for (int i = 0; i < stats.Count; i++)
        {
            var r = MatchNextLoop(stats, i);
            if (r is not null)
            {
                stats[i] = r;
                n++;
            }
        }
        return n;
    }

    public static void Run(List<Stat> ast)
    {
        var occ = new Occ(ast);
        var live = new Liveness(ast, occ);
        ResugarGenFor(ast, occ, live);
        occ = new Occ(ast);
        live = new Liveness(ast, occ);
        PushDown(ast, occ, live);
        ResugarNext(ast);
    }
}
