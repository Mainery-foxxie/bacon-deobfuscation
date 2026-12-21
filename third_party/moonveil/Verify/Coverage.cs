using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;

namespace MoonVeil.Core.Verify;

internal static class Coverage
{
    private static readonly Regex CovRegRe = new(@"@@COV ([0-9,]*)");
    private static readonly Regex CovHitRe = new(@"@@C (\d+)");

    public static (string Source, int Total) Instrument(byte[] codeBytes)
    {
        List<Stat> stats = LuaParser.Parse(Encoding.Latin1.GetString(codeBytes));
        int[] counter = { 0 };
        Block(stats, counter);
        return (Printer.ToSource(stats), counter[0]);
    }

    public static HashSet<int> RunCov(byte[] code, IReadOnlyList<string> invalid, Scenario scenario,
        FuzzData? fuzz, string workdir)
    {
        byte[] src = Trace.BuildRunner(code, invalid, 0, scenario.Place, scenario, fuzz);
        ProcResult r = Proc.Run(src, workdir, 120000);
        string outText = r.OutText;
        var hit = new HashSet<int>();
        foreach (Match m in CovHitRe.Matches(outText))
            if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)) hit.Add(n);
        Match reg = CovRegRe.Match(outText);
        if (reg.Success && reg.Groups[1].Value.Length != 0) hit.UnionWith(Trace.Ids(reg.Groups[1].Value));
        return hit;
    }

    public static (int? Executed, int? Total) Measure(byte[] code, IReadOnlyList<string> invalid,
        IReadOnlyList<Scenario> scenarios, FuzzData? fuzz, string workdir)
    {
        string instrumented;
        int total;
        try
        {
            (instrumented, total) = Instrument(fuzz != null ? fuzz.Code : code);
        }
        catch (Exception)
        {
            return (null, null);
        }
        byte[] bytes = Encoding.UTF8.GetBytes(instrumented);
        var hit = new HashSet<int>();
        foreach (Scenario s in scenarios) hit.UnionWith(RunCov(bytes, invalid, s, null, workdir));
        if (fuzz != null && fuzz.Ids.Length != 0)
            hit.UnionWith(RunCov(bytes, invalid, new Scenario(null, RemoteKind.None), fuzz, workdir));
        return (hit.Count, total);
    }

    private static void Block(List<Stat> lst, int[] counter)
    {
        var outp = new List<Stat>();
        foreach (Stat st in lst)
        {
            if (!(st is CallStat cs && cs.Call is Call c && c.Func is Name nf && nf.Text == "__MVREGF"))
            {
                counter[0]++;
                outp.Add(new CallStat(new Call(new Name("__COV", null), new List<Expr> { new Number(counter[0]) })));
            }
            foreach (List<Stat> b in SubBlocks(st)) Block(b, counter);
            foreach (Expr e in StatExprs(st))
                foreach (Function f in ExprFunctions(e)) Block(f.Body, counter);
            outp.Add(st);
        }
        lst.Clear();
        lst.AddRange(outp);
    }

    private static IEnumerable<Function> ExprFunctions(Expr e)
    {
        var stack = new Stack<Node>();
        stack.Push(e);
        while (stack.Count != 0)
        {
            Node x = stack.Pop();
            if (x is Function f)
            {
                yield return f;
                continue;
            }
            foreach (Node k in ExprChildren(x)) stack.Push(k);
        }
    }

    private static IEnumerable<Expr> StatExprs(Stat st)
    {
        switch (st)
        {
            case Local l: return l.Exprs;
            case Assign a: return a.Targets.Concat(a.Exprs);
            case CallStat c: return new[] { c.Call };
            case If nif: return nif.Tests;
            case Return r: return r.Exprs;
            case CompoundAssign ca: return new[] { ca.Target, ca.Expr };
            case While w: return new[] { w.Cond };
            case Repeat rp: return new[] { rp.Cond };
            case NumFor nf: return nf.Step == null ? new[] { nf.Start, nf.Stop } : new[] { nf.Start, nf.Stop, nf.Step };
            case GenFor gf: return gf.Exprs;
            case LocalFunction lf: return new[] { lf.Func };
            case FunctionStat fs: return new[] { fs.Target, fs.Func };
            default: return Array.Empty<Expr>();
        }
    }

    private static IEnumerable<List<Stat>> SubBlocks(Stat st)
    {
        switch (st)
        {
            case Do d: return new[] { d.Body };
            case While w: return new[] { w.Body };
            case Repeat r: return new[] { r.Body };
            case NumFor nf: return new[] { nf.Body };
            case GenFor gf: return new[] { gf.Body };
            case If nif:
                var blocks = new List<List<Stat>>(nif.Blocks);
                if (nif.Orelse != null) blocks.Add(nif.Orelse);
                return blocks;
            default: return Array.Empty<List<Stat>>();
        }
    }

    private static IEnumerable<Node> ExprChildren(Node x)
    {
        switch (x)
        {
            case MoonVeil.Core.Ast.Index ix: return new Node[] { ix.Obj, ix.Key };
            case Call c: return new Node[] { c.Func }.Concat(c.Args);
            case Method m: return new Node[] { m.Obj }.Concat(m.Args);
            case BinOp b: return new Node[] { b.Left, b.Right };
            case UnOp u: return new Node[] { u.Operand };
            case Paren p: return new Node[] { p.Expr };
            case Table t:
                var items = new List<Node>();
                foreach (TableField f in t.Fields)
                {
                    if (f.Kind == "expr" && f.Key != null) items.Add(f.Key);
                    if (f.Value != null) items.Add(f.Value);
                }
                return items;
            case IfExpr ie: return ie.Conds.Cast<Node>().Concat(ie.Values).Concat(ie.Orelse is null ? Array.Empty<Node>() : new[] { ie.Orelse });
            default: return Array.Empty<Node>();
        }
    }
}
