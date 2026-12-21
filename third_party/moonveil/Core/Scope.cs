using MoonVeil.Core.Ast;

namespace MoonVeil.Core.Ast;

public sealed class Resolver
{
    public static int NextId;

    private readonly List<Dictionary<string, Var>> _scopes = new() { new() };
    private readonly List<Function?> _funcs = new() { null };
    public List<Var> Vars { get; } = new();

    public Var Declare(string name, string kind = "local")
    {
        var v = new Var(name, kind, _funcs[^1]);
        _scopes[^1][name] = v;
        Vars.Add(v);
        return v;
    }

    public Var? Lookup(string name)
    {
        for (int i = _scopes.Count - 1; i >= 0; i--)
            if (_scopes[i].TryGetValue(name, out var v)) return v;
        return null;
    }

    public void Expr(Expr? e)
    {
        if (e is null) return;
        switch (e)
        {
            case Name n:
                n.Var = Lookup(n.Text);
                return;
            case Function f:
                Function(f);
                return;
            case Paren p:
                Expr(p.Expr);
                return;
            case Index ix:
                Expr(ix.Obj);
                Expr(ix.Key);
                return;
            case Call c:
                Expr(c.Func);
                foreach (var a in c.Args) Expr(a);
                return;
            case Method m:
                Expr(m.Obj);
                foreach (var a in m.Args) Expr(a);
                return;
            case Table t:
                foreach (var f in t.Fields)
                {
                    if (f.Key is Expr k) Expr(k);
                    if (f.Value is Expr v) Expr(v);
                }
                return;
            case BinOp b:
                Expr(b.Left);
                Expr(b.Right);
                return;
            case UnOp u:
                Expr(u.Operand);
                return;
            case IfExpr ie:
                foreach (var c in ie.Conds) Expr(c);
                foreach (var v in ie.Values) Expr(v);
                Expr(ie.Orelse);
                return;
        }
    }

    public void Function(Function f)
    {
        _scopes.Add(new Dictionary<string, Var>());
        _funcs.Add(f);
        foreach (var p in f.Params) f.PVars.Add(Declare(p, "param"));
        Block(f.Body, false);
        _funcs.RemoveAt(_funcs.Count - 1);
        _scopes.RemoveAt(_scopes.Count - 1);
    }

    public void Block(List<Stat> stats, bool newScope = true)
    {
        if (newScope) _scopes.Add(new Dictionary<string, Var>());
        foreach (var s in stats) Stat(s);
        if (newScope) _scopes.RemoveAt(_scopes.Count - 1);
    }

    public void Stat(Stat st)
    {
        switch (st)
        {
            case Local l:
                foreach (var e in l.Exprs) Expr(e);
                for (int i = 0; i < l.Names.Count; i++)
                {
                    var v = Declare(l.Names[i]);
                    l.Vars.Add(v);
                    if (l.Attribs is not null && i < l.Attribs.Count) v.Attrib = l.Attribs[i];
                }
                return;
            case LocalFunction lf:
                lf.Vars.Add(Declare(lf.Name, "func"));
                Function(lf.Func);
                return;
            case FunctionStat fs:
                Expr(fs.Target);
                Function(fs.Func);
                return;
            case Assign a:
                foreach (var e in a.Exprs) Expr(e);
                foreach (var t in a.Targets) Expr(t);
                return;
            case CompoundAssign ca:
                Expr(ca.Target);
                Expr(ca.Expr);
                return;
            case CallStat cs:
                Expr(cs.Call);
                return;
            case Return r:
                foreach (var e in r.Exprs) Expr(e);
                return;
            case Do d:
                Block(d.Body);
                return;
            case While w:
                Expr(w.Cond);
                Block(w.Body);
                return;
            case Repeat rp:
                _scopes.Add(new Dictionary<string, Var>());
                foreach (var s in rp.Body) Stat(s);
                Expr(rp.Cond);
                _scopes.RemoveAt(_scopes.Count - 1);
                return;
            case If iff:
                for (int i = 0; i < iff.Tests.Count; i++)
                {
                    Expr(iff.Tests[i]);
                    Block(iff.Blocks[i]);
                }
                if (iff.Orelse is not null) Block(iff.Orelse);
                return;
            case NumFor nf:
                Expr(nf.Start);
                Expr(nf.Stop);
                if (nf.Step is not null) Expr(nf.Step);
                _scopes.Add(new Dictionary<string, Var>());
                nf.Vars.Add(Declare(nf.VarName, "for"));
                Block(nf.Body, false);
                _scopes.RemoveAt(_scopes.Count - 1);
                return;
            case GenFor gf:
                foreach (var e in gf.Exprs) Expr(e);
                _scopes.Add(new Dictionary<string, Var>());
                foreach (var n in gf.Names) gf.Vars.Add(Declare(n, "for"));
                Block(gf.Body, false);
                _scopes.RemoveAt(_scopes.Count - 1);
                return;
        }
    }
}

public static class Scope
{
    public static List<Var> Resolve(List<Stat> stats)
    {
        var r = new Resolver();
        r.Block(stats, false);
        return r.Vars;
    }
}
