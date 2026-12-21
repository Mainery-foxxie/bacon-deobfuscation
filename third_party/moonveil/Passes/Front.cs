#nullable enable
using MoonVeil.Core.Ast;
using MoonVeil.Core.Flow;

namespace MoonVeil.Core.Passes;

public sealed class FrontResult
{
    public List<Stat> Ast = new();
    public CffResult Cff = new();

    public void Deconstruct(out List<Stat> ast, out object cff)
    {
        ast = Ast;
        cff = Cff;
    }
}

public static class Front
{
    public static FrontResult Run(string src)
    {
        var ast = LuaParser.Parse(src);
        Scope.Resolve(ast);
        Fold.Round(ast, false);
        Propagate.PromoteTableRegisters(ast);
        var p = Cff.UnflattenChunk(ast);
        Fold.NormAllLoops(ast);
        while (Fold.ResugarFor(ast)) { }
        Fold.ShiftAllFor(ast);
        Propagate.PromoteTableRegisters(ast);
        Fold.Round(ast);
        while (Fold.ResugarFor(ast)) { }
        Fold.ShiftAllFor(ast);
        Fold.Round(ast);
        Propagate.RemoveDeadStores(ast);
        return new FrontResult { Ast = ast, Cff = p };
    }
}
