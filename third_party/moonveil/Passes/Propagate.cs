#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Eval;
using MoonVeil.Core.Flow;
using MoonVeil.Core.Rendering;

namespace MoonVeil.Core.Passes;

public static class Propagate
{
    private readonly record struct Key(char Kind, object Value);

    private sealed class Occ
    {
        public readonly Dictionary<Var, List<(string Kind, object Node)>> Map = new(ReferenceEqualityComparer.Instance);

        public void Note(Var v, string kind, object node = null!)
        {
            if (!Map.TryGetValue(v, out var lst)) Map[v] = lst = new List<(string, object)>();
            lst.Add((kind, node));
        }

        public void Expr(Expr e)
        {
            switch (e)
            {
                case Name nm:
                    if (nm.Var is not null) Note(nm.Var, "other");
                    return;
                case Index ix when AstOps.Unparen(ix.Obj) is Name on && on.Var is not null && ConstKey(ix.Key) is not null:
                    Note(on.Var, "idx");
                    Expr(ix.Key);
                    return;
                case Function f:
                    foreach (var p in f.PVars) if (p is not null) Note(p, "other");
                    Stats(f.Body);
                    return;
                default:
                    foreach (var c in AstOps.ChildrenExprs(e)) Expr(c);
                    return;
            }
        }

        public void Stats(List<Stat> stats)
        {
            foreach (var st in stats)
            {
                switch (st)
                {
                    case Local l:
                    {
                        foreach (var e in l.Exprs) Expr(e);
                        int ne = l.Exprs.Count;
                        bool multi = ne > 0 && AstOps.Unparen(l.Exprs[^1]) is Call or Method or Vararg;
                        for (int i = 0; i < l.Vars.Count; i++)
                        {
                            var v = l.Vars[i];
                            if (v is null) continue;
                            if (ne == l.Vars.Count && AstOps.Unparen(l.Exprs[i]) is Table) Note(v, "init", (st, i));
                            else if (ne == 0) Note(v, "decl", (st, i));
                            else if (i >= ne && !multi) Note(v, "decl", (st, i));
                            else Note(v, "other");
                        }
                        break;
                    }
                    case Assign a:
                    {
                        foreach (var e in a.Exprs) Expr(e);
                        int ne = a.Exprs.Count;
                        for (int i = 0; i < a.Targets.Count; i++)
                        {
                            if (a.Targets[i] is Name nm && nm.Var is not null)
                            {
                                if (ne == a.Targets.Count && AstOps.Unparen(a.Exprs[i]) is Table) Note(nm.Var, "init", (st, i));
                                else Note(nm.Var, "other");
                            }
                            else Expr(a.Targets[i]);
                        }
                        break;
                    }
                    case LocalFunction lf:
                        foreach (var v in lf.Vars) Note(v, "other");
                        foreach (var p in lf.Func.PVars) if (p is not null) Note(p, "other");
                        Stats(lf.Func.Body);
                        break;
                    default:
                        foreach (var e in AstOps.StatExprs(st)) Expr(e);
                        if (st is CompoundAssign ca && ca.Target is Name cn && cn.Var is not null) Note(cn.Var, "other");
                        if (st is NumFor nf) foreach (var v in nf.Vars) Note(v, "other");
                        if (st is GenFor gf) foreach (var v in gf.Vars) Note(v, "other");
                        foreach (var b in AstOps.SubBlocks(st)) Stats(b);
                        break;
                }
            }
        }
    }

    private sealed class Cand
    {
        public Stat InitStat = null!;
        public int InitIdx;
        public readonly List<(Stat Stat, int Idx)> Decls = new();
        public readonly Dictionary<Key, Var> Slots = new();
    }

    private static Key? ConstKey(Expr e)
    {
        e = AstOps.Unparen(e);
        if (e is Number n) return new Key('n', Fold.KeyVal(n.Value));
        if (e is Ast.String s) return new Key('s', s.Value);
        if (e is UnOp u && u.Op == "-" && u.Operand is Number nn) return new Key('n', Fold.KeyVal(LuaValues.Num(-LuaValues.D(nn.Value))));
        return null;
    }

    public static int PromoteTableRegisters(List<Stat> chunk)
    {
        var oc = new Occ();
        oc.Stats(chunk);
        var cand = new Dictionary<Var, Cand>(ReferenceEqualityComparer.Instance);
        foreach (var (v, lst) in oc.Map)
        {
            bool other = false, idx = false;
            int initCount = 0, declCount = 0;
            (Stat, int) init = default!;
            foreach (var (kind, node) in lst)
            {
                if (kind == "other") other = true;
                else if (kind == "idx") idx = true;
                else if (kind == "init") { initCount++; init = ((Stat, int))node; }
                else if (kind == "decl") declCount++;
            }
            if (other || initCount != 1 || !idx || declCount > 1 || init.Item1 is null) continue;
            var initExpr = init.Item1 switch
            {
                Local il => il.Exprs[init.Item2],
                Assign ia => ia.Exprs[init.Item2],
                _ => null
            };
            if (initExpr is null) continue;
            var tb = AstOps.Unparen(initExpr) as Table;
            if (tb is null) continue;
            if (tb.Fields.Any(f => f.Kind == "pos")) continue;
            if (tb.Fields.Any(f => f.Kind == "expr" && ConstKey((Expr)f.Key!) is null)) continue;
            var c = new Cand { InitStat = init.Item1, InitIdx = init.Item2 };
            foreach (var (kind, node) in lst) if (kind == "decl") c.Decls.Add(((Stat, int))node);
            cand[v] = c;
        }
        if (cand.Count == 0) return 0;

        Var Slot(Var v, Key key)
        {
            var c = cand[v];
            if (!c.Slots.TryGetValue(key, out var sv))
            {
                string nm;
                if (key.Kind == 'n') nm = v.Name + "_" + Fold.PyNum(key.Value).Replace("-", "m").Replace(".", "_");
                else
                {
                    string s = (string)key.Value;
                    nm = LuaText.IsIdent(s) ? v.Name + "_" + s : v.Name + "_s" + c.Slots.Count;
                }
                sv = new Var(nm, "local", v.Func);
                c.Slots[key] = sv;
            }
            return sv;
        }

        AstOps.MapExprs(chunk, AstOps.WithFunctions(x =>
        {
            if (x is Index ix && AstOps.Unparen(ix.Obj) is Name nm && nm.Var is not null && cand.TryGetValue(nm.Var, out var c))
            {
                var key = ConstKey(ix.Key);
                if (key is not null) return new Name(Slot(nm.Var, key.Value).Name, Slot(nm.Var, key.Value));
            }
            return null;
        }));
        foreach (var (v, c) in cand)
        {
            var source = c.InitStat switch
            {
                Local il => il.Exprs[c.InitIdx],
                Assign ia => ia.Exprs[c.InitIdx],
                _ => throw new InvalidOperationException()
            };
            var tb = (Table)AstOps.Unparen(source);
            foreach (var f in tb.Fields)
            {
                var key = f.Kind == "named" ? new Key('s', ((Ast.String)f.Key!).Value) : ConstKey((Expr)f.Key!);
                if (key is not null) Slot(v, key.Value);
            }
        }

        void Fix(List<Stat> lst)
        {
            var outp = new List<Stat>();
            foreach (var st in lst)
            {
                foreach (var b in AstOps.SubBlocks(st)) Fix(b);
                foreach (var e in AstOps.StatExprs(st))
                    foreach (var f in Fold.FuncsIn(e)) Fix(f.Body);
                var tgs = st switch
                {
                    Local lx => lx.Vars.Select(v => (Expr)new Name(v.Name, v)).ToList(),
                    Assign ax => ax.Targets,
                    _ => null
                };
                if (tgs is not null)
                {
                    var exprs = st is Local ly ? ly.Exprs : ((Assign)st).Exprs;
                    var hit = new List<int>();
                    for (int i = 0; i < tgs.Count; i++)
                        if (tgs[i] is Name nm && nm.Var is not null && cand.ContainsKey(nm.Var)) hit.Add(i);
                    if (hit.Count > 0)
                    {
                        var pre = new List<Stat>();
                        var post = new List<Stat>();
                        foreach (int i in hit)
                        {
                            var v = ((Name)tgs[i]).Var!;
                            var c = cand[v];
                            var slots = c.Slots.Values.ToList();
                            if (st is Local)
                                pre.Add(new Local(slots.Select(s => s.Name).ToList(), new List<Expr>(), new List<string?>(), slots));
                            if (ReferenceEquals(c.InitStat, st))
                            {
                                var tb = (Table)AstOps.Unparen(exprs[i]);
                                var tg2 = new List<Expr>();
                                var ex2 = new List<Expr>();
                                foreach (var f in tb.Fields)
                                {
                                    var key = f.Kind == "named" ? new Key('s', ((Ast.String)f.Key!).Value) : ConstKey((Expr)f.Key!)!.Value;
                                    var sv = c.Slots[key];
                                    tg2.Add(new Name(sv.Name, sv));
                                    ex2.Add((Expr)f.Value);
                                }
                                if (tg2.Count > 0) post.Add(new Assign(tg2, ex2));
                            }
                        }
                        var keep = Enumerable.Range(0, tgs.Count).Where(i => !hit.Contains(i)).ToList();
                        var newT = keep.Select(i => tgs[i]).ToList();
                        List<Expr> newE;
                        if (st is Local && exprs.Count < tgs.Count)
                            newE = keep.Where(i => i < exprs.Count).Select(i => exprs[i]).ToList();
                        else
                            newE = keep.Select(i => exprs[i]).ToList();
                        outp.AddRange(pre);
                        if (newT.Count > 0)
                        {
                            if (st is Local l2)
                            {
                                l2.Names = newT.Select(e => ((Name)e).Text).ToList();
                                l2.Vars = newT.Select(e => ((Name)e).Var!).ToList();
                                l2.Exprs = newE;
                            }
                            else
                            {
                                ((Assign)st).Targets = newT;
                                ((Assign)st).Exprs = newE;
                            }
                            outp.Add(st);
                        }
                        outp.AddRange(post);
                        continue;
                    }
                }
                outp.Add(st);
            }
            lst.Clear();
            lst.AddRange(outp);
        }
        Fix(chunk);
        return cand.Count;
    }

    public static int ConstPropagate(List<Stat> chunk)
    {
        var cp = new ConstProp(chunk);
        cp.Run();
        return cp.Count;
    }

    private static bool IsConstLiteral(Expr e)
    {
        e = AstOps.Unparen(e);
        if (e is Number or Ast.String or TrueE or FalseE or Nil) return true;
        return e is UnOp u && u.Op == "-" && u.Operand is Number;
    }

    private static HashSet<Var> AssignedVars(List<Stat> stats, HashSet<Var>? outp = null)
    {
        outp ??= new HashSet<Var>(ReferenceEqualityComparer.Instance);
        foreach (var st in stats)
        {
            switch (st)
            {
                case Local l: foreach (var v in l.Vars) outp.Add(v); break;
                case Assign a:
                    foreach (var tg in a.Targets) if (tg is Name nm && nm.Var is not null) outp.Add(nm.Var);
                    break;
                case CompoundAssign ca:
                    if (ca.Target is Name cn && cn.Var is not null) outp.Add(cn.Var);
                    break;
                case LocalFunction lf: foreach (var v in lf.Vars) outp.Add(v); break;
                case NumFor nf: foreach (var v in nf.Vars) outp.Add(v); break;
                case GenFor gf: foreach (var v in gf.Vars) outp.Add(v); break;
            }
            foreach (var b in AstOps.SubBlocks(st)) AssignedVars(b, outp);
        }
        return outp;
    }

    private static HashSet<Var> ClosureWrittenVars(List<Stat> chunk)
    {
        var res = new HashSet<Var>(ReferenceEqualityComparer.Instance);
        void Walk(List<Stat> stats, Function? fn)
        {
            foreach (var st in IterStatsShallow(stats))
            {
                var tgs = new List<Name>();
                if (st is Assign a) foreach (var tg in a.Targets) if (tg is Name nm) tgs.Add(nm);
                else if (st is CompoundAssign ca && ca.Target is Name cn) tgs.Add(cn);
                foreach (var x in tgs)
                    if (x.Var is not null && !ReferenceEquals(x.Var.Func, fn)) res.Add(x.Var);
                foreach (var e in AstOps.StatExprs(st))
                    foreach (var f in Fold.FuncsIn(e)) Walk(f.Body, f);
            }
        }
        Walk(chunk, null);
        return res;
    }

    private static IEnumerable<Stat> IterStatsShallow(List<Stat> stats)
    {
        var stack = new Stack<List<Stat>>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            foreach (var st in x)
            {
                yield return st;
                foreach (var b in AstOps.SubBlocks(st)) stack.Push(b);
            }
        }
    }

    private sealed class ConstProp
    {
        private readonly List<Stat> _chunk;
        private readonly HashSet<Var> _unsafe;
        public int Count { get; private set; }

        public ConstProp(List<Stat> chunk)
        {
            _chunk = chunk;
            _unsafe = ClosureWrittenVars(chunk);
        }

        private bool ValueOk(Expr e)
        {
            if (IsConstLiteral(e)) return true;
            if (Cff.BuiltinPath(e) is not null) return true;
            var e0 = AstOps.Unparen(e);
            return e0 is Name nm && nm.Var is not null && Cff.EnvVars.Contains(nm.Var);
        }

        private Expr Subst(Expr e, Dictionary<Var, Expr> env)
        {
            if (env.Count == 0) return e;
            var skip = new HashSet<Name>(ReferenceEqualityComparer.Instance);
            if (env.Values.Any(v => v is Nil))
            {
                void Scan(Expr x)
                {
                    if (x is Function) return;
                    if (x is Index ix && ix.Obj is Name io) skip.Add(io);
                    if (x is Method m && m.Obj is Name mo) skip.Add(mo);
                    if (x is Call c && c.Func is Name cf) skip.Add(cf);
                    foreach (var ch in AstOps.ChildrenExprs(x)) Scan(ch);
                }
                Scan(e);
            }
            return AstOps.WalkExpr(e, x =>
            {
                if (x is Name nm && nm.Var is not null && env.TryGetValue(nm.Var, out var val))
                {
                    if (skip.Contains(x) && val is Nil) return null;
                    Count++;
                    return (Expr)AstOps.Clone(val);
                }
                return null;
            });
        }

        public void Run()
        {
            Block(_chunk, new Dictionary<Var, Expr>(ReferenceEqualityComparer.Instance));
            foreach (var f in AllFunctions(_chunk))
                Block(f.Body, new Dictionary<Var, Expr>(ReferenceEqualityComparer.Instance));
        }

        private static List<Function> AllFunctions(List<Stat> stats)
        {
            var outp = new List<Function>();
            foreach (var st in Fold.IterStats(stats))
                foreach (var e in AstOps.StatExprs(st))
                    outp.AddRange(Fold.FuncsIn(e));
            return outp;
        }

        private void Set(Dictionary<Var, Expr> env, Var? v, Expr? val)
        {
            if (v is null) return;
            if (val is not null && !_unsafe.Contains(v) && ValueOk(val)) env[v] = val;
            else env.Remove(v);
        }

        private void TargetReads(Expr tg, Dictionary<Var, Expr> env)
        {
            if (tg is Index ix)
            {
                ix.Obj = Subst(ix.Obj, env);
                ix.Key = Subst(ix.Key, env);
            }
        }

        private Dictionary<Var, Expr>? Block(List<Stat> stats, Dictionary<Var, Expr> env)
        {
            foreach (var st in stats)
            {
                switch (st)
                {
                    case Local l:
                    {
                        for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = Subst(l.Exprs[i], env);
                        int ne = l.Exprs.Count;
                        for (int i = 0; i < l.Vars.Count; i++)
                        {
                            var v = l.Vars[i];
                            if (v is null) continue;
                            if (ne == 0) Set(env, v, new Nil());
                            else if (i < ne - 1 || (i == ne - 1 && ne == l.Vars.Count)) Set(env, v, l.Exprs[i]);
                            else if (i >= ne && l.Exprs[^1] is not Call and not Method and not Vararg) Set(env, v, new Nil());
                            else env.Remove(v);
                        }
                        break;
                    }
                    case Assign a:
                    {
                        for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = Subst(a.Exprs[i], env);
                        foreach (var tg in a.Targets) TargetReads(tg, env);
                        int ne = a.Exprs.Count;
                        for (int i = 0; i < a.Targets.Count; i++)
                        {
                            if (a.Targets[i] is not Name nm || nm.Var is null) continue;
                            if (i < ne - 1 || (i == ne - 1 && ne == a.Targets.Count)) Set(env, nm.Var, a.Exprs[i]);
                            else if (i >= ne && a.Exprs[^1] is not Call and not Method and not Vararg) Set(env, nm.Var, new Nil());
                            else env.Remove(nm.Var);
                        }
                        if (a.Exprs.Any(e => e is Call or Method)) KillUnsafe(env);
                        break;
                    }
                    case CompoundAssign ca:
                        ca.Expr = Subst(ca.Expr, env);
                        TargetReads(ca.Target, env);
                        if (ca.Target is Name cn && cn.Var is not null) env.Remove(cn.Var);
                        break;
                    case CallStat cs:
                        cs.Call = (Call)Subst(cs.Call, env);
                        break;
                    case Return r:
                        for (int i = 0; i < r.Exprs.Count; i++) r.Exprs[i] = Subst(r.Exprs[i], env);
                        return null;
                    case Break:
                    case Continue:
                        return null;
                    case LocalFunction lf:
                        foreach (var v in lf.Vars) env.Remove(v);
                        break;
                    case FunctionStat fs:
                        if (fs.Target is Index) fs.Target = Subst(fs.Target, env);
                        break;
                    case If nif:
                    {
                        var ends = new List<Dictionary<Var, Expr>>();
                        for (int i = 0; i < nif.Tests.Count; i++)
                        {
                            nif.Tests[i] = Subst(nif.Tests[i], env);
                            var e2 = Block(nif.Blocks[i], Copy(env));
                            if (e2 is not null) ends.Add(e2);
                        }
                        if (nif.Orelse is not null)
                        {
                            var e2 = Block(nif.Orelse, Copy(env));
                            if (e2 is not null) ends.Add(e2);
                        }
                        else ends.Add(Copy(env));
                        if (ends.Count == 0) return null;
                        env.Clear();
                        foreach (var (v, e) in Intersect(ends)) env[v] = e;
                        break;
                    }
                    case While w:
                    case Repeat rp:
                    {
                        var body = st is While x ? x.Body : ((Repeat)st).Body;
                        foreach (var v in AssignedVars(body)) env.Remove(v);
                        if (st is While wh)
                        {
                            wh.Cond = Subst(wh.Cond, env);
                            Block(wh.Body, Copy(env));
                        }
                        else
                        {
                            var e2 = Copy(env);
                            var r = Block(((Repeat)st).Body, e2);
                            ((Repeat)st).Cond = Subst(((Repeat)st).Cond, r is not null ? e2 : new Dictionary<Var, Expr>(ReferenceEqualityComparer.Instance));
                        }
                        break;
                    }
                    case NumFor nf:
                        nf.Start = Subst(nf.Start, env);
                        nf.Stop = Subst(nf.Stop, env);
                        if (nf.Step is not null) nf.Step = Subst(nf.Step, env);
                        foreach (var v in AssignedVars(nf.Body)) env.Remove(v);
                        foreach (var v in nf.Vars) env.Remove(v);
                        Block(nf.Body, Copy(env));
                        break;
                    case GenFor gf:
                        for (int i = 0; i < gf.Exprs.Count; i++) gf.Exprs[i] = Subst(gf.Exprs[i], env);
                        foreach (var v in AssignedVars(gf.Body)) env.Remove(v);
                        foreach (var v in gf.Vars) env.Remove(v);
                        Block(gf.Body, Copy(env));
                        break;
                    case Do d:
                        if (Block(d.Body, env) is null) return null;
                        break;
                }
            }
            return env;
        }

        private static Dictionary<Var, Expr> Copy(Dictionary<Var, Expr> env) => new(env, ReferenceEqualityComparer.Instance);

        private static Dictionary<Var, Expr> Intersect(List<Dictionary<Var, Expr>> envs)
        {
            var outp = new Dictionary<Var, Expr>(ReferenceEqualityComparer.Instance);
            foreach (var (v, e) in envs[0])
            {
                string? s = null;
                bool ok = true;
                for (int i = 1; i < envs.Count; i++)
                {
                    if (!envs[i].TryGetValue(v, out var other)) { ok = false; break; }
                    s ??= Printer.ExprToSource(e);
                    if (Printer.ExprToSource(other) != s) { ok = false; break; }
                }
                if (ok) outp[v] = e;
            }
            return outp;
        }

        private void KillUnsafe(Dictionary<Var, Expr> env)
        {
            foreach (var v in env.Keys.ToList()) if (_unsafe.Contains(v)) env.Remove(v);
        }
    }

    private static Dictionary<Var, int> ReadCounts(List<Stat> chunk)
    {
        var cnt = new Dictionary<Var, int>(ReferenceEqualityComparer.Instance);
        foreach (var e in AstOps.IterNodes(chunk))
            if (e is Name nm && nm.Var is not null)
                cnt[nm.Var] = cnt.TryGetValue(nm.Var, out int n) ? n + 1 : 1;
        foreach (var st in Fold.IterStats(chunk))
            if (st is Assign a)
                foreach (var tg in a.Targets)
                    if (tg is Name nm && nm.Var is not null)
                        cnt[nm.Var] = cnt.TryGetValue(nm.Var, out int n) ? n - 1 : -1;
        return cnt;
    }

    private static bool IsPureExpr(Expr e)
    {
        e = AstOps.Unparen(e);
        if (IsConstLiteral(e) || e is Name or Function) return true;
        if (e is Paren p) return IsPureExpr(p.Expr);
        if (e is Table t)
            return t.Fields.All(f => (f.Key is null || f.Kind != "expr" || IsPureExpr((Expr)f.Key)) && IsPureExpr((Expr)f.Value));
        if (Cff.BuiltinPath(e) is not null) return true;
        return e is Index ix && AstOps.Unparen(ix.Obj) is Name nm && nm.Var is not null && Cff.EnvVars.Contains(nm.Var);
    }

    public static int RemoveDeadStores(List<Stat> chunk, HashSet<Var>? keep = null)
    {
        int removed = 0;
        for (int round = 0; round < 10; round++)
        {
            var cnt = ReadCounts(chunk);
            int changed = 0;
            bool Dead(Var? v) => v is not null && (!cnt.TryGetValue(v, out int n) || n <= 0) && (keep is null || !keep.Contains(v));

            void Fix(List<Stat> lst)
            {
                var outp = new List<Stat>();
                foreach (var st in lst)
                {
                    switch (st)
                    {
                        case Assign a when a.Targets.Count == a.Exprs.Count:
                        {
                            var keepI = Enumerable.Range(0, a.Targets.Count)
                                .Where(i => !(a.Targets[i] is Name nm && Dead(nm.Var) && IsPureExpr(a.Exprs[i]))).ToList();
                            if (keepI.Count != a.Targets.Count)
                            {
                                changed++;
                                if (keepI.Count == 0) continue;
                                a.Targets = keepI.Select(i => a.Targets[i]).ToList();
                                a.Exprs = keepI.Select(i => a.Exprs[i]).ToList();
                            }
                            break;
                        }
                        case Local l:
                        {
                            if (l.Exprs.Count == 0)
                            {
                                var names = Enumerable.Range(0, l.Vars.Count).Where(i => !Dead(l.Vars[i])).ToList();
                                if (names.Count != l.Vars.Count)
                                {
                                    changed++;
                                    if (names.Count == 0) continue;
                                    l.Names = names.Select(i => l.Names[i]).ToList();
                                    l.Vars = names.Select(i => l.Vars[i]).ToList();
                                    if (l.Attribs is not null) l.Attribs = names.Where(i => i < l.Attribs.Count).Select(i => l.Attribs![i]).ToList();
                                }
                            }
                            else if (l.Exprs.Count == l.Vars.Count)
                            {
                                var keepI = Enumerable.Range(0, l.Vars.Count)
                                    .Where(i => !(Dead(l.Vars[i]) && IsPureExpr(l.Exprs[i]))).ToList();
                                if (keepI.Count != l.Vars.Count)
                                {
                                    changed++;
                                    if (keepI.Count == 0) continue;
                                    l.Names = keepI.Select(i => l.Names[i]).ToList();
                                    l.Vars = keepI.Select(i => l.Vars[i]).ToList();
                                    l.Exprs = keepI.Select(i => l.Exprs[i]).ToList();
                                    if (l.Attribs is not null) l.Attribs = keepI.Where(i => i < l.Attribs.Count).Select(i => l.Attribs![i]).ToList();
                                }
                            }
                            break;
                        }
                        case LocalFunction lf when lf.Vars.Count > 0 && Dead(lf.Vars[0]):
                            changed++;
                            continue;
                    }
                    foreach (var b in AstOps.SubBlocks(st)) Fix(b);
                    foreach (var e in AstOps.StatExprs(st))
                        foreach (var f in Fold.FuncsIn(e)) Fix(f.Body);
                    outp.Add(st);
                }
                lst.Clear();
                lst.AddRange(outp);
            }
            Fix(chunk);
            removed += changed;
            if (changed == 0) break;
        }
        return removed;
    }
}
