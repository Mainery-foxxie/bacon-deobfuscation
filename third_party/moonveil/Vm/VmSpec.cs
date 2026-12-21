#nullable enable
using System.Text.RegularExpressions;
using MoonVeil.Core.Ast;
using static MoonVeil.Core.Ast.AstOps;

namespace MoonVeil.Core.Vm;

public sealed class VMSpecError : Exception
{
    public VMSpecError(string message) : base(message) { }
}

public sealed class OpSpec
{
    public string Name;
    public Dictionary<string, object?> Fields;
    public Dictionary<string, object?> Xors;
    public Dictionary<string, object?> Extra;
    public List<object> Rules;

    public OpSpec(string name, Dictionary<string, object?> fields, Dictionary<string, object?> xors,
        Dictionary<string, object?> extra, List<object> rules)
    {
        Name = name;
        Fields = fields;
        Xors = xors;
        Extra = extra;
        Rules = rules;
    }
}

public sealed class VMSpec
{
    public Dictionary<long, OpSpec> Ops = new();
    public object? Opkey;
    public Dictionary<string, object?> Proto = new();
    public Dictionary<string, object?> Capture = new();
    public Dictionary<string, object?> Ret = new();
    public List<(long, string)> Unknown = new();
}

public static class VmSpecBuilder
{
    private static readonly Regex EpilogueHead1 = new(@"^T\d+ = I\.F1 \| T\d+ = I\.F2 \| ");
    private static readonly Regex EpilogueHead2 = new(@"^T\d+, T\d+ = I\.F1, I\.F2");
    private static readonly Regex EpilogueReturn = new(@"return [A-Z]\w*\(R, T\d+, T\d+ \+ T\d+ - 1\)");

    public static VMSpec Build(List<Stat> ast)
    {
        var its = VmInterp.FindInterpreters(ast);
        if (its.Count == 0) throw new VMSpecError("VM interpreter not found");
        var (f, info) = its[0];
        var aliases = VmOps.FindAliases(ast);
        var roles = VmOps.ClassifyFree(info, ast, aliases);
        var spec = new VMSpec { Opkey = info.Opkey };
        var (_, res) = VmInterp.ResidualHandlers(info);
        for (int v = 0; v < 256; v++)
        {
            var (real, rules) = VmOps.StripDisguises(res[v], info, aliases);
            var c = new VmOps.Canon(info, aliases, roles);
            string text = c.Rewrite(real);
            var (name, rl) = OpClass.Classify(text);
            if (name is null)
            {
                spec.Unknown.Add((v, text));
                continue;
            }
            var fields = new Dictionary<string, object?>();
            var xors = new Dictionary<string, object?>();
            var xk = new Dictionary<int, object?>();
            foreach (var (nm, key) in c.Xorkeys)
            {
                if (int.TryParse(nm.Substring(3), out int fi)) xk[fi] = key;
            }
            foreach (var (role, idx) in rl!)
            {
                if (idx - 1 < c.Fields.Count)
                {
                    fields[role] = c.Fields[idx - 1];
                    if (xk.TryGetValue(idx, out var key)) xors[role] = key;
                }
            }
            var extra = new Dictionary<string, object?>
            {
                ["numkeys"] = c.Numkeys,
                ["strings"] = c.Strings,
                ["newop"] = c.Newop,
                ["allfields"] = c.Fields,
            };
            if (name == "RETURN")
            {
                spec.Ret["A"] = fields["A"];
                spec.Ret["B"] = fields["B"];
                name = "RETURN_BRK";
            }
            spec.Ops[v] = new OpSpec(name, fields, xors, extra, rules.Cast<object>().ToList());
            if (name == "NEWCLOSURE" && spec.Capture.Count == 0 && extra["numkeys"] is List<object> nk && nk.Count >= 3)
            {
                spec.Proto["nups"] = nk[0];
                spec.Capture["type"] = nk[1];
                spec.Capture["index"] = nk[2];
            }
        }
        if (spec.Ret.Count > 0)
        {
            foreach (var (k, val) in ProtoKeys(ast, info)) spec.Proto[k] = val;
            return spec;
        }
        int loopIndex = f.Body.IndexOf(info.Loop);
        var post = f.Body.GetRange(loopIndex + 1, f.Body.Count - loopIndex - 1);
        var ep = new VmOps.Canon(info, aliases, roles);
        string txt = OpClass.OneLine(ep.Rewrite(post));
        if ((!EpilogueHead1.IsMatch(txt) && !EpilogueHead2.IsMatch(txt)) || !EpilogueReturn.IsMatch(txt))
            throw new VMSpecError("unrecognised RETURN epilogue: " + txt.Substring(0, Math.Min(200, txt.Length)));
        spec.Ret["A"] = ep.Fields[0];
        spec.Ret["B"] = ep.Fields[1];
        foreach (var (k, val) in ProtoKeys(ast, info)) spec.Proto[k] = val;
        return spec;
    }

    private static Dictionary<string, object?> ProtoKeys(List<Stat> ast, InterpInfo info)
    {
        var chain = VmOps.EnclosingChain(ast, info.Func);
        if (chain.Count == 0) throw new VMSpecError("closure factory not found");
        var factory = chain[^1];
        var pvar = factory.PVars[0];
        var keys = new Dictionary<string, object?>();
        Function? wrapper = null;
        foreach (var st in factory.Body)
            if (st is Return ret && ret.Exprs.Count > 0 && Unparen(ret.Exprs[0]) is Function fn)
                wrapper = fn;
        if (wrapper is null)
        {
            foreach (var e in IterNodes(factory.Body))
            {
                if (e is Function fn && !ReferenceEquals(fn, info.Func) && fn.IsVararg && fn.Params.Count == 0)
                {
                    wrapper = fn;
                    break;
                }
            }
        }
        if (wrapper is null) throw new VMSpecError("wrapper not found");
        foreach (var e in IterNodes(factory.Body))
        {
            if (e is not Call call) continue;
            var args = call.Args;
            if (args.Count == 5 && Unparen(args[0]) is Name n && n.Var is not null &&
                PIdx(args[2], pvar) is not null && PIdx(args[3], pvar) is not null)
            {
                keys["protos"] = PIdx(args[2], pvar);
                keys["code"] = PIdx(args[3], pvar);
            }
            if (args.Count == 1 && PIdx(args[0], pvar) is object ms && !keys.ContainsKey("maxstack"))
                keys["maxstack"] = ms;
            if (args.Count == 5 && NumVal(args[1]) == 1 && PIdx(args[2], pvar) is object np && NumVal(args[3]) == 0)
                keys["numparams"] = np;
        }
        foreach (var k in new[] { "protos", "code", "maxstack", "numparams" })
            if (!keys.ContainsKey(k)) throw new VMSpecError("proto key " + k + " not found");
        return keys;
    }

    private static object? PIdx(Expr e, Var pvar)
    {
        e = Unparen(e);
        if (e is Index ix && Unparen(ix.Obj) is Name n && n.Var == pvar) return VmOps.NumKey(ix.Key);
        return null;
    }
}
