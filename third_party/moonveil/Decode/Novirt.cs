#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Flow;
using MoonVeil.Core.Passes;

namespace MoonVeil.Core.Decode;

public static class Novirt
{
    public static int Substitute(List<Stat> body, List<Stat> ast)
    {
        Dictionary<string, Function> builders = FindBuilders(ast);
        if (builders.Count == 0) return 0;
        Dictionary<Var, string> aliases = Cff.FindAliases(ast).Aliases;
        var usable = new Dictionary<string, Function>();
        foreach ((string name, Function f) in builders)
        {
            bool ok = true;
            foreach (Name n in FreeLocals(f))
                if (!aliases.ContainsKey(n.Var!)) { ok = false; break; }
            if (ok) usable[name] = f;
        }
        int count = 0;
        Function Materialise(Function f)
        {
            var g = (Function)AstOps.Clone(f);
            AstOps.MapExprs(g.Body, AstOps.WithFunctions(x =>
            {
                if (x is Name nm && nm.Var is not null && aliases.TryGetValue(nm.Var, out string? path))
                    return path.Contains('.') ? Path(path) : new Name(path, null);
                return null;
            }));
            return g;
        }
        AstOps.MapExprs(body, AstOps.WithFunctions(x =>
        {
            if (x is not Call c || c.Func is not Name fn || fn.Var is not null || c.Args.Count != 1 ||
                !usable.TryGetValue(fn.Text, out Function? b)) return null;
            Var l = b.PVars[0];
            var inner = (Function)AstOps.Unparen(((Return)b.Body[0]).Exprs[0]);
            bool usesL = false;
            foreach (Node n in AstOps.IterNodes(inner.Body))
                if (n is Name nm && ReferenceEquals(nm.Var, l)) { usesL = true; break; }
            count++;
            return !usesL && PureArg(c.Args[0])
                ? new Paren(AstOps.Unparen(((Return)Materialise(b).Body[0]).Exprs[0]))
                : new Call(new Paren(Materialise(b)), c.Args);
        }));
        AstOps.MapExprs(body, AstOps.WithFunctions(x =>
        {
            if (x is not Name nm || nm.Var is not null || !usable.TryGetValue(nm.Text, out Function? f)) return null;
            count++;
            return new Paren(Materialise(f));
        }));
        return count;
    }

    private static Dictionary<string, Function> FindBuilders(List<Stat> ast)
    {
        var outp = new Dictionary<string, Function>();
        foreach (Node node in AstOps.IterNodes(ast))
        {
            if (node is not Table t || t.Fields.Count == 0) continue;
            bool ok = true;
            var entries = new Dictionary<string, Function>();
            foreach (TableField fld in t.Fields)
            {
                string? key = null;
                if (fld.Kind is "name" or "named" or "expr" && fld.Key is Expr k && AstOps.Unparen(k) is Ast.String s)
                    key = s.Value;
                if (key is null || !BuilderShape(fld.Value)) { ok = false; break; }
                entries[key] = (Function)AstOps.Unparen((Expr)fld.Value);
            }
            if (!ok) continue;
            foreach ((string k, Function v) in entries) outp[k] = v;
        }
        return outp;
    }

    private static bool BuilderShape(Node v)
    {
        Expr f = AstOps.Unparen((Expr)v);
        return f is Function fn && fn.Params.Count == 1 && !fn.IsVararg && fn.Body.Count == 1
            && fn.Body[0] is Return r && r.Exprs.Count == 1
            && AstOps.Unparen(r.Exprs[0]) is Function;
    }

    private static List<Name> FreeLocals(Function f)
    {
        var inner = new HashSet<Var>(ReferenceEqualityComparer.Instance);
        foreach (Stat st in Fold.IterStats(f.Body))
        {
            switch (st)
            {
                case Local l:
                    foreach (Var v in l.Vars) inner.Add(v);
                    break;
                case LocalFunction lf:
                    foreach (Var v in lf.Vars) inner.Add(v);
                    break;
                case NumFor nf:
                    foreach (Var v in nf.Vars) inner.Add(v);
                    break;
                case GenFor gf:
                    foreach (Var v in gf.Vars) inner.Add(v);
                    break;
            }
        }
        foreach (Node node in AstOps.IterNodes(f.Body))
            if (node is Function g)
                foreach (Var v in g.PVars) inner.Add(v);
        foreach (Var v in f.PVars) inner.Add(v);
        var outp = new List<Name>();
        foreach (Node node in AstOps.IterNodes(f.Body))
            if (node is Name nm && nm.Var is not null && !inner.Contains(nm.Var)) outp.Add(nm);
        return outp;
    }

    private static bool PureArg(Expr e0)
    {
        Expr e = AstOps.Unparen(e0);
        if (e is Name or Number or Ast.String or Nil or TrueE or FalseE) return true;
        if (e is not Table t) return false;
        foreach (TableField fld in t.Fields)
        {
            if (fld.Kind == "expr" && (fld.Key is not Expr k || !PureArg(k))) return false;
            if (!PureArg((Expr)fld.Value)) return false;
        }
        return true;
    }

    private static Expr Path(string p)
    {
        string[] parts = p.Split('.');
        Expr e = new Name(parts[0], null);
        for (int i = 1; i < parts.Length; i++) e = new Ast.Index(e, new Ast.String(parts[i]));
        return e;
    }
}
