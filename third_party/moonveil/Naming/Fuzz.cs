using MoonVeil.Core.Ast;
using LStr = MoonVeil.Core.Ast.String;

namespace MoonVeil.Core.Naming;

public static class Fuzz
{
    private static int ProtoOf(Function f)
    {
        if (f.Body.Count == 0 || f.Body[0] is not Comment c) return -1;
        string s = c.Text;
        const string p = "@proto ";
        if (!s.StartsWith(p, StringComparison.Ordinal)) return -1;
        string digits = s[p.Length..];
        if (digits.Length == 0) return -1;
        foreach (char ch in digits) if (!Nm.IsDi(ch)) return -1;
        return int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool IsMark(Stat s) => s is Comment c && ProtoMark(c.Text);

    private static bool ProtoMark(string s)
    {
        const string p = "@proto ";
        if (!s.StartsWith(p, StringComparison.Ordinal)) return false;
        string digits = s[p.Length..];
        if (digits.Length == 0) return false;
        foreach (char ch in digits) if (!Nm.IsDi(ch)) return false;
        return true;
    }

    private static List<Function> FuncsIn(Expr e)
    {
        var outp = new List<Function>();
        var stack = new Stack<Expr>();
        stack.Push(e);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is Function f) { outp.Add(f); continue; }
            if (x is Name or Number or LStr or Nil or TrueE or FalseE or Vararg) continue;
            foreach (var k in Nm.ChildrenExpr(x)) stack.Push(k);
        }
        return outp;
    }

    public static void Strip(List<Stat> stats)
    {
        var outp = new List<Stat>();
        foreach (var st in stats)
        {
            if (IsMark(st)) continue;
            foreach (var b in Nm.SubBlocks(st)) Strip(b);
            foreach (var e in Nm.StatExprs(st))
                foreach (var f in FuncsIn(e)) Strip(f.Body);
            if (st is LocalFunction lf) Strip(lf.Func.Body);
            if (st is FunctionStat fs) Strip(fs.Func.Body);
            outp.Add(st);
        }
        stats.Clear();
        stats.AddRange(outp);
    }

    public static List<int> Instrument(List<Stat> stats)
    {
        var ids = new HashSet<int>();

        Expr Wrap(Expr e)
        {
            return Nm.WalkExprPost(e, x =>
            {
                if (x is not Function f) return null;
                int pid = ProtoOf(f);
                Block(f.Body);
                if (pid < 0) return null;
                ids.Add(pid);
                return new Call(new Name("__MVREGF", null), new List<Expr> { new Number(pid), f });
            });
        }

        void Block(List<Stat> lst)
        {
            var outp = new List<Stat>();
            foreach (var st in lst)
            {
                switch (st)
                {
                    case Comment:
                        if (IsMark(st)) continue;
                        break;
                    case LocalFunction lf:
                    {
                        int pid = ProtoOf(lf.Func);
                        Block(lf.Func.Body);
                        if (pid < 0) { outp.Add(st); continue; }
                        ids.Add(pid);
                        outp.Add(st);
                        Var? v = lf.Vars.Count > 0 ? lf.Vars[0] : null;
                        outp.Add(new CallStat(new Call(new Name("__MVREGF", null),
                            new List<Expr> { new Number(pid), new Name(lf.Name, v) })));
                        continue;
                    }
                    case FunctionStat fst:
                    {
                        int pid = ProtoOf(fst.Func);
                        Block(fst.Func.Body);
                        if (pid < 0) { outp.Add(st); continue; }
                        ids.Add(pid);
                        outp.Add(new Assign(new List<Expr> { fst.Target },
                            new List<Expr> { new Call(new Name("__MVREGF", null),
                                new List<Expr> { new Number(pid), fst.Func }) }));
                        continue;
                    }
                }
                foreach (var b in Nm.SubBlocks(st)) Block(b);
                switch (st)
                {
                    case Local l:
                        for (int i = 0; i < l.Exprs.Count; i++) l.Exprs[i] = Wrap(l.Exprs[i]);
                        break;
                    case Assign a:
                        for (int i = 0; i < a.Targets.Count; i++)
                            if (a.Targets[i] is not Name) a.Targets[i] = Wrap(a.Targets[i]);
                        for (int i = 0; i < a.Exprs.Count; i++) a.Exprs[i] = Wrap(a.Exprs[i]);
                        break;
                    case CallStat cs:
                        cs.Call = (Call)Wrap(cs.Call);
                        break;
                    case Return ret:
                        for (int i = 0; i < ret.Exprs.Count; i++) ret.Exprs[i] = Wrap(ret.Exprs[i]);
                        break;
                    case GenFor gf:
                        for (int i = 0; i < gf.Exprs.Count; i++) gf.Exprs[i] = Wrap(gf.Exprs[i]);
                        break;
                    case If nif:
                        for (int i = 0; i < nif.Tests.Count; i++) nif.Tests[i] = Wrap(nif.Tests[i]);
                        break;
                    case While w:
                        w.Cond = Wrap(w.Cond);
                        break;
                    case Repeat rp:
                        rp.Cond = Wrap(rp.Cond);
                        break;
                    case NumFor nf:
                        nf.Start = Wrap(nf.Start);
                        nf.Stop = Wrap(nf.Stop);
                        if (nf.Step is not null) nf.Step = Wrap(nf.Step);
                        break;
                    case CompoundAssign ca:
                        ca.Expr = Wrap(ca.Expr);
                        break;
                }
                outp.Add(st);
            }
            lst.Clear();
            lst.AddRange(outp);
        }

        Block(stats);
        var r = new List<int>(ids);
        r.Sort();
        return r;
    }
}
