#nullable enable
using System.Numerics;

namespace MoonVeil.Core.Ast;

public sealed class LuaParser
{
    private static readonly Dictionary<string, (int Left, int Right)> BinPri = new(StringComparer.Ordinal)
    {
        ["+"] = (6, 6), ["-"] = (6, 6), ["*"] = (7, 7), ["/"] = (7, 7), ["%"] = (7, 7), ["//"] = (7, 7),
        ["^"] = (10, 9), [".."] = (5, 4),
        ["=="] = (3, 3), ["~="] = (3, 3), ["<"] = (3, 3), ["<="] = (3, 3), [">"] = (3, 3), [">="] = (3, 3),
        ["and"] = (2, 2), ["or"] = (1, 1)
    };

    private const int UnaryPri = 8;

    private static readonly HashSet<string> Compound = new(StringComparer.Ordinal)
    {
        "+=", "-=", "*=", "/=", "%=", "^=", "..=", "//="
    };

    public static void BinPriority(string op, out int left, out int right)
    {
        if (BinPri.TryGetValue(op, out var pr)) { left = pr.Left; right = pr.Right; }
        else { left = 0; right = 0; }
    }

    private static readonly Token EofToken = new(TokenType.Eof, null, null, 0);

    private readonly List<Token> _toks;
    private readonly string _src;
    private int _i;

    public LuaParser(string src)
    {
        _src = src;
        _toks = LuaLexer.Tokenize(src);
        _i = 0;
    }

    public static List<Stat> Parse(string src) => new LuaParser(src).ParseChunk();

    private Token Peek(int k = 0)
    {
        int idx = _i + k;
        return idx >= 0 && idx < _toks.Count ? _toks[idx] : EofToken;
    }

    private Token Cur => Peek(0);

    private bool Check(TokenType type, string? val = null)
    {
        var t = Cur;
        return t.Type == type && (val is null || t.Text == val);
    }

    private bool CheckOp(string val)
    {
        var t = Cur;
        return t.Type == TokenType.Op && t.Text == val;
    }

    private bool CheckKw(string val)
    {
        var t = Cur;
        return t.Type == TokenType.Kw && t.Text == val;
    }

    private Token Advance() => _toks[_i++];

    private LuaSyntaxError Error(string msg)
    {
        var t = Cur;
        int line = 0;
        for (int i = 0; i < t.Pos && i < _src.Length; i++)
            if (_src[i] == '\n') line++;
        return new LuaSyntaxError($"{msg} near '{t.Text}' (line {line + 1}, pos {t.Pos})");
    }

    private void ExpectOp(string val)
    {
        if (!CheckOp(val)) throw Error($"'{val}' expected");
        _i++;
    }

    private void ExpectKw(string val)
    {
        if (!CheckKw(val)) throw Error($"'{val}' expected");
        _i++;
    }

    private string ExpectName()
    {
        var t = Cur;
        if (t.Type != TokenType.Name) throw Error("name expected");
        _i++;
        return t.Text!;
    }

    public List<Stat> ParseChunk()
    {
        var body = Block();
        if (!Check(TokenType.Eof)) throw Error("'<eof>' expected");
        return body;
    }

    private bool BlockFollow()
    {
        var t = Cur;
        if (t.Type == TokenType.Eof) return true;
        if (t.Type == TokenType.Kw && (t.Text == "else" || t.Text == "elseif" || t.Text == "end" || t.Text == "until"))
            return true;
        return false;
    }

    private List<Stat> Block()
    {
        var stats = new List<Stat>();
        while (!BlockFollow())
        {
            if (CheckKw("return"))
            {
                Advance();
                var exprs = new List<Expr>();
                if (!BlockFollow() && !CheckOp(";")) exprs = ExprList();
                if (CheckOp(";")) Advance();
                stats.Add(new Return(exprs));
                break;
            }
            var st = Statement();
            if (st is not null) stats.Add(st);
        }
        return stats;
    }

    private Stat? Statement()
    {
        var t = Cur;
        string? typ = t.Type switch
        {
            TokenType.Name => "name",
            TokenType.Kw => "kw",
            TokenType.Number => "number",
            TokenType.String => "string",
            TokenType.Op => "op",
            TokenType.Interp => "interp",
            _ => "eof"
        };
        string? val = t.Text;

        if (typ == "op" && val == ";")
        {
            _i++;
            return null;
        }

        if (typ == "kw")
        {
            if (val == "if") return IfStat();
            if (val == "while")
            {
                _i++;
                var cond = Expr();
                ExpectKw("do");
                var body = Block();
                ExpectKw("end");
                return new While(cond, body);
            }
            if (val == "do")
            {
                _i++;
                var body = Block();
                ExpectKw("end");
                return new Do(body);
            }
            if (val == "for") return ForStat();
            if (val == "repeat")
            {
                _i++;
                var body = Block();
                ExpectKw("until");
                var cond = Expr();
                return new Repeat(body, cond);
            }
            if (val == "function")
            {
                _i++;
                var n = new Name(ExpectName(), null);
                Expr target = n;
                bool isMethod = false;
                string fname = n.Text;
                while (CheckOp("."))
                {
                    _i++;
                    string k = ExpectName();
                    target = new Index(target, new Ast.String(k));
                    fname += "." + k;
                }
                if (CheckOp(":"))
                {
                    _i++;
                    string k = ExpectName();
                    target = new Index(target, new Ast.String(k));
                    isMethod = true;
                    fname += ":" + k;
                }
                var f = FuncBody(isMethod);
                f.Name = fname;
                return new FunctionStat(target, f, isMethod);
            }
            if (val == "local")
            {
                _i++;
                if (CheckKw("function"))
                {
                    _i++;
                    string name = ExpectName();
                    var f = FuncBody(false);
                    f.Name = name;
                    return new LocalFunction(name, f, new List<Var>());
                }
                var names = new List<string>();
                var attribs = new List<string?>();
                while (true)
                {
                    names.Add(ExpectName());
                    if (CheckOp("<"))
                    {
                        _i++;
                        attribs.Add(ExpectName());
                        ExpectOp(">");
                    }
                    else attribs.Add(null);
                    if (CheckOp(":")) SkipType();
                    if (!CheckOp(",")) break;
                    _i++;
                }
                var exprs = new List<Expr>();
                if (CheckOp("="))
                {
                    _i++;
                    exprs = ExprList();
                }
                bool any = false;
                for (int i = 0; i < attribs.Count; i++) if (!string.IsNullOrEmpty(attribs[i])) { any = true; break; }
                return new Local(names, exprs, any ? attribs : new List<string?>(), new List<Var>());
            }
            if (val == "return") throw Error("unexpected return");
            if (val == "break")
            {
                _i++;
                return new Break();
            }
            if (val == "goto")
            {
                _i++;
                return new Goto(ExpectName());
            }
        }

        if (typ == "op" && val == "::")
        {
            _i++;
            string lbl = ExpectName();
            ExpectOp("::");
            return new Label(lbl);
        }

        if (typ == "name" && val == "continue")
        {
            var nt = Peek(1);
            if (nt.Type is TokenType.Kw or TokenType.Eof or TokenType.Name ||
                (nt.Type == TokenType.Op && nt.Text == ";"))
            {
                _i++;
                return new Continue();
            }
        }

        var e = SuffixedExp();
        if (CheckOp("=") || CheckOp(","))
        {
            var targets = new List<Expr> { e };
            while (CheckOp(","))
            {
                _i++;
                targets.Add(SuffixedExp());
            }
            ExpectOp("=");
            var exprs = ExprList();
            for (int i = 0; i < targets.Count; i++)
                if (targets[i] is not Name and not Index)
                    throw Error("syntax error (cannot assign)");
            return new Assign(targets, exprs);
        }
        t = Cur;
        if (t.Type == TokenType.Op && t.Text is not null && Compound.Contains(t.Text))
        {
            _i++;
            var ex = Expr();
            return new CompoundAssign(t.Text.Substring(0, t.Text.Length - 1), e, ex);
        }
        if (e is Call call) return new CallStat(call);
        if (e is Method method)
            return new CallStat(new Call(method, new List<Expr>()));
        throw Error("syntax error");
    }

    private void SkipType()
    {
        _i++;
        int depth = 0;
        while (true)
        {
            var t = Cur;
            if (t.Type == TokenType.Op && (t.Text == "(" || t.Text == "{" || t.Text == "<"))
            {
                depth++;
            }
            else if (t.Type == TokenType.Op && (t.Text == ")" || t.Text == "}" || t.Text == ">"))
            {
                if (depth == 0) return;
                depth--;
            }
            else if (depth == 0 && ((t.Type == TokenType.Op && (t.Text == "," || t.Text == "=")) ||
                                    t.Type == TokenType.Kw))
            {
                return;
            }
            _i++;
        }
    }

    private Stat IfStat()
    {
        _i++;
        var tests = new List<Expr> { Expr() };
        ExpectKw("then");
        var blocks = new List<List<Stat>> { Block() };
        List<Stat>? orelse = null;
        while (true)
        {
            if (CheckKw("elseif"))
            {
                _i++;
                tests.Add(Expr());
                ExpectKw("then");
                blocks.Add(Block());
            }
            else if (CheckKw("else"))
            {
                _i++;
                orelse = Block();
                ExpectKw("end");
                break;
            }
            else
            {
                ExpectKw("end");
                break;
            }
        }
        return new If(tests, blocks, orelse);
    }

    private Stat ForStat()
    {
        _i++;
        string n1 = ExpectName();
        if (CheckOp("="))
        {
            _i++;
            var start = Expr();
            ExpectOp(",");
            var stop = Expr();
            Expr? step = null;
            if (CheckOp(","))
            {
                _i++;
                step = Expr();
            }
            ExpectKw("do");
            var body = Block();
            ExpectKw("end");
            return new NumFor(n1, start, stop, step, body, new List<Var>());
        }
        var names = new List<string> { n1 };
        while (CheckOp(","))
        {
            _i++;
            names.Add(ExpectName());
        }
        ExpectKw("in");
        var exprs = ExprList();
        ExpectKw("do");
        var body2 = Block();
        ExpectKw("end");
        return new GenFor(names, exprs, body2, new List<Var>());
    }

    private Function FuncBody(bool isMethod)
    {
        ExpectOp("(");
        var parameters = new List<string>();
        if (isMethod) parameters.Add("self");
        bool isVararg = false;
        if (!CheckOp(")"))
        {
            while (true)
            {
                if (CheckOp("..."))
                {
                    _i++;
                    isVararg = true;
                    break;
                }
                parameters.Add(ExpectName());
                if (CheckOp(":")) SkipType();
                if (!CheckOp(",")) break;
                _i++;
            }
        }
        ExpectOp(")");
        var body = Block();
        ExpectKw("end");
        return new Function(parameters, isVararg, body, null, new List<Var>());
    }

    private List<Expr> ExprList()
    {
        var exprs = new List<Expr> { Expr() };
        while (CheckOp(","))
        {
            _i++;
            exprs.Add(Expr());
        }
        return exprs;
    }

    private Expr PrimaryExp()
    {
        var t = Cur;
        if (t.Type == TokenType.Name)
        {
            _i++;
            return new Name(t.Text!, null);
        }
        if (t.Type == TokenType.Op && t.Text == "(")
        {
            _i++;
            var e = Expr();
            ExpectOp(")");
            return new Paren(e);
        }
        throw Error("unexpected symbol");
    }

    private Expr SuffixedExp()
    {
        var e = PrimaryExp();
        while (true)
        {
            var t = Cur;
            if (t.Type == TokenType.Op)
            {
                string v = t.Text!;
                if (v == ".")
                {
                    _i++;
                    e = new Index(e, new Ast.String(ExpectName()));
                    continue;
                }
                if (v == "[")
                {
                    _i++;
                    var k = Expr();
                    ExpectOp("]");
                    e = new Index(e, k);
                    continue;
                }
                if (v == ":")
                {
                    _i++;
                    string name = ExpectName();
                    var args = CallArgs();
                    e = new Method(e, name, args);
                    continue;
                }
                if (v == "(" || v == "{")
                {
                    e = new Call(e, CallArgs());
                    continue;
                }
            }
            else if (t.Type == TokenType.String)
            {
                e = new Call(e, CallArgs());
                continue;
            }
            return e;
        }
    }

    private List<Expr> CallArgs()
    {
        var t = Cur;
        if (t.Type == TokenType.String)
        {
            _i++;
            return new List<Expr> { new Ast.String((string)t.Value!) };
        }
        if (t.Type == TokenType.Op && t.Text == "{") return new List<Expr> { Table() };
        if (t.Type == TokenType.Op && t.Text == "(")
        {
            _i++;
            if (CheckOp(")"))
            {
                _i++;
                return new List<Expr>();
            }
            var args = ExprList();
            ExpectOp(")");
            return args;
        }
        throw Error("function arguments expected");
    }

    private Table Table()
    {
        ExpectOp("{");
        var fields = new List<TableField>();
        while (!CheckOp("}"))
        {
            var t = Cur;
            if (t.Type == TokenType.Op && t.Text == "[")
            {
                _i++;
                var k = Expr();
                ExpectOp("]");
                ExpectOp("=");
                fields.Add(new TableField("expr", k, Expr()));
            }
            else if (t.Type == TokenType.Name && Peek(1).Type == TokenType.Op && Peek(1).Text == "=")
            {
                _i += 2;
                fields.Add(new TableField("named", new Ast.String(t.Text!), Expr()));
            }
            else
            {
                fields.Add(new TableField("pos", null, Expr()));
            }
            if (CheckOp(",") || CheckOp(";")) _i++;
            else break;
        }
        ExpectOp("}");
        return new Table(fields);
    }

    private Expr SimpleExp()
    {
        var t = Cur;
        if (t.Type == TokenType.Number)
        {
            _i++;
            return new Number(t.Value!);
        }
        if (t.Type == TokenType.String)
        {
            _i++;
            return new Ast.String((string)t.Value!);
        }
        if (t.Type == TokenType.Interp)
        {
            _i++;
            var parts = (List<InterpPart>)t.Value!;
            Expr? outExpr = null;
            for (int i = 0; i < parts.Count; i++)
            {
                Expr e;
                if (parts[i].IsExpr)
                {
                    var sub = new LuaParser(parts[i].Text);
                    e = sub.Expr();
                    if (!sub.Check(TokenType.Eof)) sub.Error("unexpected symbol in interpolation");
                    e = new Call(new Name("tostring", null), new List<Expr> { e });
                }
                else e = new Ast.String(parts[i].Text);
                outExpr = outExpr is null ? e : new BinOp("..", outExpr, e);
            }
            return outExpr ?? new Ast.String("");
        }
        if (t.Type == TokenType.Kw)
        {
            switch (t.Text)
            {
                case "nil": _i++; return new Nil();
                case "true": _i++; return new TrueE();
                case "false": _i++; return new FalseE();
                case "function": _i++; return FuncBody(false);
                case "if":
                {
                    _i++;
                    var conds = new List<Expr> { Expr() };
                    ExpectKw("then");
                    var vals = new List<Expr> { Expr() };
                    while (CheckKw("elseif"))
                    {
                        _i++;
                        conds.Add(Expr());
                        ExpectKw("then");
                        vals.Add(Expr());
                    }
                    ExpectKw("else");
                    var orelse = Expr();
                    return new IfExpr(conds, vals, orelse);
                }
            }
        }
        if (t.Type == TokenType.Op)
        {
            if (t.Text == "...")
            {
                _i++;
                return new Vararg();
            }
            if (t.Text == "{") return Table();
        }
        return SuffixedExp();
    }

    public Expr Expr(int limit = 0)
    {
        var t = Cur;
        Expr left;
        if ((t.Type == TokenType.Kw && t.Text == "not") ||
            (t.Type == TokenType.Op && (t.Text == "-" || t.Text == "#")))
        {
            _i++;
            var operand = Expr(UnaryPri);
            if (t.Text == "-" && operand is Number num)
                left = new Number(NegateNumber(num.Value));
            else
                left = new UnOp(t.Text!, operand);
        }
        else left = SimpleExp();

        while (true)
        {
            t = Cur;
            if (t.Type is TokenType.Op or TokenType.Kw)
            {
                if (t.Text is not null && BinPri.TryGetValue(t.Text, out var pr) && pr.Left > limit)
                {
                    _i++;
                    var right = Expr(pr.Right);
                    left = new BinOp(t.Text, left, right);
                    continue;
                }
            }
            if (t.Type == TokenType.Op && t.Text == "::")
            {
                SkipType();
                continue;
            }
            return left;
        }
    }

    private static object NegateNumber(object v)
    {
        if (IsZero(v)) return -0.0;
        if (v is double d) return -d;
        if (v is float f) return -f;
        if (v is long l) return l == long.MinValue ? -(BigInteger)l : -l;
        if (v is BigInteger bi) return -bi;
        if (v is int i) return -i;
        if (v is decimal dec) return -dec;
        throw new InvalidOperationException("NegateNumber: unexpected number type");
    }

    private static bool IsZero(object v) => v switch
    {
        double d => d == 0.0,
        float f => f == 0.0f,
        long l => l == 0,
        int i => i == 0,
        BigInteger bi => bi.IsZero,
        decimal dec => dec == 0,
        _ => false
    };
}
