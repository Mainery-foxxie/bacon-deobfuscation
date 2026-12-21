using System.Globalization;
using System.Text;
using MoonVeil.Core.Ast;
using MoonVeil.Core.Rendering;
using MoonVeil.Core.Source;
using LStr = MoonVeil.Core.Ast.String;

namespace MoonVeil.Core.Naming;

public static class Post
{
    private static readonly HashSet<string> LuaKeywords = new()
    {
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "if", "in", "local",
        "nil", "not", "or", "repeat", "return", "then", "true", "until", "while",
        "continue", "self", "type", "typeof", "string", "table", "math", "game", "workspace",
        "script", "Enum", "task", "print", "warn", "error", "pairs", "ipairs", "select", "next",
        "tostring", "tonumber", "pcall", "xpcall", "require", "wait", "spawn", "delay", "tick",
        "bit32", "coroutine", "utf8", "buffer", "debug", "os", "unpack", "rawget", "rawset",
        "setmetatable", "getmetatable", "getfenv", "setfenv", "loadstring", "newproxy", "assert",
        "Instance", "Vector3", "Vector2", "CFrame", "Color3", "UDim2", "UDim", "TweenInfo",
        "BrickColor", "Ray", "Drawing", "shared", "_G", "_ENV", "getgenv", "getrenv"
    };
    private static readonly HashSet<string> GenericHints = new() { "v", "fn", "tbl", "str", "num", "arg" };
    private static readonly HashSet<string> UiKinds = new()
    {
        "Window", "Tab", "Section", "TabGroup", "Category", "Page", "Group", "Groupbox", "Toggle", "Button",
        "Slider", "Dropdown", "Label", "Paragraph", "Input", "Textbox", "TextBox", "Keybind", "Colorpicker",
        "ColorPicker", "Divider", "Folder", "Box", "Notification", "Menu", "Panel"
    };
    private static readonly HashSet<string> UiContainers = new()
    {
        "Tab", "Section", "Category", "Page", "Group", "Groupbox", "Folder", "Box", "Menu", "Panel"
    };
    private static readonly HashSet<string> UiTitleMethods = new()
    {
        "Header", "Label", "Paragraph", "AddLabel", "AddParagraph", "CreateLabel", "CreateParagraph",
        "AddHeader", "CreateHeader", "Title", "AddTitle"
    };
    private static readonly Dictionary<string, string> GuiSuffix = new()
    {
        ["TextLabel"] = "Label", ["TextButton"] = "Button", ["TextBox"] = "Box", ["Frame"] = "Frame",
        ["ScrollingFrame"] = "List", ["ImageLabel"] = "Image", ["ImageButton"] = "ImageButton",
        ["ScreenGui"] = "Gui", ["BillboardGui"] = "Billboard", ["Folder"] = "Folder", ["Part"] = "Part",
        ["Sound"] = "Sound", ["CanvasGroup"] = "Group", ["ViewportFrame"] = "Viewport"
    };
    private static readonly Dictionary<string, string> DecorSuffix = new()
    {
        ["UICorner"] = "Corner", ["UIStroke"] = "Stroke", ["UIPadding"] = "Padding",
        ["UIListLayout"] = "Layout", ["UIGridLayout"] = "Grid", ["UIGradient"] = "Gradient",
        ["UIScale"] = "Scale", ["UIAspectRatioConstraint"] = "Ratio", ["UISizeConstraint"] = "SizeConstraint"
    };
    private static readonly Dictionary<string, string> CallResultNames = new()
    {
        ["identifyexecutor"] = "executorName", ["getexecutorname"] = "executorName", ["gethwid"] = "hwid",
        ["gethui"] = "hiddenGui", ["getrawmetatable"] = "metatable", ["getnamecallmethod"] = "method",
        ["getconnections"] = "connections", ["readfile"] = "content", ["request"] = "response",
        ["http_request"] = "response", ["getcustomasset"] = "assetUrl", ["listfiles"] = "files",
        ["getgc"] = "gcObjects", ["getreg"] = "registry", ["getsenv"] = "scriptEnv"
    };
    private static readonly Dictionary<string, string[]> MultiResultNames = new()
    {
        ["WorldToViewportPoint"] = new[] { "screenPosition", "onScreen" },
        ["WorldToScreenPoint"] = new[] { "screenPosition", "onScreen" },
        ["FindPartOnRay"] = new[] { "hit", "hitPosition", "hitNormal" },
        ["FindPartOnRayWithIgnoreList"] = new[] { "hit", "hitPosition", "hitNormal" },
        ["FindPartOnRayWithWhitelist"] = new[] { "hit", "hitPosition", "hitNormal" },
        ["Raycast"] = new[] { "raycastResult" },
        ["GetMouseLocation"] = new[] { "mousePosition" },
        ["ToHSV"] = new[] { "hue", "saturation", "brightness" },
        ["ToOrientation"] = new[] { "rx", "ry", "rz" },
        ["ToEulerAnglesXYZ"] = new[] { "rx", "ry", "rz" },
        ["ToEulerAnglesYXZ"] = new[] { "rx", "ry", "rz" },
        ["GetBoundingBox"] = new[] { "boxCFrame", "boxSize" },
        ["ViewportPointToRay"] = new[] { "ray" },
        ["ScreenPointToRay"] = new[] { "ray" },
        ["GetPivot"] = new[] { "pivot" },
        ["GetExtentsSize"] = new[] { "extents" },
        ["GetTextSize"] = new[] { "textSize" },
        ["GetPlayerFromCharacter"] = new[] { "player" },
        ["GetPlayerByUserId"] = new[] { "player" },
        ["GetNameFromUserIdAsync"] = new[] { "userName" },
        ["GetUserIdFromNameAsync"] = new[] { "userId" },
        ["GetFriendsOnline"] = new[] { "onlineFriends" },
        ["GetRankInGroup"] = new[] { "rank" },
        ["GetRoleInGroup"] = new[] { "role" },
        ["IsInGroup"] = new[] { "inGroup" },
        ["UserOwnsGamePassAsync"] = new[] { "ownsPass" },
        ["GetProductInfo"] = new[] { "productInfo" },
        ["InvokeServer"] = new[] { "response" },
        ["GetAttribute"] = new[] { "attribute" }
    };
    private static readonly Dictionary<string, string[]> SignalParams = new()
    {
        ["InputBegan"] = new[] { "input", "gameProcessed" },
        ["InputEnded"] = new[] { "input", "gameProcessed" },
        ["InputChanged"] = new[] { "input", "gameProcessed" },
        ["PlayerAdded"] = new[] { "player" },
        ["PlayerRemoving"] = new[] { "player" },
        ["CharacterAdded"] = new[] { "character" },
        ["CharacterRemoving"] = new[] { "character" },
        ["Touched"] = new[] { "hit" },
        ["TouchEnded"] = new[] { "hit" },
        ["ChildAdded"] = new[] { "child" },
        ["ChildRemoved"] = new[] { "child" },
        ["DescendantAdded"] = new[] { "descendant" },
        ["DescendantRemoving"] = new[] { "descendant" },
        ["Heartbeat"] = new[] { "dt" },
        ["RenderStepped"] = new[] { "dt" },
        ["Stepped"] = new[] { "time", "dt" },
        ["FocusLost"] = new[] { "enterPressed" },
        ["Died"] = Array.Empty<string>(),
        ["Chatted"] = new[] { "message" },
        ["MouseButton1Click"] = Array.Empty<string>(),
        ["Activated"] = Array.Empty<string>(),
        ["OnClientEvent"] = Array.Empty<string>(),
        ["OnServerEvent"] = new[] { "player" },
        ["Changed"] = new[] { "value" },
        ["JumpRequest"] = Array.Empty<string>(),
        ["Triggered"] = new[] { "player" },
        ["TextChanged"] = Array.Empty<string>(),
        ["MouseEnter"] = new[] { "x", "y" },
        ["MouseLeave"] = new[] { "x", "y" }
    };
    private const int LocalLimit = 180;

    private static Var? VarAt(Local l, int i) => i >= 0 && i < l.Vars.Count ? l.Vars[i] : null;

    public static int PiConstants(List<Stat> stats)
    {
        foreach (var e in Nm.Nodes(stats))
            if (e is Name n && n.Var is not null && n.Var.Name == "math") return 0;
        var list = new List<(double, Func<Expr>)>
        {
            (Math.PI, () => new Index(new Name("math", null), new LStr("pi"))),
            (Math.PI * 2, () => new BinOp("*", new Index(new Name("math", null), new LStr("pi")), new Number(2.0))),
            (Math.PI * 3, () => new BinOp("*", new Index(new Name("math", null), new LStr("pi")), new Number(3.0))),
            (Math.PI / 2, () => new BinOp("/", new Index(new Name("math", null), new LStr("pi")), new Number(2.0))),
            (Math.PI / 3, () => new BinOp("/", new Index(new Name("math", null), new LStr("pi")), new Number(3.0))),
            (Math.PI / 4, () => new BinOp("/", new Index(new Name("math", null), new LStr("pi")), new Number(4.0))),
            (Math.PI / 6, () => new BinOp("/", new Index(new Name("math", null), new LStr("pi")), new Number(6.0))),
            (Math.PI / 8, () => new BinOp("/", new Index(new Name("math", null), new LStr("pi")), new Number(8.0))),
            (Math.PI / 12, () => new BinOp("/", new Index(new Name("math", null), new LStr("pi")), new Number(12.0))),
            (Math.PI / 180, () => new BinOp("/", new Index(new Name("math", null), new LStr("pi")), new Number(180.0))),
            (Math.PI * 3 / 2, () => new BinOp("/", new BinOp("*", new Index(new Name("math", null), new LStr("pi")), new Number(3.0)), new Number(2.0))),
            (Math.PI * 3 / 4, () => new BinOp("/", new BinOp("*", new Index(new Name("math", null), new LStr("pi")), new Number(3.0)), new Number(4.0)))
        };
        int count = 0;
        Expr? Fn(Expr x)
        {
            if (x is Number num && num.Value is double d && d != 0)
            {
                double abs = Math.Abs(d);
                foreach (var (val, build) in list)
                    if (abs == val)
                    {
                        count++;
                        var node = build();
                        return d > 0 ? node : new UnOp("-", node);
                    }
            }
            return null;
        }
        AstOps.MapExprs(stats, AstOps.WithFunctions(Fn));
        return count;
    }

    public static void Finish(List<Stat> body)
    {
        SrcClean.Polish(body);
        DeadCode.Run(body);
        FixFunctions(body, true);
        UnshareVars(body);
        var globals = CollectGlobals(body);
        new Namer(globals).Run(body);
        Tidy(body);
        LimitLocals(body);
    }

    private static int UnshareVars(List<Stat> stats)
    {
        var seen = new HashSet<Var>();
        int count = 0;
        void Rebind(IEnumerable<Stat> nodes, Var v, Var nv)
        {
            foreach (var e in Nm.Nodes(nodes))
                if (e is Name n && ReferenceEquals(n.Var, v)) n.Var = nv;
        }
        Var Fresh(Var v)
        {
            var nv = new Var(v.Name, v.Kind, v.Func) { Orig = v.Orig };
            count++;
            return nv;
        }
        void Func(Function f)
        {
            for (int i = 0; i < f.PVars.Count; i++)
            {
                var v = f.PVars[i];
                if (v is null) continue;
                if (seen.Contains(v))
                {
                    var nv = Fresh(v);
                    f.PVars[i] = nv;
                    Rebind(f.Body, v, nv);
                    seen.Add(nv);
                }
                else seen.Add(v);
            }
            Block(f.Body);
        }
        void ExprsFuncs(Stat st)
        {
            foreach (var e in Nm.StatExprs(st))
                foreach (var f in Nm.FuncsInExpr(e)) Func(f);
        }
        void Block(List<Stat> lst)
        {
            for (int i = 0; i < lst.Count; i++)
            {
                var st = lst[i];
                if (st is LocalFunction lf)
                {
                    if (lf.Vars.Count > 0)
                    {
                        var v = lf.Vars[0];
                        if (seen.Contains(v))
                        {
                            var nv = Fresh(v);
                            lf.Vars[0] = nv;
                            Rebind(new[] { new Return(new List<Expr> { lf.Func }) }, v, nv);
                            Rebind(lst.Skip(i + 1), v, nv);
                            seen.Add(nv);
                        }
                        else seen.Add(v);
                    }
                    Func(lf.Func);
                    continue;
                }
                ExprsFuncs(st);
                if (st is Local l)
                {
                    for (int k = 0; k < l.Vars.Count; k++)
                    {
                        var v = l.Vars[k];
                        if (v is null) continue;
                        if (seen.Contains(v))
                        {
                            var nv = Fresh(v);
                            l.Vars[k] = nv;
                            Rebind(lst.Skip(i + 1), v, nv);
                            seen.Add(nv);
                        }
                        else seen.Add(v);
                    }
                }
                else if (st is NumFor nf)
                {
                    for (int k = 0; k < nf.Vars.Count; k++)
                    {
                        var v = nf.Vars[k];
                        if (seen.Contains(v))
                        {
                            var nv = Fresh(v);
                            nf.Vars[k] = nv;
                            Rebind(nf.Body, v, nv);
                            seen.Add(nv);
                        }
                        else seen.Add(v);
                    }
                }
                else if (st is GenFor gf)
                {
                    for (int k = 0; k < gf.Vars.Count; k++)
                    {
                        var v = gf.Vars[k];
                        if (seen.Contains(v))
                        {
                            var nv = Fresh(v);
                            gf.Vars[k] = nv;
                            Rebind(gf.Body, v, nv);
                            seen.Add(nv);
                        }
                        else seen.Add(v);
                    }
                }
                foreach (var b in Nm.SubBlocks(st)) Block(b);
            }
        }
        Block(stats);
        return count;
    }

    private static void FixFunctions(List<Stat> stats, bool top = false)
    {
        if (stats.Count > 0 && stats[^1] is Return r0 && r0.Exprs.Count == 0) stats.RemoveAt(stats.Count - 1);
        var outp = new List<Stat>();
        foreach (var st in stats)
        {
            foreach (var e in Nm.StatExprs(st))
                foreach (var f in Nm.FuncsInExpr(e)) FixFunctions(f.Body);
            if (st is LocalFunction lf) FixFunctions(lf.Func.Body);
            foreach (var b in Nm.SubBlocks(st)) FixFunctionsInner(b);
            if (st is Local l && l.Names.Count == 1 && l.Exprs.Count == 1 && l.Exprs[0] is Function lfex)
            {
                outp.Add(new LocalFunction(l.Names[0], lfex, new List<Var>(l.Vars)));
                continue;
            }
            if (st is Local l2 && l2.Exprs.Count > 0 && l2.Exprs.All(x => x is Nil) && l2.Exprs.Count <= l2.Names.Count)
            {
                outp.Add(new Local(new List<string>(l2.Names), new List<Expr>(), new List<string?>(), new List<Var>(l2.Vars)));
                continue;
            }
            if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Exprs[0] is Function aex && Dotted(a.Targets[0]))
            {
                outp.Add(new FunctionStat(a.Targets[0], aex, false));
                continue;
            }
            outp.Add(st);
        }
        var merged = MergeDeclFunc(outp);
        stats.Clear();
        stats.AddRange(merged);
    }

    private static void FixFunctionsInner(List<Stat> stats)
    {
        var outp = new List<Stat>();
        foreach (var st in stats)
        {
            foreach (var e in Nm.StatExprs(st))
                foreach (var f in Nm.FuncsInExpr(e)) FixFunctions(f.Body);
            if (st is LocalFunction lf) FixFunctions(lf.Func.Body);
            foreach (var b in Nm.SubBlocks(st)) FixFunctionsInner(b);
            if (st is Local l && l.Names.Count == 1 && l.Exprs.Count == 1 && l.Exprs[0] is Function lfex)
            {
                outp.Add(new LocalFunction(l.Names[0], lfex, new List<Var>(l.Vars)));
                continue;
            }
            if (st is Local l2 && l2.Exprs.Count > 0 && l2.Exprs.All(x => x is Nil) && l2.Exprs.Count <= l2.Names.Count)
            {
                outp.Add(new Local(new List<string>(l2.Names), new List<Expr>(), new List<string?>(), new List<Var>(l2.Vars)));
                continue;
            }
            if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Exprs[0] is Function aex && Dotted(a.Targets[0]))
            {
                outp.Add(new FunctionStat(a.Targets[0], aex, false));
                continue;
            }
            outp.Add(st);
        }
        var merged = MergeDeclFunc(outp);
        stats.Clear();
        stats.AddRange(merged);
    }

    private static List<Stat> MergeDeclFunc(List<Stat> outp)
    {
        var res = new List<Stat>();
        foreach (var st in outp)
        {
            if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1 && a.Exprs[0] is Function f
                && a.Targets[0] is Name tn && tn.Var is not null && res.Count > 0
                && res[^1] is Local prev && prev.Exprs.Count == 0 && prev.Attribs.Count == 0
                && prev.Vars.Contains(tn.Var))
            {
                var v = tn.Var;
                int k = prev.Vars.IndexOf(v);
                var names = new List<string>(prev.Names);
                var vars = new List<Var>(prev.Vars);
                var attribs = new List<string?>(prev.Attribs);
                string name = names[k];
                names.RemoveAt(k);
                vars.RemoveAt(k);
                if (k < attribs.Count) attribs.RemoveAt(k);
                if (names.Count == 0) res.RemoveAt(res.Count - 1);
                else { prev.Names = names; prev.Vars = vars; prev.Attribs = attribs; }
                res.Add(new LocalFunction(name, f, new List<Var> { v }));
                continue;
            }
            res.Add(st);
        }
        return res;
    }

    private static bool Dotted(Expr e)
    {
        if (e is Name) return false;
        while (e is Index ix)
        {
            if (ix.Key is not LStr k || !LuaText.IsIdent(k.Value)) return false;
            e = ix.Obj;
        }
        return e is Name;
    }

    private static void Tidy(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            foreach (var b in Nm.SubBlocks(st)) Tidy(b);
            foreach (var e in Nm.StatExprs(st)) foreach (var f in Nm.FuncsInExpr(e)) Tidy(f.Body);
            if (st is LocalFunction lf) Tidy(lf.Func.Body);
        }
    }

    private static HashSet<string> CollectGlobals(List<Stat> stats)
    {
        var outp = new HashSet<string>();
        foreach (var e in Nm.Nodes(stats))
            if (e is Name n && n.Var is null) outp.Add(n.Text);
        foreach (var st in AllStats(stats))
            if (st is FunctionStat fs)
            {
                Expr x = fs.Target;
                while (x is Index ix) x = ix.Obj;
                if (x is Name n && n.Var is null) outp.Add(n.Text);
            }
        return outp;
    }

    private static IEnumerable<Stat> AllStats(List<Stat> stats)
    {
        var stack = new Stack<List<Stat>>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            var lst = stack.Pop();
            foreach (var st in lst)
            {
                yield return st;
                foreach (var b in Nm.SubBlocks(st)) stack.Push(b);
                if (st is LocalFunction lf) { stack.Push(lf.Func.Body); continue; }
                foreach (var e in Nm.StatExprs(st))
                    foreach (var f in Nm.FuncsInExpr(e)) stack.Push(f.Body);
            }
        }
    }

    private static bool IsCallGeneric(string? name)
    {
        if (name is null) return false;
        string w = Nm.StripDigits(name);
        return w is "v" or "arg" or "tbl" or "str" or "num";
    }

    private sealed class Namer
    {
        private readonly HashSet<string> _taken;
        private readonly HashSet<string> _globals;
        private readonly Dictionary<string, int> _counter = new();
        private readonly HashSet<Var> _named = new();
        private readonly HashSet<Function> _namedFuncs = new();
        private readonly List<Var> _keep = new();
        private readonly Dictionary<Var, string> _baseOf = new();
        private readonly Dictionary<Var, List<string>> _alts = new();
        private readonly HashSet<Var> _read = new();
        private readonly Dictionary<Function, List<string>> _paramHints = new();
        private Usage _usage = null!;
        private readonly Dictionary<Var, string> _titles = new();
        private readonly Dictionary<Var, string> _labels = new();
        private readonly Dictionary<Var, Var> _parentOf = new();
        private readonly Dictionary<Var, string> _multi = new();
        private readonly HashSet<Var> _creators = new();

        public Namer(HashSet<string> globalsUsed)
        {
            _taken = new HashSet<string>(globalsUsed);
            _taken.UnionWith(LuaKeywords);
            _globals = new HashSet<string>(_taken);
        }

        private static bool ValidHint(string h)
        {
            if (h.Length == 0 || !(Nm.IsLe(h[0]) || h[0] == '_')) return false;
            for (int i = 1; i < h.Length; i++)
                if (!(Nm.IsAl(h[i]) || h[i] == '_')) return false;
            return true;
        }

        private List<string> Alternatives(Var v, string basename)
        {
            var outp = new List<string>();
            if (v is null) return outp;
            string?[] hs = { _usage.UiVar.TryGetValue(v, out var u) ? u : null, _usage.SinkHint(v), v.Kind != "param" && WritesHint(v) is string w ? w : null };
            foreach (var h in hs)
                if (h is not null && h != basename && !GenericHints.Contains(h) && !outp.Contains(h) && ValidHint(h))
                    outp.Add(h);
            return outp;
        }

        private string Fresh(string basename, Var? v = null)
        {
            basename ??= "v";
            if (basename.Length == 0) basename = "v";
            if (v is not null)
            {
                _baseOf[v] = basename;
                _alts[v] = Alternatives(v, basename);
            }
            if (!_taken.Contains(basename))
            {
                _taken.Add(basename);
                return basename;
            }
            int k = _counter.TryGetValue(basename, out int kk) ? kk : 1;
            while (true)
            {
                k++;
                string cand = basename + k.ToString(CultureInfo.InvariantCulture);
                if (!_taken.Contains(cand))
                {
                    _counter[basename] = k;
                    _taken.Add(cand);
                    return cand;
                }
            }
        }

        public void Run(List<Stat> stats)
        {
            foreach (var e in Nm.Nodes(stats))
                if (e is Name n && n.Var is not null) _read.Add(n.Var);
            foreach (var e in Nm.Nodes(stats))
                if (e is Method m && m.Name is "Connect" or "Once" or "ConnectParallel" or "Wait" && m.Args.Count > 0)
                {
                    var o = m.Obj;
                    if (o is Index oi && oi.Key is LStr ok && m.Args[0] is Function af
                        && SignalParams.TryGetValue(ok.Value, out var names))
                        _paramHints[af] = new List<string>(names);
                }
            _usage = new Usage(stats, Nm.SimpleName);
            Titles(stats);
            Labels(stats);
            Parents(stats);
            MultiResults(stats);
            foreach (var st in AllStats(stats))
            {
                Var? fv = null;
                Function? fn = null;
                if (st is LocalFunction lf) { fv = lf.Vars.Count > 0 ? lf.Vars[0] : null; fn = lf.Func; }
                else if (st is Local l && l.Names.Count == 1 && l.Exprs.Count == 1 && l.Exprs[0] is Function lf2)
                { fv = VarAt(l, 0); fn = lf2; }
                if (fn is null || fn.PVars.Count == 0 || fv is null) continue;
                var p0 = fn.PVars[0];
                foreach (var x in Nm.Nodes(fn.Body))
                    if (x is Call c && c.Func is Index ci && ci.Obj is Name co && co.Text == "Instance"
                        && co.Var is null && c.Args.Count > 0 && c.Args[0] is Name an && an.Var == p0)
                    { _creators.Add(fv); break; }
            }
            Block(stats, 0);
            CallSitePass(stats);
            RolePass(stats);
            Rescope(stats);
        }

        private static string? InstanceClass(Expr e)
        {
            e = Nm.Unparen(e);
            if (e is Call c && c.Func is Index ix && ix.Obj is Name on && on.Var is null
                && on.Text == "Instance" && ix.Key is LStr k && k.Value == "new" && c.Args.Count > 0
                && c.Args[0] is LStr a) return a.Value;
            return null;
        }

        private static string Suffixed(string basename, string suffix)
        {
            if (basename.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return basename.Length > 40 ? basename[..40] : basename;
            string r = basename + suffix;
            return r.Length > 40 ? r[..40] : r;
        }

        private void Titles(List<Stat> stats)
        {
            foreach (var e in Nm.Nodes(stats))
                if (e is Method m && UiTitleMethods.Contains(m.Name) && m.Obj is Name on && on.Var is not null
                    && !_titles.ContainsKey(on.Var))
                {
                    string? t = TitleOfArgs(m.Args);
                    if (t is not null) _titles[on.Var] = t;
                }
        }

        private static string? TitleOfArgs(List<Expr> args)
        {
            if (args.Count == 0) return null;
            if (args[0] is LStr s) return Nm.Camel(Nm.TitleText(s.Value), 3);
            if (args[0] is Table t)
                foreach (var f in t.Fields)
                    if (f.Kind is "name" or "named" or "expr" && f.Key is LStr k && f.Value is LStr v
                        && k.Value is "Title" or "Name" or "Text")
                        return Nm.Camel(Nm.TitleText(v.Value), 3);
            return null;
        }

        private void Labels(List<Stat> stats)
        {
            var name = new Dictionary<Var, string>();
            var text = new Dictionary<Var, string>();
            foreach (var st in AllStats(stats))
                if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1
                    && a.Targets[0] is Index ix && ix.Obj is Name on && on.Var is not null
                    && ix.Key is LStr k && a.Exprs[0] is LStr ex)
                {
                    var c = Nm.Camel(Nm.TitleText(ex.Value), 3);
                    if (c is null) continue;
                    if (k.Value == "Name" && !name.ContainsKey(on.Var)) name[on.Var] = c;
                    else if (k.Value == "Text" && !text.ContainsKey(on.Var)) text[on.Var] = c;
                }
            foreach (var kv in text) _labels[kv.Key] = kv.Value;
            foreach (var kv in name) _labels[kv.Key] = kv.Value;
        }

        private void Parents(List<Stat> stats)
        {
            foreach (var st in AllStats(stats))
            {
                if (st is Local l && l.Names.Count == l.Exprs.Count)
                {
                    for (int i = 0; i < l.Names.Count; i++)
                    {
                        var e2 = Nm.Unparen(l.Exprs[i]);
                        string? cls = InstanceClass(e2);
                        if (cls is not null && e2 is Call c && c.Args.Count > 1 && c.Args[1] is Name an
                            && an.Var is not null && VarAt(l, i) is Var v)
                            if (!_parentOf.ContainsKey(v)) _parentOf[v] = an.Var;
                    }
                }
                else if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1
                    && a.Targets[0] is Index ix && ix.Obj is Name on && on.Var is not null
                    && ix.Key is LStr k && k.Value == "Parent" && a.Exprs[0] is Name ex && ex.Var is not null)
                {
                    if (!_parentOf.ContainsKey(on.Var)) _parentOf[on.Var] = ex.Var;
                }
            }
        }

        private void MultiResults(List<Stat> stats)
        {
            foreach (var st in AllStats(stats))
            {
                List<Var?> targets;
                Expr e;
                if (st is Local l && l.Exprs.Count == 1)
                {
                    targets = new List<Var?>(l.Vars);
                    e = l.Exprs[0];
                }
                else if (st is Assign a && a.Exprs.Count == 1)
                {
                    targets = a.Targets.Select(t => t is Name n ? n.Var : null).ToList();
                    e = a.Exprs[0];
                }
                else continue;
                e = Nm.Unparen(e);
                if (e is not Method m || !MultiResultNames.TryGetValue(m.Name, out var names0)) continue;
                var names = new List<string>(names0);
                if (m.Name == "GetAttribute" && m.Args.Count > 0 && m.Args[0] is LStr arg)
                {
                    string? c = Nm.Camel(arg.Value, 3);
                    if (c is not null) names = new List<string> { c };
                }
                for (int i = 0; i < targets.Count && i < names.Count; i++)
                    if (targets[i] is not null && !_multi.ContainsKey(targets[i]!)) _multi[targets[i]!] = names[i];
            }
        }

        private string? Hint(Expr e)
        {
            switch (e)
            {
                case Paren p: return Hint(p.Expr);
                case Method m:
                {
                    if (m.Name == "GetService" && m.Args.Count > 0 && m.Args[0] is LStr s0) return Nm.Ident(s0.Value);
                    if (m.Name is "WaitForChild" or "FindFirstChild" or "FindFirstChildOfClass"
                        or "FindFirstChildWhichIsA" or "FindFirstAncestor" && m.Args.Count > 0
                        && m.Args[0] is LStr s1)
                    {
                        string? n = Nm.Ident(s1.Value);
                        return n is not null && Nm.IsUp(n[0]) && m.Name != "WaitForChild" ? Nm.LowerFirst(n) : n;
                    }
                    if (m.Name == "GetMouse") return "mouse";
                    if (m.Name is "GetChildren" or "GetDescendants" or "GetPlayers") return Nm.LowerFirst(m.Name[3..]);
                    if (m.Name == "Clone") return "clone";
                    if (m.Name == "Connect") return "connection";
                    if (m.Name == "Create") return "tween";
                    if (m.Name is "HttpGet" or "HttpGetAsync") return "response";
                    if (m.Name == "JSONDecode") return "data";
                    if (m.Name == "JSONEncode") return "json";
                    string? kind = null;
                    var mm = System.Text.RegularExpressions.Regex.Match(m.Name, @"^(?:Create|Add|Make|New|Get|Find|Load)([A-Z][A-Za-z0-9_]{2,})$");
                    if (mm.Success) kind = mm.Groups[1].Value;
                    else if (UiKinds.Contains(m.Name)) kind = m.Name;
                    if (kind is not null)
                    {
                        if (m.Args.Count > 0 && m.Args[0] is LStr title && UiContainers.Contains(kind))
                        {
                            string? t = Nm.Camel(Nm.TitleText(title.Value), 3);
                            if (t is not null) return (t + kind).Length > 40 ? (t + kind)[..40] : t + kind;
                        }
                        if (m.Args.Count > 0 && m.Args[^1] is Table tb && kind != "Window")
                            foreach (var f in tb.Fields)
                                if (f.Kind is "name" or "named" or "expr" && f.Key is LStr fk && f.Value is LStr fv
                                    && fk.Value is "Title" or "Name" or "Text")
                                {
                                    string? t = Nm.Camel(fv.Value, 3);
                                    if (t is not null) return (t + kind).Length > 40 ? (t + kind)[..40] : t + kind;
                                }
                        return Nm.LowerFirst(kind);
                    }
                    break;
                }
                case Call c:
                {
                    var f = c.Func;
                    string? callee = f is Name fn ? fn.Text : f is Index fi && fi.Key is LStr fk ? fk.Value : null;
                    if (callee is not null && CallResultNames.TryGetValue(callee, out var cr)) return cr;
                    if (f is Index ix && ix.Obj is Name on && on.Var is null && ix.Key is LStr key)
                    {
                        string root = on.Text;
                        string k = key.Value;
                        if (root == "Instance" && k == "new" && c.Args.Count > 0 && c.Args[0] is LStr cls)
                            return Nm.LowerFirst(Nm.Ident(cls.Value));
                        if (root == "Instance" && k == "new") return "instance";
                        if (root is "Vector3" or "Vector2" or "CFrame" or "Color3" or "UDim2" or "TweenInfo")
                            return char.ToLowerInvariant(root[0]) + root[1..];
                        if (root == "Drawing" && k == "new" && c.Args.Count > 0 && c.Args[0] is LStr dcls)
                            return Nm.LowerFirst(Nm.Ident(dcls.Value));
                        if (Nm.IsUp(root[0]) && root is not ("Instance" or "Enum")) return Nm.LowerFirst(root);
                        if (root == "math" && c.Args.Count > 0)
                        {
                            string? h = Hint(c.Args[0]);
                            if (h is not null && !GenericHints.Contains(h)) return h;
                        }
                        if (root == "os" && k is "clock" or "time") return "now";
                    }
                    if (f is Name nf && nf.Var is not null && _creators.Contains(nf.Var) && c.Args.Count > 0
                        && c.Args[0] is LStr cn && Nm.StartsUpperClass(cn.Value))
                        return Nm.LowerFirst(Nm.Ident(cn.Value));
                    if (f is Name nf2 && nf2.Var is not null && _named.Contains(nf2.Var))
                    {
                        var create = System.Text.RegularExpressions.Regex.Match(nf2.Var.Name, @"^(?:create|get|make|load|build|new)([A-Z][A-Za-z0-9_]*?)\d*$");
                        if (create.Success) return Nm.LowerFirst(create.Groups[1].Value);
                    }
                    if (f is Name nf3 && nf3.Var is null)
                    {
                        if (nf3.Text is "tick" or "time" or "elapsedTime") return "now";
                        if (nf3.Text is "getgenv" or "getrenv" or "getfenv") return "env";
                        if (nf3.Text == "require") return "module";
                        if (nf3.Text == "loadstring") return "chunk";
                        if (nf3.Text == "tostring") return "str";
                        if (nf3.Text == "tonumber") return "num";
                        if (nf3.Text == "setmetatable") return "object";
                    }
                    if (f is Call fc && fc.Func is Name fcn && fcn.Var is null && fcn.Text == "loadstring") return "lib";
                    break;
                }
                case Index ix2 when ix2.Key is LStr mk && mk.Value == "Magnitude": return "distance";
                case BinOp b when b.Op is "/" or "-" or "*":
                {
                    var l = Nm.Unparen(b.Left);
                    var r = Nm.Unparen(b.Right);
                    string? lk = l is Index li && li.Key is LStr lik ? lik.Value : null;
                    string? rk = r is Index ri && ri.Key is LStr rik ? rik.Value : null;
                    if (b.Op == "/" && lk is not null && rk is not null && rk.EndsWith(lk, StringComparison.OrdinalIgnoreCase)
                        && Nm.Ident(lk) is not null) return Nm.LowerFirst(Nm.Ident(lk)!) + "Ratio";
                    if (b.Op == "-" && lk is not null && lk == rk && Nm.Ident(lk) is not null)
                        return lk is "Position" or "CFrame" or "AbsolutePosition" ? "offset" : "delta" + Nm.Ident(lk);
                    bool half = b.Op == "*" && (Nm.NumVal(r) == 0.5 || Nm.NumVal(l) == 0.5)
                        || b.Op == "/" && Nm.NumVal(r) == 2;
                    if (half)
                    {
                        var other = Nm.NumVal(r) is not null ? l : r;
                        string? h = Hint(other);
                        if (h is not null && !GenericHints.Contains(h)
                            && h.Length > 0 && Nm.IsLo(h[0]) && h.Skip(1).All(Nm.IsAl))
                            return "half" + char.ToUpperInvariant(h[0]) + h[1..];
                    }
                    break;
                }
                case Index ix3 when ix3.Key is LStr ik:
                {
                    string? n = Nm.Ident(ik.Value);
                    if (n == "Value")
                    {
                        string? h = Hint(ix3.Obj);
                        return h is not null && !GenericHints.Contains(h) ? h : null;
                    }
                    if (n is not null) return Nm.LowerFirst(n);
                    break;
                }
                case BinOp bb when bb.Op is "or" or "and":
                {
                    string? h = Hint(bb.Right) ?? Hint(bb.Left);
                    return h is null ? null : AliasKeep(h);
                }
                case Name n0 when n0.Var is null: return AliasNone(n0.Text);
                case Name n1 when n1.Var is not null && _named.Contains(n1.Var) && n1.Var.Name != "_":
                {
                    string baseName = Nm.StripDigits(n1.Var.Name);
                    return baseName.Length > 0 && !GenericHints.Contains(baseName) ? baseName : null;
                }
                case LStr ss when System.Text.RegularExpressions.Regex.IsMatch(ss.Value, @"^https?://"): return "url";
                case Table: return "tbl";
                case Function: return "fn";
                case LStr: return "str";
            }
            return null;
        }

        private static string? AliasKeep(string h)
        {
            return h switch
            {
                "request" or "http_request" => "httpRequest",
                "syn" => null,
                _ => h
            };
        }

        private static string? AliasNone(string h)
        {
            return h switch
            {
                "request" or "http_request" => "httpRequest",
                _ => null
            };
        }

        private void NameVar(Var? v, string? hint, bool useUsage = true)
        {
            if (v is null || _named.Contains(v)) return;
            _named.Add(v);
            if (v.Orig == "_") { v.Name = "_"; return; }
            if ((hint is null || GenericHints.Contains(hint) || hint is "object" or "value" or "result" or "amount" or "data")
                && _multi.TryGetValue(v, out var mh)) hint = mh;
            if ((hint is null || GenericHints.Contains(hint)) && useUsage)
            {
                string? uh = _usage.VarHint(v);
                if (uh is not null) hint = uh;
            }
            _keep.Add(v);
            v.Name = Fresh(hint ?? "v", v);
        }

        private void Block(List<Stat> stats, int depth)
        {
            foreach (var st in stats)
            {
                switch (st)
                {
                    case Local l:
                    {
                        string[]? multi = null;
                        if (l.Exprs.Count == 1 && l.Exprs[0] is Call lc && lc.Func is Name lfn
                            && lfn.Var is null && lfn.Text is "pcall" or "xpcall")
                            multi = l.Names.Count > 1 ? new[] { "ok", "result" } : new[] { "ok" };
                        for (int i = 0; i < l.Names.Count; i++)
                        {
                            string? h = i < l.Exprs.Count && l.Exprs.Count == l.Names.Count ? Hint(l.Exprs[i]) : null;
                            var v = VarAt(l, i);
                            if (h is null && (l.Exprs.Count == 0 || l.Exprs.All(x => x is Nil))) h = WritesHint(v);
                            else if (h is null && l.Exprs.Count == l.Names.Count && i < l.Exprs.Count && Nm.IsLiteral(l.Exprs[i]))
                                h = WritesHint(v);
                            if (multi is not null) h = i < multi.Length ? multi[i] : "result";
                            string? cls = i < l.Exprs.Count && l.Exprs.Count == l.Names.Count ? InstanceClass(l.Exprs[i]) : null;
                            if (cls is not null && DecorSuffix.TryGetValue(cls, out var dsuffix) && v is not null
                                && _parentOf.TryGetValue(v, out var pv) && _named.Contains(pv) && pv.Name != "_")
                            {
                                string pb = Nm.StripDigits(pv.Name);
                                if (pb.Length > 0 && !GenericHints.Contains(pb)) h = Suffixed(pb, dsuffix);
                            }
                            if (i < l.Exprs.Count && l.Exprs.Count == l.Names.Count && v is not null
                                && _labels.TryGetValue(v, out var label) && InstanceClass(l.Exprs[i]) is string gs
                                && GuiSuffix.TryGetValue(gs, out var gsuffix))
                                h = Suffixed(label, gsuffix);
                            if (h is "section" or "groupbox" or "box" or "group" or "category" && v is not null
                                && _titles.TryGetValue(v, out var title))
                                h = (title + char.ToUpperInvariant(h[0]) + h[1..]).Length > 40
                                    ? (title + char.ToUpperInvariant(h[0]) + h[1..])[..40]
                                    : title + char.ToUpperInvariant(h[0]) + h[1..];
                            bool isf = i < l.Exprs.Count && l.Exprs[i] is Function && l.Exprs.Count == l.Names.Count;
                            if (isf) h = (v is not null ? _usage.FuncHint(v, (Function)l.Exprs[i]) : null) ?? h;
                            NameVar(v, h, !isf);
                        }
                        break;
                    }
                    case LocalFunction lf:
                    {
                        var v = lf.Vars.Count > 0 ? lf.Vars[0] : null;
                        string? h = v is not null && _creators.Contains(v) ? "create" : null;
                        if (v is not null) h = h ?? _usage.FuncHint(v, lf.Func) ?? "fn";
                        NameVar(v, h, false);
                        Func(lf.Func, depth);
                        continue;
                    }
                    case NumFor nf:
                        NameVar(nf.Vars.Count > 0 ? nf.Vars[0] : null, depth == 0 ? "i" : depth == 1 ? "j" : "k");
                        break;
                    case GenFor gf:
                    {
                        string? kind = null;
                        if (gf.Exprs.Count > 0 && gf.Exprs[0] is Call gc && gc.Func is Name gfn) kind = gfn.Text;
                        string? item = gf.Exprs.Count > 0 && gf.Exprs[0] is Call gcc && gcc.Args.Count > 0
                            ? ItemHint(gcc.Args[0]) : null;
                        if (gf.Vars.Count >= 1)
                        {
                            if (!_read.Contains(gf.Vars[0]) && gf.Vars.Count > 1)
                            {
                                gf.Vars[0].Name = "_";
                                _named.Add(gf.Vars[0]);
                            }
                            else
                                NameVar(gf.Vars[0], kind == "ipairs" ? "i" : gf.Vars.Count > 1 ? "k" : item ?? "v");
                        }
                        if (gf.Vars.Count >= 2) NameVar(gf.Vars[1], item ?? "v");
                        for (int i = 2; i < gf.Vars.Count; i++) NameVar(gf.Vars[i], "x");
                        break;
                    }
                }
                foreach (var e in Nm.StatExprs(st)) foreach (var f in Nm.FuncsInExpr(e)) Func(f, depth);
                int nd = st is NumFor or GenFor or While or Repeat ? depth + 1 : depth;
                foreach (var b in Nm.SubBlocks(st)) Block(b, nd);
            }
        }

        private void Func(Function f, int depth)
        {
            List<string>? hints;
            if (!_paramHints.TryGetValue(f, out hints)) _usage.UiParam.TryGetValue(f, out hints);
            for (int k = 0; k < f.PVars.Count; k++)
            {
                var pv = f.PVars[k];
                if (pv is null) continue;
                if (hints is not null && k < hints.Count) NameVar(pv, hints[k]);
                else
                {
                    string? u = _usage.VarHint(pv);
                    NameVar(pv, u ?? (f.PVars.Count > 1 ? "arg" + (k + 1).ToString(CultureInfo.InvariantCulture) : "arg"));
                }
            }
            Block(f.Body, 0);
        }

        private void RolePass(List<Stat> stats)
        {
            var inits = new Dictionary<Var, List<Expr>>();
            var funcs = new Dictionary<Var, Function>();
            var parameters = new HashSet<Var>();
            foreach (var st in AllStats(stats))
            {
                if (st is Local l && l.Exprs.Count == l.Names.Count)
                    for (int i = 0; i < l.Names.Count; i++)
                    {
                        var v = VarAt(l, i);
                        if (v is null) continue;
                        if (!inits.TryGetValue(v, out var d)) inits[v] = d = new List<Expr>();
                        d.Add(l.Exprs[i]);
                    }
                else if (st is LocalFunction lf && lf.Vars.Count > 0) funcs[lf.Vars[0]] = lf.Func;
            }
            foreach (var e in Nm.Nodes(stats))
                if (e is Function f) foreach (var v in f.PVars) parameters.Add(v);
            foreach (var v in _keep.ToList())
            {
                if (v is null || !Roles.IsGeneric(v.Name)) continue;
                string? name;
                if (funcs.TryGetValue(v, out var fn)) name = Roles.FuncRole(fn);
                else if (parameters.Contains(v)) name = Roles.ParamRole(v, _usage);
                else
                {
                    var vals = new List<Expr>();
                    if (inits.TryGetValue(v, out var iv)) vals.AddRange(iv);
                    if (_usage.Writes.TryGetValue(v, out var wv)) vals.AddRange(wv);
                    var fvals = vals.OfType<Function>().ToList();
                    int nonNil = vals.Count(x => x is not Nil);
                    name = fvals.Count > 0 && fvals.Count == nonNil ? Roles.FuncRole(fvals[0]) : Roles.VarRole(v, _usage, inits);
                }
                if (name is not null) v.Name = Fresh(name, v);
            }
        }

        private void CallSitePass(List<Stat> stats)
        {
            var funcs = new Dictionary<object, Function>();
            foreach (var st in AllStats(stats))
            {
                if (st is LocalFunction lf && lf.Vars.Count > 0) funcs[lf.Vars[0]] = lf.Func;
                else if (st is Local l && l.Names.Count == l.Exprs.Count)
                {
                    for (int i = 0; i < l.Names.Count; i++)
                        if (l.Exprs[i] is Function f && VarAt(l, i) is Var v) funcs[v] = f;
                }
                else if (st is Assign a && a.Targets.Count == 1 && a.Exprs.Count == 1
                    && a.Targets[0] is Name tn && tn.Var is null && a.Exprs[0] is Function af)
                {
                    object key = "G:" + tn.Text;
                    if (!funcs.ContainsKey(key)) funcs[key] = af;
                }
            }
            var calls = new Dictionary<object, List<Call>>();
            foreach (var e in Nm.Nodes(stats))
                if (e is Call c && c.Func is Name fn)
                {
                    object key = fn.Var is not null ? fn.Var : "G:" + fn.Text;
                    if (funcs.ContainsKey(key))
                    {
                        if (!calls.TryGetValue(key, out var lst)) calls[key] = lst = new List<Call>();
                        lst.Add(c);
                    }
                }
            foreach (var kv in funcs)
            {
                var sites = calls.TryGetValue(kv.Key, out var s) ? s : new List<Call>();
                if (sites.Count == 0) continue;
                for (int i = 0; i < kv.Value.PVars.Count; i++)
                {
                    var p = kv.Value.PVars[i];
                    if (p is null || !IsCallGeneric(p.Name)) continue;
                    var cands = new List<string>();
                    foreach (var site in sites)
                        if (i < site.Args.Count && ArgHint(site.Args[i]) is string h) cands.Add(h);
                    if (cands.Count == 0) continue;
                    var uniq = new List<string>();
                    foreach (var c in cands) if (!uniq.Contains(c)) uniq.Add(c);
                    string best = uniq.OrderByDescending(c => cands.Count(x => x == c)).First();
                    if (cands.Count(x => x == best) * 2 >= sites.Count) p.Name = Fresh(best, p);
                }
            }
            foreach (var kv in calls)
            {
                var f = funcs[kv.Key];
                foreach (var c in kv.Value)
                    for (int i = 0; i < c.Args.Count && i < f.PVars.Count; i++)
                    {
                        var a = c.Args[i];
                        if (a is Name an && an.Var is not null && IsCallGeneric(an.Var.Name)
                            && an.Var.Kind != "param" && f.PVars[i] is not null && !IsCallGeneric(f.PVars[i].Name))
                            an.Var.Name = Fresh(Nm.StripDigits(f.PVars[i].Name), an.Var);
                    }
            }
        }

        private string? ArgHint(Expr a)
        {
            switch (a)
            {
                case Name n when n.Var is not null:
                {
                    string b = Nm.StripDigits(n.Var.Name);
                    return b.Length == 0 || GenericHints.Contains(b) || b == "_" ? null : b;
                }
                case Table: return "options";
                case Function: return "callback";
                case TrueE:
                case FalseE: return "enabled";
                case LStr: return "text";
                case Number: return "value";
            }
            string? h = Hint(a);
            return h is not null && GenericHints.Contains(h) ? null : h;
        }

        private string? WritesHint(Var? v)
        {
            if (v is null || !_usage.Writes.TryGetValue(v, out var ws)) return null;
            var hs = new HashSet<string>();
            foreach (var w in ws)
            {
                if (w is Nil) continue;
                string? h = Hint(w);
                if (h is null || GenericHints.Contains(h)) return null;
                hs.Add(h);
            }
            return hs.Count == 1 ? hs.First() : null;
        }

        private string? ItemHint(Expr e)
        {
            switch (e)
            {
                case Method m:
                {
                    string n = m.Name;
                    if (n is "GetChildren" or "GetDescendants") return n == "GetChildren" ? "child" : "descendant";
                    if (n.StartsWith("Get", StringComparison.Ordinal) && n.EndsWith('s') && n.Length > 4)
                    {
                        string basename = n[3..^1];
                        foreach (var pre in new[] { "Playing", "Connected", "Touching" })
                            if (basename.StartsWith(pre, StringComparison.Ordinal) && basename.Length > pre.Length)
                                basename = basename[pre.Length..];
                        if (basename.EndsWith("ie", StringComparison.Ordinal)) basename = basename[..^2] + "y";
                        return Nm.LowerFirst(basename);
                    }
                    break;
                }
                case Index ix when ix.Key is LStr k:
                {
                    string n = Nm.Ident(k.Value) ?? "";
                    if (n.Length > 3 && n.EndsWith('s')) return Nm.LowerFirst(n[..^1]);
                    break;
                }
                case Name n2 when n2.Var is not null && _named.Contains(n2.Var):
                {
                    string b = Nm.StripDigits(n2.Var.Name);
                    if (b.EndsWith("ies", StringComparison.Ordinal) && b.Length > 4) return b[..^3] + "y";
                    if (b.EndsWith('s') && b.Length > 3 && !b.EndsWith("ss", StringComparison.Ordinal)) return b[..^1];
                    if (b is "list" or "tbl" or "items" or "arr") return "item";
                    break;
                }
            }
            return null;
        }

        private void Rescope(List<Stat> stats)
        {
            var owner = new Dictionary<Var, Function?>();
            var parent = new Dictionary<Function, Function?>();
            var order = new List<Var>();
            void Decl(Var? v, Function? f)
            {
                if (v is not null && !owner.ContainsKey(v)) { owner[v] = f; order.Add(v); }
            }
            void WalkBlock(List<Stat> lst, Function? f)
            {
                foreach (var st in lst)
                {
                    switch (st)
                    {
                        case LocalFunction lf:
                            Decl(lf.Vars.Count > 0 ? lf.Vars[0] : null, f);
                            WalkFunc(lf.Func, f);
                            continue;
                        case Local l: foreach (var v in l.Vars) Decl(v, f); break;
                        case NumFor nf: foreach (var v in nf.Vars) Decl(v, f); break;
                        case GenFor gf: foreach (var v in gf.Vars) Decl(v, f); break;
                    }
                    foreach (var e in Nm.StatExprs(st)) foreach (var fn in Nm.FuncsInExpr(e)) WalkFunc(fn, f);
                    foreach (var b in Nm.SubBlocks(st)) WalkBlock(b, f);
                }
            }
            void WalkFunc(Function fn, Function? f)
            {
                parent[fn] = f;
                foreach (var v in fn.PVars) Decl(v, fn);
                WalkBlock(fn.Body, fn);
            }
            WalkBlock(stats, null);
            var reserved = new HashSet<string>(_globals);
            foreach (var e in Nm.Nodes(stats))
                if (e is Name n && n.Var is not null && !owner.ContainsKey(n.Var)) reserved.Add(n.Var.Name);
            var refin = new Dictionary<Var, HashSet<Function?>>();
            void RefsBlock(List<Stat> lst, Function? f)
            {
                foreach (var st in lst)
                {
                    if (st is LocalFunction lf) { RefsFunc(lf.Func, f); continue; }
                    foreach (var e in Nm.StatExprs(st)) RefsExpr(e, f);
                    if (st is Assign a) foreach (var tg in a.Targets) RefsExpr(tg, f);
                    else if (st is CompoundAssign ca) RefsExpr(ca.Target, f);
                    foreach (var b in Nm.SubBlocks(st)) RefsBlock(b, f);
                }
            }
            void RefsExpr(Expr e, Function? f)
            {
                var stack = new Stack<Expr>();
                stack.Push(e);
                while (stack.Count > 0)
                {
                    var x = stack.Pop();
                    if (x is Function fn) { RefsFunc(fn, f); continue; }
                    if (x is Name n && n.Var is not null)
                    {
                        if (!refin.TryGetValue(n.Var, out var s)) refin[n.Var] = s = new HashSet<Function?>();
                        s.Add(f);
                    }
                    foreach (var k in Nm.ChildrenExpr(x)) stack.Push(k);
                }
            }
            void RefsFunc(Function fn, Function? f) => RefsBlock(fn.Body, fn);
            RefsBlock(stats, null);

            bool Within(Function? g, Function? top)
            {
                while (true)
                {
                    if (ReferenceEquals(g, top)) return true;
                    if (g is null) return false;
                    parent.TryGetValue(g, out g);
                }
            }
            bool RelatedConflict(Var v, Var w)
            {
                owner.TryGetValue(v, out var fv);
                owner.TryGetValue(w, out var fw);
                if (ReferenceEquals(fv, fw)) return true;
                if (Within(fw, fv))
                {
                    if (!refin.TryGetValue(v, out var rv)) return false;
                    return rv.Any(g => Within(g, fw));
                }
                if (Within(fv, fw))
                {
                    if (!refin.TryGetValue(w, out var rw)) return false;
                    return rw.Any(g => Within(g, fv));
                }
                return false;
            }
            var named = new Dictionary<string, List<Var>>();
            bool Free(string n, Var v)
            {
                if (reserved.Contains(n)) return false;
                return !named.TryGetValue(n, out var lst) || !lst.Any(w => RelatedConflict(v, w));
            }
            foreach (var v in order)
                if (!_baseOf.ContainsKey(v) || v.Name == "_")
                {
                    if (v.Name != "_")
                    {
                        if (!named.TryGetValue(v.Name, out var lst)) named[v.Name] = lst = new List<Var>();
                        lst.Add(v);
                    }
                }
            foreach (var v in order)
            {
                if (!_baseOf.ContainsKey(v) || v.Name == "_") continue;
                string basename = _baseOf[v];
                string? n = null;
                foreach (var cand in new[] { basename }.Concat(_alts.TryGetValue(v, out var a) ? a : new List<string>()))
                    if (Free(cand, v)) { n = cand; break; }
                int k = 1;
                while (n is null || !Free(n, v))
                {
                    k++;
                    n = basename + k.ToString(CultureInfo.InvariantCulture);
                }
                v.Name = n;
                if (!named.TryGetValue(n, out var lst2)) named[n] = lst2 = new List<Var>();
                lst2.Add(v);
            }
        }
    }

    private static List<Var> Declared(Stat st)
    {
        switch (st)
        {
            case Local l: return l.Vars;
            case LocalFunction lf: return lf.Vars;
            default: return new List<Var>();
        }
    }

    private static HashSet<Var> Occurrences(Stat st, Dictionary<Stat, HashSet<Var>> cache)
    {
        if (cache.TryGetValue(st, out var r)) return r;
        r = new HashSet<Var>();
        foreach (var e in Nm.Nodes(new[] { st }))
            if (e is Name n && n.Var is not null) r.Add(n.Var);
        foreach (var v in Declared(st)) r.Add(v);
        cache[st] = r;
        return r;
    }

    private static void LimitLocals(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            foreach (var b in Nm.SubBlocks(st)) LimitLocals(b);
            foreach (var e in Nm.StatExprs(st)) foreach (var f in Nm.FuncsInExpr(e)) LimitLocals(f.Body);
            if (st is LocalFunction lf) LimitLocals(lf.Func.Body);
        }
        int total = stats.Sum(st => Declared(st).Count);
        if (total <= LocalLimit) return;
        var cache = new Dictionary<Stat, HashSet<Var>>();
        var lastUse = new Dictionary<Var, int>();
        for (int i = 0; i < stats.Count; i++)
            foreach (var v in Occurrences(stats[i], cache)) lastUse[v] = i;
        var outp = new List<Stat>();
        const int chunkSize = 30;
        int idx = 0;
        while (idx < stats.Count)
        {
            int j = Math.Min(stats.Count, idx + chunkSize);
            var seg = stats.GetRange(idx, j - idx);
            var escaping = new List<Var>();
            foreach (var st in seg)
                foreach (var v in Declared(st))
                    if (lastUse.TryGetValue(v, out int lu) && lu >= j) escaping.Add(v);
            if (!seg.Any(DeclaredStatPresent) || seg.Any(st => st is Return or Break or Continue))
            {
                outp.AddRange(seg);
                idx = j;
                continue;
            }
            var esc = new HashSet<Var>(escaping);
            var inner = new List<Stat>();
            foreach (var st in seg)
            {
                if (st is Local l && l.Vars.Any(esc.Contains))
                {
                    if (l.Exprs.Count > 0)
                    {
                        var targets = new List<Expr>();
                        for (int k = 0; k < l.Names.Count; k++) targets.Add(new Name(l.Names[k], VarAt(l, k)));
                        inner.Add(new Assign(targets, l.Exprs));
                    }
                    foreach (var v in l.Vars) esc.Add(v);
                    continue;
                }
                if (st is LocalFunction lf && lf.Vars.Count > 0 && esc.Contains(lf.Vars[0]))
                {
                    inner.Add(new Assign(new List<Expr> { new Name(lf.Name, lf.Vars[0]) }, new List<Expr> { lf.Func }));
                    continue;
                }
                inner.Add(st);
            }
            var hoisted = new List<Var>();
            var seen = new HashSet<Var>();
            foreach (var st in seg)
                foreach (var v in Declared(st))
                    if (esc.Contains(v) && seen.Add(v)) hoisted.Add(v);
            if (hoisted.Count > 0)
                outp.Add(new Local(hoisted.Select(v => v.Name).ToList(), new List<Expr>(), new List<string?>(), hoisted));
            outp.Add(new Do(inner));
            idx = j;
        }
        stats.Clear();
        stats.AddRange(outp);
    }

    private static bool DeclaredStatPresent(Stat st) => Declared(st).Count > 0;
}
