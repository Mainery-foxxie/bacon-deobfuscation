using MoonVeil.Core.Ast;
using MoonVeil.Core.Source;
using LStr = MoonVeil.Core.Ast.String;

namespace MoonVeil.Core.Naming;

internal static class DeadCode
{
    private static readonly HashSet<string> PureQueries = new()
    {
        "GetService", "FindFirstChild", "FindFirstChildOfClass", "FindFirstChildWhichIsA",
        "FindFirstAncestor", "FindFirstAncestorOfClass", "FindFirstAncestorWhichIsA", "IsA",
        "GetChildren", "GetDescendants", "GetPlayers", "IsDescendantOf", "IsAncestorOf", "GetFullName"
    };
    private static readonly HashSet<string> KnownServices = new()
    {
        "Workspace", "Players", "Lighting", "ReplicatedStorage", "ReplicatedFirst", "ServerStorage",
        "ServerScriptService", "StarterGui", "StarterPack", "StarterPlayer", "Teams", "SoundService", "Chat",
        "TextChatService", "LocalizationService", "TestService", "RunService", "UserInputService",
        "ContextActionService", "TweenService", "HttpService", "MarketplaceService", "TeleportService",
        "Debris", "CollectionService", "PathfindingService", "PhysicsService", "GuiService", "CoreGui",
        "VirtualInputManager", "VirtualUser", "Stats", "ProximityPromptService", "BadgeService", "GroupService",
        "TextService", "ContentProvider", "AssetService", "InsertService", "PolicyService", "SocialService",
        "VRService", "HapticService", "GamePassService", "DataStoreService", "MessagingService",
        "MemoryStoreService", "AnalyticsService", "AvatarEditorService", "VoiceChatService", "CaptureService",
        "NetworkClient", "RbxAnalyticsService", "KeyframeSequenceProvider", "Selection", "ChangeHistoryService",
        "LogService", "ScriptContext", "NotificationService", "GeometryService", "ExperienceNotificationService",
        "UserService", "AvatarCreationService", "StudioService", "MaterialService", "ControllerService",
        "RobloxReplicatedStorage", "CorePackages"
    };
    private static readonly HashSet<string> LibRoots = new()
    {
        "Vector3", "Vector2", "CFrame", "Color3", "UDim2", "UDim", "Enum", "math", "string", "table", "utf8",
        "bit32", "os", "task", "coroutine", "buffer", "BrickColor", "TweenInfo", "NumberRange", "Rect",
        "Region3", "Font", "Random", "DateTime", "PhysicalProperties", "NumberSequence", "ColorSequence"
    };
    private static readonly Dictionary<string, HashSet<string>> SafeProps = new()
    {
        ["Players"] = new() { "LocalPlayer" },
        ["DataModel"] = new() { "JobId", "PlaceId", "GameId", "CreatorId", "PlaceVersion" },
        ["UserInputService"] = new() { "TouchEnabled", "KeyboardEnabled", "MouseEnabled", "GamepadEnabled" },
        ["Workspace"] = new() { "CurrentCamera" },
        ["RunService"] = new() { "RenderStepped", "Heartbeat", "Stepped" },
        ["Player"] = new() { "Name", "DisplayName", "UserId" }
    };
    private static readonly HashSet<string> CoreMath = new()
    {
        "floor", "ceil", "abs", "max", "min", "clamp", "sqrt", "round", "sign", "fmod"
    };
    private static readonly HashSet<string> Arith = new() { "+", "-", "*", "/", "%", "//", "^" };
    private static readonly HashSet<Var> Num = new();
    private static readonly Dictionary<Var, string> Svc = new();

    private static bool SafeReceiver(Expr e)
    {
        e = Nm.Unparen(e);
        return e is Name n && n.Var is null && n.Text is "game" or "workspace" or "Game" or "Workspace";
    }

    private static bool QueryOk(string name, Expr receiver, List<Expr> args)
    {
        if (!SafeReceiver(receiver)) return false;
        foreach (var a in args)
            if (Nm.Unparen(a) is not (LStr or Number or TrueE or FalseE)) return false;
        if (name == "GetService")
        {
            var a = args.Count > 0 ? Nm.Unparen(args[0]) : null;
            return a is LStr s && KnownServices.Contains(s.Value);
        }
        return PureQueries.Contains(name) && name != "WaitForChild";
    }

    private static bool Pure(Expr e)
    {
        var e2 = Nm.Unparen(e);
        if (Clean.PureValue(e2)) return true;
        if (e2 is Method m && QueryOk(m.Name, m.Obj, m.Args)) return true;
        if (e2 is Call c && c.Func is Index ci && ci.Key is LStr ck && c.Args.Count > 0
            && QueryOk(ck.Value, ci.Obj, c.Args.Skip(1).ToList())) return true;
        return false;
    }

    private static string? KnownClass(Expr e)
    {
        e = Nm.Unparen(e);
        switch (e)
        {
            case Name n:
                if (n.Var is null)
                    return n.Text switch
                    {
                        "game" or "Game" => "DataModel",
                        "workspace" or "Workspace" => "Workspace",
                        _ => null
                    };
                return Svc.TryGetValue(n.Var, out var c) ? c : null;
            case Method m when m.Name == "GetService" && m.Args.Count == 1 && m.Args[0] is LStr a
                && KnownClass(m.Obj) == "DataModel":
                string name = a.Value;
                return KnownServices.Contains(name) ? name : null;
            case Index ix when ix.Key is LStr k:
            {
                string key = k.Value;
                string? cls = KnownClass(ix.Obj);
                if (cls == "DataModel" && KnownServices.Contains(key)) return key;
                if (cls == "Players" && key == "LocalPlayer") return "Player";
                return null;
            }
            default: return null;
        }
    }

    private static List<Expr>? Reduce(Expr e)
    {
        e = Nm.Unparen(e);
        switch (e)
        {
            case Number or LStr or Nil or TrueE or FalseE or Vararg or Function: return new List<Expr>();
            case Name: return new List<Expr>();
            case Index ix when ix.Key is LStr k:
            {
                string key = k.Value;
                if (ix.Obj is Name on && on.Var is null && LibRoots.Contains(on.Text)) return new List<Expr>();
                string? cls = KnownClass(ix.Obj);
                if (cls is not null && SafeProps.TryGetValue(cls, out var props) && props.Contains(key))
                    return new List<Expr>();
                if (KnownClass(e) is not null) return new List<Expr>();
                return null;
            }
            case BinOp b1 when b1.Op == "and" && b1.Left is Name ln && ln.Var is null
                && b1.Right is Index ri && ri.Obj is Name ron && ron.Var is null
                && ron.Text == ln.Text && ri.Key is LStr:
                return new List<Expr>();
            case BinOp b2 when b2.Op is "and" or "or":
            {
                var a = Reduce(b2.Left);
                var b = Reduce(b2.Right);
                if (a is null || b is null || b.Count > 0) return null;
                return a;
            }
            case BinOp b3 when Arith.Contains(b3.Op):
            {
                var parts = new List<Expr>();
                foreach (var x0 in new[] { b3.Left, b3.Right })
                {
                    var x = Nm.Unparen(x0);
                    if (Numeric(x, Num)) continue;
                    if (RandomCall(x)) { parts.Add(x); continue; }
                    return null;
                }
                return parts;
            }
            case UnOp u when u.Op == "not": return Reduce(u.Operand);
            case UnOp u2 when u2.Op == "-" && Numeric(u2.Operand, Num): return new List<Expr>();
            case UnOp u3 when u3.Op == "#":
            {
                var x = Nm.Unparen(u3.Operand);
                if (x is Method m && m.Name is "GetPlayers" or "GetChildren" or "GetDescendants" && m.Args.Count == 0
                    && KnownClass(m.Obj) is not null) return new List<Expr>();
                if (x is Table t) return Reduce(t);
                return null;
            }
            case Method m2 when QueryOk(m2.Name, m2.Obj, m2.Args): return new List<Expr>();
            case Table t2:
            {
                var outp = new List<Expr>();
                foreach (var f in t2.Fields)
                {
                    if (f.Kind == "expr")
                    {
                        var kr = Reduce((Expr)f.Key!);
                        if (kr is null) return null;
                        outp.AddRange(kr);
                    }
                    var vv = Nm.Unparen((Expr)f.Value);
                    if (vv is Call or Method) { outp.Add(vv); continue; }
                    var vr = Reduce((Expr)f.Value);
                    if (vr is null) return null;
                    outp.AddRange(vr);
                }
                return outp;
            }
        }
        if (RandomCall(e)) return new List<Expr> { e };
        return null;
    }

    private static bool RandomCall(Expr e)
    {
        e = Nm.Unparen(e);
        return e is Call c && c.Func is Index ix && ix.Obj is Name on && on.Var is null
            && on.Text == "math" && ix.Key is LStr k && k.Value == "random"
            && c.Args.All(a => Numeric(a, Num));
    }

    private static void ServiceVars(List<Stat> chunk, Occ occ)
    {
        for (int round = 0; round < 3; round++)
        {
            foreach (var st in Nm.IterStats(chunk))
                if (st is Local l && l.Names.Count == 1 && l.Exprs.Count == 1 && l.Vars.Count > 0)
                {
                    var v = l.Vars[0];
                    if (v is not null && occ.NWrites(v) <= 1 && !Svc.ContainsKey(v))
                    {
                        string? c = KnownClass(l.Exprs[0]);
                        if (c is not null) Svc[v] = c;
                    }
                }
        }
    }

    private static Call AsCall(Expr e) => e is Method m ? new Call(m, new List<Expr>()) : (Call)e;

    private static Stat? Effect(Expr e)
    {
        if (Pure(e)) return null;
        var e2 = Nm.Unparen(e);
        if (e2 is Call or Method) return new CallStat(AsCall(e2));
        var calls = Reduce(e);
        if (calls is not null)
        {
            if (calls.Count == 0) return null;
            if (calls.Count == 1) return new CallStat(AsCall(calls[0]));
            var body = new List<Stat>();
            foreach (var c in calls) body.Add(new CallStat(AsCall(c)));
            return new Do(body);
        }
        var v = new Var("_");
        return new Local(new List<string> { "_" }, new List<Expr> { e }, new List<string?> { null }, new List<Var> { v });
    }

    private static HashSet<Var> NumericVars(List<Stat> chunk)
    {
        var defs = new Dictionary<Var, List<Expr>>();
        var bad = new HashSet<Var>();
        foreach (var st in Nm.IterStats(chunk))
        {
            switch (st)
            {
                case Local l:
                    for (int i = 0; i < l.Names.Count; i++)
                    {
                        var v = i < l.Vars.Count ? l.Vars[i] : null;
                        if (v is null) continue;
                        if (i < l.Exprs.Count && l.Exprs.Count == l.Names.Count)
                        {
                            if (!defs.TryGetValue(v, out var d)) defs[v] = d = new List<Expr>();
                            d.Add(l.Exprs[i]);
                        }
                        else if (l.Exprs.Count > 0) bad.Add(v);
                    }
                    break;
                case Assign a:
                    for (int i = 0; i < a.Targets.Count; i++)
                    {
                        if (a.Targets[i] is not Name tn || tn.Var is null) continue;
                        if (a.Exprs.Count == a.Targets.Count)
                        {
                            if (!defs.TryGetValue(tn.Var, out var d)) defs[tn.Var] = d = new List<Expr>();
                            d.Add(a.Exprs[i]);
                        }
                        else bad.Add(tn.Var);
                    }
                    break;
                case CompoundAssign ca when ca.Target is Name cn && cn.Var is not null:
                    if (Arith.Contains(ca.Op))
                    {
                        if (!defs.TryGetValue(cn.Var, out var d)) defs[cn.Var] = d = new List<Expr>();
                        d.Add(ca.Expr);
                    }
                    else bad.Add(cn.Var);
                    break;
                case GenFor gf:
                    foreach (var v in gf.Vars) bad.Add(v);
                    break;
                case LocalFunction lf:
                    foreach (var v in lf.Vars) bad.Add(v);
                    break;
            }
        }
        foreach (var e in Nm.Nodes(chunk))
            if (e is Function f) foreach (var v in f.PVars) bad.Add(v);
        var num = new HashSet<Var>();
        foreach (var v in defs.Keys) if (!bad.Contains(v)) num.Add(v);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var v in num.ToList())
                if (!defs[v].All(e => Numeric(e, num))) { num.Remove(v); changed = true; }
        }
        return num;
    }

    private static bool Numeric(Expr e, HashSet<Var> num)
    {
        e = Nm.Unparen(e);
        switch (e)
        {
            case Number: return true;
            case Name n: return n.Var is not null && num.Contains(n.Var);
            case UnOp u when u.Op == "-": return Numeric(u.Operand, num);
            case BinOp b when Arith.Contains(b.Op): return Numeric(b.Left, num) && Numeric(b.Right, num);
            default: return false;
        }
    }

    private static HashSet<Stat> DeadFunctions(List<Stat> chunk, Occ occ)
    {
        var dead = new HashSet<Stat>();
        foreach (var st in Nm.IterStats(chunk))
            if (st is LocalFunction lf && lf.Vars.Count > 0)
            {
                var v = lf.Vars[0];
                int inner = Clean.CountReadsIn(lf.Func.Body, v);
                if (occ.NReads(v) - inner <= 0) dead.Add(st);
            }
        return dead;
    }

    private static int DropNumericMath(List<Stat> chunk)
    {
        Num.Clear();
        Num.UnionWith(NumericVars(chunk));
        int n = 0;
        void Fix(List<Stat> lst)
        {
            var outp = new List<Stat>();
            foreach (var st in lst)
            {
                foreach (var b in Nm.SubBlocks(st)) Fix(b);
                foreach (var e in Nm.StatExprs(st)) foreach (var f in Nm.FuncsInExpr(e)) Fix(f.Body);
                if (st is CallStat cs)
                {
                    var c = Nm.Unparen(cs.Call);
                    var inner = c is Call cw && cw.Func is Method mw && cw.Args.Count == 0 ? mw : c;
                    if (inner is Method && Pure(inner)) { n++; continue; }
                    if (c is Call cc && cc.Func is Index ci && ci.Obj is Name on && on.Var is null
                        && on.Text == "math" && ci.Key is LStr ck && CoreMath.Contains(ck.Value)
                        && cc.Args.Count > 0 && cc.Args.All(a => Numeric(a, Num)))
                    { n++; continue; }
                }
                outp.Add(st);
            }
            lst.Clear();
            lst.AddRange(outp);
        }
        Fix(chunk);
        return n;
    }

    public static int Run(List<Stat> chunk)
    {
        int total = 0;
        for (int round = 0; round < 20; round++)
        {
            total += DropNumericMath(chunk);
            var occ = new Occ(chunk);
            Num.Clear();
            Num.UnionWith(NumericVars(chunk));
            Svc.Clear();
            ServiceVars(chunk, occ);
            var deadf = DeadFunctions(chunk, occ);
            int n = 0;
            bool Unread(Var? v) => v is not null && occ.NReads(v) == 0;

            void Fix(List<Stat> lst)
            {
                var outp = new List<Stat>();
                foreach (var st in lst)
                {
                    foreach (var b in Nm.SubBlocks(st)) Fix(b);
                    foreach (var e in Nm.StatExprs(st)) foreach (var f in Nm.FuncsInExpr(e)) Fix(f.Body);
                    if (st is LocalFunction lf && deadf.Contains(st)) { n++; continue; }
                    if (st is Local l && l.Attribs.Count == 0 && l.Names.Count > 0)
                    {
                        if (l.Exprs.Count == 0)
                        {
                            var keepN = new List<string>();
                            var keepV = new List<Var>();
                            var keepA = new List<string?>();
                            for (int i = 0; i < l.Names.Count; i++)
                            {
                                var v = i < l.Vars.Count ? l.Vars[i] : null;
                                if (!Unread(v) || occ.NWrites(v!) > 0)
                                {
                                    keepN.Add(l.Names[i]);
                                    if (v is not null) keepV.Add(v);
                                    if (i < l.Attribs.Count) keepA.Add(l.Attribs[i]);
                                }
                            }
                            if (keepN.Count != l.Names.Count)
                            {
                                n++;
                                if (keepN.Count > 0)
                                {
                                    l.Names = keepN; l.Vars = keepV; l.Attribs = keepA;
                                    outp.Add(st);
                                }
                                continue;
                            }
                        }
                        else if (l.Names.Count == l.Exprs.Count)
                        {
                            bool any = false;
                            for (int i = 0; i < l.Names.Count; i++)
                            {
                                var v = i < l.Vars.Count ? l.Vars[i] : null;
                                if (Unread(v) && occ.NWrites(v!) <= 1) any = true;
                            }
                            if (any)
                            {
                                var effects = new List<Stat>();
                                var keepN = new List<string>();
                                var keepV = new List<Var>();
                                var keepE = new List<Expr>();
                                var keepA = new List<string?>();
                                for (int i = 0; i < l.Names.Count; i++)
                                {
                                    var v = i < l.Vars.Count ? l.Vars[i] : null;
                                    if (Unread(v) && occ.NWrites(v!) <= 1)
                                    {
                                        var ef = Effect(l.Exprs[i]);
                                        if (ef is not null) effects.Add(ef);
                                    }
                                    else
                                    {
                                        keepN.Add(l.Names[i]);
                                        if (v is not null) keepV.Add(v);
                                        keepE.Add(l.Exprs[i]);
                                        if (i < l.Attribs.Count) keepA.Add(l.Attribs[i]);
                                    }
                                }
                                if (keepN.Count == 0 || effects.Count > 0)
                                {
                                    n++;
                                    outp.AddRange(effects);
                                    if (keepN.Count > 0)
                                    {
                                        l.Names = keepN; l.Vars = keepV; l.Exprs = keepE; l.Attribs = keepA;
                                        outp.Add(st);
                                    }
                                    continue;
                                }
                            }
                        }
                        else if (l.Exprs.Count == 1 && l.Names.Count > 1)
                        {
                            while (l.Names.Count > 1)
                            {
                                int last = l.Vars.Count - 1;
                                if (last < 0) break;
                                var lv = l.Vars[last];
                                if (!Unread(lv) || occ.NWrites(lv) > 1) break;
                                l.Names.RemoveAt(l.Names.Count - 1);
                                l.Vars.RemoveAt(last);
                                if (last < l.Attribs.Count) l.Attribs.RemoveAt(last);
                                n++;
                            }
                            if (l.Vars.Count == 1 && Unread(l.Vars[0]) && occ.NWrites(l.Vars[0]) <= 1)
                            {
                                var ef = Effect(l.Exprs[0]);
                                n++;
                                if (ef is not null) outp.Add(ef);
                                continue;
                            }
                        }
                    }
                    if (st is Assign a && a.Targets.Count == a.Exprs.Count && a.Targets.Count == 1
                        && a.Targets[0] is Name tgn && Unread(tgn.Var))
                    {
                        var ef = Effect(a.Exprs[0]);
                        n++;
                        if (ef is not null) outp.Add(ef);
                        continue;
                    }
                    outp.Add(st);
                }
                var out2 = new List<Stat>();
                for (int idx = 0; idx < outp.Count; idx++)
                {
                    var st = outp[idx];
                    var nxt = idx + 1 < outp.Count ? outp[idx + 1] : null;
                    if (st is Local sl && sl.Names.Count == 1 && sl.Exprs.Count == 1 && sl.Vars.Count > 0
                        && sl.Vars[0] is not null && occ.NReads(sl.Vars[0]) == 0
                        && Nm.Unparen(sl.Exprs[0]) is Index ai && nxt is Assign na && na.Targets.Count == 1
                        && na.Targets[0] is Index bi)
                    {
                        if (ai.Obj is Name aon && bi.Obj is Name bon && aon.Var is not null
                            && aon.Var == bon.Var && ai.Key is LStr ak && bi.Key is LStr bk && ak.Value == bk.Value)
                        { n++; continue; }
                    }
                    out2.Add(st);
                }
                var flat = new List<Stat>();
                foreach (var st in out2)
                {
                    if (st is Do d && d.Body.All(x => x is CallStat)) flat.AddRange(d.Body);
                    else flat.Add(st);
                }
                lst.Clear();
                lst.AddRange(flat);
            }
            Fix(chunk);
            total += n;
            if (n == 0) break;
        }
        return total;
    }
}
