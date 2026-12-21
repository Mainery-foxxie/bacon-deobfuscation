using MoonVeil.Core.Ast;
using LStr = MoonVeil.Core.Ast.String;

namespace MoonVeil.Core.Naming;

internal sealed class Usage
{
    private static readonly HashSet<string> PlayerKeys = new()
    {
        "Character", "UserId", "DisplayName", "Team", "Backpack", "PlayerGui", "AccountAge",
        "CharacterAdded", "MembershipType", "leaderstats"
    };
    private static readonly HashSet<string> CharacterKeys = new()
    {
        "Humanoid", "HumanoidRootPart", "Head", "PrimaryPart", "Torso", "UpperTorso"
    };
    private static readonly HashSet<string> HumanoidKeys = new()
    {
        "Health", "MaxHealth", "WalkSpeed", "JumpPower", "MoveDirection", "Died", "HipHeight",
        "RootPart", "FloorMaterial", "Sit", "PlatformStand"
    };
    private static readonly HashSet<string> HumanoidMethods = new()
    {
        "MoveTo", "ChangeState", "LoadAnimation", "TakeDamage", "EquipTool", "UnequipTools", "GetState"
    };
    private static readonly HashSet<string> InputKeys = new() { "KeyCode", "UserInputType", "UserInputState" };
    private static readonly HashSet<string> TextMethods = new()
    {
        "lower", "upper", "sub", "find", "match", "gmatch", "gsub", "split", "len", "format", "rep", "byte"
    };
    private static readonly HashSet<string> GuiKeys = new()
    {
        "BackgroundColor3", "TextColor3", "Text", "TextSize", "BackgroundTransparency", "TextTransparency",
        "ImageColor3", "AbsolutePosition", "AbsoluteSize"
    };
    private static readonly HashSet<string> PartKeys = new()
    {
        "CFrame", "Anchored", "CanCollide", "Velocity", "AssemblyLinearVelocity", "Material", "Orientation"
    };
    private static readonly HashSet<string> InstanceMethods = new()
    {
        "IsA", "Destroy", "GetChildren", "GetDescendants", "FindFirstChild", "Clone", "WaitForChild",
        "FindFirstChildOfClass", "FindFirstChildWhichIsA", "GetAttribute", "SetAttribute"
    };
    private static readonly (string Key, string Hint)[] UiParamHints =
    {
        ("Toggle", "enabled"), ("Slider", "value"), ("Dropdown", "option"), ("Input", "text"),
        ("Textbox", "text"), ("TextBox", "text"), ("Keybind", "key"), ("Bind", "key"),
        ("ColorPicker", "color"), ("Colorpicker", "color")
    };
    private static readonly HashSet<string> SinkSkip = new()
    {
        "Parent", "Value", "Callback", "Default", "Text", "Title", "Options", "Values", "Min", "Max",
        "Minimum", "Maximum", "Description", "Desc", "Content", "Flag", "Increment", "Rounding", "Suffix",
        "CurrentValue", "CurrentOption", "Placeholder", "PlaceholderText", "Duration", "Time", "Side"
    };
    private static readonly Dictionary<string, string[]> CallSinks = new()
    {
        ["writefile"] = new[] { "fileName", "fileContent" },
        ["readfile"] = new[] { "fileName" },
        ["isfile"] = new[] { "fileName" },
        ["delfile"] = new[] { "fileName" },
        ["appendfile"] = new[] { "fileName", "fileContent" },
        ["loadfile"] = new[] { "fileName" },
        ["makefolder"] = new[] { "folderName" },
        ["isfolder"] = new[] { "folderName" },
        ["delfolder"] = new[] { "folderName" },
        ["listfiles"] = new[] { "folderName" },
        ["setclipboard"] = new[] { "clipboardText" },
        ["toclipboard"] = new[] { "clipboardText" },
        ["queue_on_teleport"] = new[] { "teleportScript" },
        ["queueonteleport"] = new[] { "teleportScript" },
        ["getcustomasset"] = new[] { "assetPath" },
        ["wait"] = new[] { "delay" }
    };
    private static readonly Dictionary<(string, string), string[]> DottedSinks = new()
    {
        [("task", "wait")] = new[] { "delay" },
        [("task", "delay")] = new[] { "delay" }
    };
    private static readonly Dictionary<string, string[]> MethodSinks = new()
    {
        ["HttpGet"] = new[] { "url" },
        ["HttpGetAsync"] = new[] { "url" },
        ["Kick"] = new[] { "kickMessage" },
        ["JSONEncode"] = new[] { "payload" },
        ["Teleport"] = new[] { "placeId" },
        ["TeleportToPlaceInstance"] = new[] { "placeId", "jobId" },
        ["SetAttribute"] = new[] { "attributeName", "attributeValue" },
        ["GetAttribute"] = new[] { "attributeName" }
    };

    public readonly Dictionary<Var, Dictionary<string, int>> Feat = new();
    public readonly Dictionary<Var, List<Expr>> Writes = new();
    public readonly Dictionary<Var, string> Conn = new();
    public readonly Dictionary<Var, string> UiVar = new();
    public readonly Dictionary<Function, List<string>> UiParam = new();
    public readonly Dictionary<Var, string> UiFunc = new();
    private readonly Dictionary<Var, Dictionary<string, int>> _sinks = new();
    private readonly Dictionary<(Var, string), int> _sinkOrder = new();
    private readonly Func<Expr, string?> _nameOf;

    public Usage(List<Stat> stats, Func<Expr, string?> nameOf)
    {
        _nameOf = nameOf;
        Block(stats);
    }

    private void AddFeat(Var v, string key)
    {
        if (!Feat.TryGetValue(v, out var f))
            Feat[v] = f = new Dictionary<string, int>();
        f[key] = f.TryGetValue(key, out int n) ? n + 1 : 1;
    }

    private void Block(List<Stat> stats)
    {
        foreach (var st in stats)
        {
            switch (st)
            {
                case Assign a:
                {
                    int n = Math.Min(a.Targets.Count, a.Exprs.Count);
                    for (int i = 0; i < n; i++)
                    {
                        var tg = a.Targets[i];
                        var ex = a.Exprs[i];
                        if (tg is Name tn && tn.Var is not null)
                        {
                            if (!Writes.TryGetValue(tn.Var, out var ws)) Writes[tn.Var] = ws = new List<Expr>();
                            ws.Add(ex);
                        }
                        var sv = SinkVar(ex);
                        if (sv is not null && tg is Index ix && ix.Key is LStr k) Sink(sv, k.Value);
                    }
                    foreach (var tg in a.Targets) if (tg is not Name) ExprVisit(tg, null);
                    foreach (var ex in a.Exprs) ExprVisit(ex, null);
                    break;
                }
                case CompoundAssign ca:
                    if (ca.Target is Name cn && cn.Var is not null && ca.Op is "+" or "-") AddFeat(cn.Var, "counter");
                    ExprVisit(ca.Target, null);
                    ExprVisit(ca.Expr, null);
                    break;
                case GenFor gf:
                    foreach (var ex in gf.Exprs)
                    {
                        if (ex is Call c && c.Args.Count > 0 && c.Args[0] is Name an && an.Var is not null)
                            AddFeat(an.Var, "iterated");
                        ExprVisit(ex, null);
                    }
                    break;
                case LocalFunction lf:
                    Block(lf.Func.Body);
                    break;
                default:
                    foreach (var ex in Nm.StatExprs(st)) ExprVisit(ex, null);
                    break;
            }
            foreach (var b in Nm.SubBlocks(st)) Block(b);
        }
    }

    private void ExprVisit(Expr e, Expr? parent)
    {
        switch (e)
        {
            case Name n:
                if (n.Var is not null) Use(n.Var, parent, n);
                return;
            case Function f:
                Block(f.Body);
                return;
        }
        if (e is Method m0 && m0.Name is ("Connect" or "Once" or "ConnectParallel") && m0.Args.Count > 0)
        {
            if (m0.Args[0] is Name an && an.Var is not null && m0.Obj is Index oi && oi.Key is LStr ok)
                Conn[an.Var] = ok.Value;
        }
        if (e is Method m1 && m1.Args.Count > 0 && m1.Args[0] is Table tb1) UiTable(m1.Name, tb1);
        if (e is Call c1 && c1.Func is Index ci && ci.Key is LStr ck && c1.Args.Count > 0
            && c1.Args[^1] is Table tb2) UiTable(ck.Value, tb2);
        if (e is Table t)
        {
            foreach (var f in t.Fields)
            {
                var sv = f.Kind is "name" or "named" or "expr" && f.Key is LStr ? SinkVar((Expr)f.Value) : null;
                if (sv is not null && f.Key is LStr fk) Sink(sv, fk.Value);
            }
        }
        if (e is Call c2 && c2.Args.Count > 0)
        {
            string[]? names = null;
            if (c2.Func is Name fn && fn.Var is null) CallSinks.TryGetValue(fn.Text, out names);
            else if (c2.Func is Index fi && fi.Obj is Name fo && fo.Var is null && fi.Key is LStr fkey)
                DottedSinks.TryGetValue((fo.Text, fkey.Value), out names);
            if (names is not null)
                for (int i = 0; i < names.Length && i < c2.Args.Count; i++)
                    if (c2.Args[i] is Name an && an.Var is not null) Sink(an.Var, names[i], true);
        }
        if (e is Method m2 && m2.Args.Count > 0 && MethodSinks.TryGetValue(m2.Name, out var mn))
            for (int i = 0; i < mn.Length && i < m2.Args.Count; i++)
                if (m2.Args[i] is Name an && an.Var is not null) Sink(an.Var, mn[i], true);
        if (e is BinOp b1 && b1.Op is "<" or "<=" or ">" or ">=")
        {
            foreach (var (x, y) in new[] { (b1.Left, b1.Right), (b1.Right, b1.Left) })
                if (x is Name xn && xn.Var is not null && y is Index yi && yi.Key is LStr yk && yk.Value == "Magnitude")
                    Sink(xn.Var, "range", true);
        }
        if (e is BinOp b2 && b2.Op is "==" or "~=")
        {
            foreach (var (x, y) in new[] { (b2.Left, b2.Right), (b2.Right, b2.Left) })
                if (x is Name xn && xn.Var is not null && _nameOf(y) == "LocalPlayer") AddFeat(xn.Var, "player");
        }
        foreach (var c in Nm.ChildrenExpr(e)) ExprVisit(c, e);
    }

    private void Use(Var v, Expr? parent, Node node)
    {
        Dictionary<string, int> f;
        if (!Feat.TryGetValue(v, out f!)) Feat[v] = f = new Dictionary<string, int>();
        void Bump(string k) => f[k] = f.TryGetValue(k, out int n) ? n + 1 : 1;
        if (parent is Index ix)
        {
            if (ReferenceEquals(ix.Obj, node) && ix.Key is not LStr) Bump("dynkey");
            if (ReferenceEquals(ix.Key, node)) Bump("asindex");
        }
        if (parent is UnOp u && u.Op == "#") Bump("len");
        if (parent is Call c && c.Args.Count > 0 && ReferenceEquals(c.Args[0], node)
            && c.Func is Index cf && cf.Obj is Name co && co.Text == "Instance"
            && cf.Key is LStr ckey && ckey.Value == "new") Bump("instclass");
        if (parent is Call c3 && c3.Args.Count > 0 && ReferenceEquals(c3.Args[0], node)
            && c3.Func is Index cf3 && cf3.Obj is Name co3 && co3.Text == "table"
            && cf3.Key is LStr ckey3 && ckey3.Value is "insert" or "remove" or "sort") Bump("insert");
        if (parent is BinOp b && b.Op is "==" or "~=" && (b.Left is LStr || b.Right is LStr)) Bump("strcmp");
        if (parent is Method m && ReferenceEquals(m.Obj, node) && TextMethods.Contains(m.Name)) Bump("strmethod");
        if (parent is Index pi && ReferenceEquals(pi.Obj, node) && pi.Key is LStr pk) Bump("key:" + pk.Value);
        else if (parent is Method pm && ReferenceEquals(pm.Obj, node)) Bump("method:" + pm.Name);
        else if (parent is Call pc && ReferenceEquals(pc.Func, node)) Bump("called");
        else if (parent is BinOp pb)
        {
            if (pb.Op == "..") Bump("concat");
            else if (pb.Op is "+" or "-" or "*" or "/" or "%" or "^" or "//" or "<" or ">" or "<=" or ">=") Bump("arith");
        }
    }

    private static Var? SinkVar(Expr e)
    {
        for (int i = 0; i < 4; i++)
        {
            switch (e)
            {
                case Name n: return n.Var;
                case Paren p: e = p.Expr; break;
                case Call c when c.Func is Name fn && fn.Var is null && fn.Text is "tostring" or "tonumber" && c.Args.Count == 1:
                    e = c.Args[0]; break;
                case BinOp b when b.Op == "or": e = b.Left; break;
                default: return null;
            }
        }
        return null;
    }

    private static string? SinkIdent(string k)
    {
        string s = Nm.StripNonIdent(k);
        if (s.Length == 0 || Nm.IsDi(s[0])) return null;
        return Nm.LowerIdent(s);
    }

    private void Sink(Var v, string key, bool raw = false)
    {
        if (!raw)
        {
            if (SinkSkip.Contains(key)) return;
            var ident = SinkIdent(key);
            if (ident is null) return;
            key = ident;
        }
        if (!_sinks.TryGetValue(v, out var c)) _sinks[v] = c = new Dictionary<string, int>();
        c[key] = c.TryGetValue(key, out int n) ? n + 1 : 1;
        var pair = (v, key);
        if (!_sinkOrder.ContainsKey(pair)) _sinkOrder[pair] = _sinkOrder.Count;
    }

    public string? SinkHint(Var v)
    {
        if (!_sinks.TryGetValue(v, out var c) || c.Count == 0) return null;
        string best = "";
        int bn = -1;
        int bo = 0;
        foreach (var kv in c)
        {
            int ord = _sinkOrder[(v, kv.Key)];
            if (kv.Value > bn || kv.Value == bn && -ord > bo)
            {
                best = kv.Key; bn = kv.Value; bo = -ord;
            }
        }
        return best;
    }

    private void UiTable(string method, Table tb)
    {
        string? title = null;
        Expr? cb = null;
        foreach (var f in tb.Fields)
        {
            if (f.Kind is "name" or "named" or "expr" && f.Key is LStr fk)
            {
                string kn = fk.Value;
                if (kn is "Title" or "Name" or "Text" && title is null && f.Value is LStr fv)
                    title = Nm.Camel(fv.Value);
                if (kn == "Callback") cb = (Expr)f.Value;
            }
        }
        if (title is null || cb is null) return;
        string? ph = null;
        foreach (var (key, hint) in UiParamHints)
            if (method.Contains(key, StringComparison.Ordinal)) { ph = hint; break; }
        if (cb is Function cf)
        {
            if (cf.Params.Count > 0 && ph is not null) UiParam[cf] = new List<string> { ph };
            if (cf.Params.Count > 0)
            {
                Var? p = cf.PVars.Count > 0 ? cf.PVars[0] : null;
                foreach (var st in cf.Body)
                    if (st is Assign a && a.Targets.Count == 1 && a.Targets[0] is Name tn && tn.Var is not null
                        && a.Exprs.Count == 1 && OnlyParam(a.Exprs[0], p))
                        if (!UiVar.ContainsKey(tn.Var)) UiVar[tn.Var] = title;
            }
        }
        else if (cb is Name cn && cn.Var is not null)
            UiFunc[cn.Var] = title;
    }

    private static bool OnlyParam(Expr e, Var? p)
    {
        var r = new Return(new List<Expr> { e });
        bool seen = false;
        foreach (var x in Nm.Nodes(new List<Stat> { r }))
        {
            if (x is Function) return false;
            if (x is Name n && n.Var is not null)
            {
                if (!ReferenceEquals(n.Var, p)) return false;
                seen = true;
            }
        }
        return seen;
    }

    public string? VarHint(Var v)
    {
        if (UiVar.TryGetValue(v, out var ui)) return ui;
        Feat.TryGetValue(v, out var f);
        f ??= new Dictionary<string, int>();
        var keys = new HashSet<string>();
        var methods = new HashSet<string>();
        foreach (var kv in f)
        {
            if (kv.Key.StartsWith("key:", StringComparison.Ordinal)) keys.Add(kv.Key[4..]);
            if (kv.Key.StartsWith("method:", StringComparison.Ordinal)) methods.Add(kv.Key[7..]);
        }
        if (f.ContainsKey("instclass")) return "className";
        if (f.ContainsKey("player") || keys.Overlaps(PlayerKeys) || methods.Contains("Kick")) return "player";
        if (keys.Overlaps(HumanoidKeys) || methods.Overlaps(HumanoidMethods)) return "humanoid";
        if (keys.Overlaps(CharacterKeys)) return "character";
        if (keys.Overlaps(InputKeys)) return "input";
        var sh = SinkHint(v);
        if (sh is not null) return sh;
        if (methods.Overlaps(TextMethods) && !methods.Overlaps(InstanceMethods)) return "text";
        if (keys.Overlaps(GuiKeys)) return "gui";
        if (keys.Overlaps(PartKeys)) return "part";
        if (methods.Overlaps(InstanceMethods) || keys.Contains("Parent")) return "instance";
        if (f.ContainsKey("called") && keys.Count == 0 && methods.Count == 0 && v.Kind != "func" && !IsFunction(v))
            return "callback";
        if (f.ContainsKey("iterated")) return "list";
        Writes.TryGetValue(v, out var ws);
        ws ??= new List<Expr>();
        if (ws.Count > 0 && ws.All(x => x is TrueE)) return "found";
        if (ws.Count > 0 && ws.All(x => x is TrueE or FalseE || x is UnOp u && u.Op == "not")) return "enabled";
        if (f.ContainsKey("counter")) return "count";
        if (ws.Count > 0 && ws.All(x => x is BinOp b && b.Op is "+" or "-" && b.Left is Name ln && ReferenceEquals(ln.Var, v)))
            return "count";
        return null;
    }

    public bool IsFunction(Var v)
    {
        if (!Writes.TryGetValue(v, out var ws) || ws.Count == 0) return false;
        return ws.All(x => x is Function);
    }

    public string? FuncHint(Var v, Function f)
    {
        if (Conn.TryGetValue(v, out var conn)) return "on" + conn;
        if (UiFunc.TryGetValue(v, out var uin)) return "on" + char.ToUpperInvariant(uin[0]) + uin[1..];
        if (f.Body.Count > 0 && f.Body[^1] is Return ret && ret.Exprs.Count == 1)
        {
            var r = ret.Exprs[0];
            if (r is Name rn && rn.Var is not null)
            {
                foreach (var st in f.Body)
                {
                    if (st is Local l && l.Vars.Count == 1 && l.Vars[0] == rn.Var && l.Exprs.Count > 0)
                    {
                        var ex = l.Exprs[0];
                        if (ex is Call c && c.Func is Index ci && ci.Obj is Name co
                            && co.Text is "Instance" or "Drawing" && c.Args.Count > 0 && c.Args[0] is LStr arg)
                        {
                            string cls = Nm.StripNonIdent(arg.Value);
                            if (cls.Length > 0) return "create" + cls;
                        }
                    }
                }
            }
            if (r is Index ri && ri.Key is LStr rk)
            {
                string k = Nm.StripNonIdent(rk.Value);
                if (k.Length > 0) return "get" + char.ToUpperInvariant(k[0]) + k[1..];
            }
        }
        foreach (var st in f.Body)
            if (st is CallStat cs && cs.Call.Func is Method cm && cm.Name is "FireServer" or "InvokeServer"
                && cm.Obj is Index oi && oi.Key is LStr ok)
            {
                string k = Nm.StripNonIdent(ok.Value);
                if (k.Length > 0) return "fire" + char.ToUpperInvariant(k[0]) + k[1..];
            }
        return ActionHint(f);
    }

    private static List<Expr> DirectNodes(List<Stat> stats)
    {
        var outp = new List<Expr>();
        var stack = new Stack<object>();
        stack.Push(stats);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (x is List<Stat> lst)
            {
                foreach (var st in lst)
                {
                    foreach (var b in Nm.SubBlocks(st)) stack.Push(b);
                    foreach (var e in Nm.StatExprs(st)) stack.Push(e);
                }
                continue;
            }
            var e2 = (Expr)x;
            outp.Add(e2);
            if (e2 is Function) continue;
            foreach (var c in Nm.ChildrenExpr(e2)) stack.Push(c);
        }
        return outp;
    }

    private static string? ActionHint(Function f)
    {
        var nodes = DirectNodes(f.Body);
        var all = Nm.Nodes(f.Body).ToList();
        var methods = new HashSet<string>();
        var keys = new HashSet<string>();
        var globals = new HashSet<string>();
        var strings = new HashSet<string>();
        foreach (var e in all)
        {
            switch (e)
            {
                case Method m:
                    methods.Add(m.Name);
                    if (m.Name is "Connect" or "Once" && m.Obj is Index oi && oi.Key is LStr ok)
                        keys.Add(ok.Value);
                    break;
                case Name n when n.Var is null: globals.Add(n.Text); break;
                case LStr s: strings.Add(s.Value); break;
            }
        }
        if (keys.Contains("InputBegan") && (keys.Contains("InputChanged") || keys.Contains("InputEnded")) && methods.Contains("Connect"))
            return "makeDraggable";
        if (methods.Contains("HttpGet") && globals.Contains("loadstring")) return "loadScript";
        if (methods.Overlaps(new[] { "Teleport", "TeleportToPlaceInstance", "TeleportAsync" })) return "teleport";
        if (strings.Contains("SendNotification") || methods.Contains("Notify") || methods.Contains("Notification")) return "notify";
        if (methods.Contains("Kick")) return "kick";
        var direct = nodes.OfType<Method>().Select(m => m.Name).ToHashSet();
        if (direct.Count > 0 && direct.IsSubsetOf(new[] { "Create", "Play", "GetService" }) && direct.Contains("Play"))
            return "tween";
        foreach (var st in f.Body)
            if (st is While w && w.Cond is TrueE) return "loop";
        return null;
    }
}
