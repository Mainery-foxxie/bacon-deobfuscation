#nullable enable
using System.Text.RegularExpressions;

namespace MoonVeil.Core.Vm;

public static class OpClass
{
    private static readonly Dictionary<string, string> Alias = new()
    {
        ["JUMPXEQKNIL2"] = "JUMPXEQKNIL",
        ["JUMPXEQKB2"] = "JUMPXEQKB",
        ["LOADN_X"] = "LOADN",
        ["NEWCLOSURE_X"] = "NEWCLOSURE",
    };

    private static readonly (string Name, string Text)[] Templates =
    {
        ("NOP", "continue"),
        ("SKIP", "PC += 1 | continue"),
        ("RETURN_BRK", "break"),
        ("JUMP", "PC += I.{D} | continue"),
        ("MOVE", "R[I.{A}] = R[I.{B}] | continue"),
        ("LOADNIL", "R[I.{A}] = nil | continue"),
        ("LOADK", "R[I.{A}] = I.{K} | continue"),
        ("LOADB", "R[I.{A}] = I.{B} == 1 | PC += I.{C} | continue"),
        ("NEWTABLE0", "R[I.{A}] = {} | continue"),
        ("NEWTABLE", "R[I.{A}] = table.create(I.{AUX}) | PC += 1 | continue"),
        ("LENGTH", "R[I.{A}] = #R[I.{B}] | continue"),
        ("NOT", "R[I.{A}] = not R[I.{B}] | continue"),
        ("MINUS", "R[I.{A}] = -R[I.{B}] | continue"),
        ("ADD", "R[I.{A}] = R[I.{B}] + R[I.{C}] | continue"),
        ("SUB", "R[I.{A}] = R[I.{B}] - R[I.{C}] | continue"),
        ("MUL", "R[I.{A}] = R[I.{B}] * R[I.{C}] | continue"),
        ("DIV", "R[I.{A}] = R[I.{B}] / R[I.{C}] | continue"),
        ("MOD", "R[I.{A}] = R[I.{B}] % R[I.{C}] | continue"),
        ("POW", "R[I.{A}] = R[I.{B}] ^ R[I.{C}] | continue"),
        ("IDIV", "R[I.{A}] = R[I.{B}] // R[I.{C}] | continue"),
        ("ADDK", "R[I.{A}] = R[I.{B}] + I.{K} | continue"),
        ("SUBK", "R[I.{A}] = R[I.{B}] - I.{K} | continue"),
        ("MULK", "R[I.{A}] = R[I.{B}] * I.{K} | continue"),
        ("DIVK", "R[I.{A}] = R[I.{B}] / I.{K} | continue"),
        ("MODK", "R[I.{A}] = R[I.{B}] % I.{K} | continue"),
        ("POWK", "R[I.{A}] = R[I.{B}] ^ I.{K} | continue"),
        ("IDIVK", "R[I.{A}] = R[I.{B}] // I.{K} | continue"),
        ("SUBRK", "R[I.{A}] = I.{K} - R[I.{B}] | continue"),
        ("DIVRK", "R[I.{A}] = I.{K} / R[I.{B}] | continue"),
        ("GETTABLE", "R[I.{A}] = R[I.{B}][R[I.{C}]] | continue"),
        ("SETTABLE", "R[I.{B}][R[I.{C}]] = R[I.{A}] | continue"),
        ("GETTABLEN", "R[I.{A}] = R[I.{B}][I.{N} + 1] | continue"),
        ("SETTABLEN", "R[I.{B}][I.{N} + 1] = R[I.{A}] | continue"),
        ("GETTABLEKS", "T# = I.{K} | R[I.{A}] = R[I.{B}][T#] | PC += 1 | continue"),
        ("SETTABLEKS", "T# = I.{K} | R[I.{B}][T#] = R[I.{A}] | PC += 1 | continue"),
        ("NAMECALL", "T1 = I.{A} | T2 = I.{B} | T3 = I.{K} | T4 = R[T2] | R[T1 + 1] = T4 | R[T1] = T4[T3] | PC += 1 | continue"),
        ("GETUPVAL", "T# = UPV[I.{B} + 1] | R[I.{A}] = T#[b][T#[b]] | continue"),
        ("SETUPVAL", "T# = UPV[I.{B} + 1] | T#[b][T#[b]] = R[I.{A}] | continue"),
        ("GETGLOBAL", "T# = I.{K} | R[I.{A}] = ENV[T#] or ... | PC += 1 | continue"),
        ("SETGLOBAL", "ENV[I.{K}] = R[I.{A}] | PC += 1 | continue"),
        ("JUMPIF", "if R[I.{A}] then | PC += I.{D} | continue | else | continue | end"),
        ("JUMPIFNOT", "if R[I.{A}] then | continue | else | PC += I.{D} | continue | end"),
        ("JUMPIFEQ", "if R[I.{A}] == R[I.{B}] then | PC += I.{D} | continue | else | PC += 1 | continue | end"),
        ("JUMPIFNOTEQ", "if R[I.{A}] == R[I.{B}] then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("JUMPIFLT", "if R[I.{A}] < R[I.{B}] then | PC += I.{D} | continue | else | PC += 1 | continue | end"),
        ("JUMPIFNOTLT", "if R[I.{A}] < R[I.{B}] then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("JUMPIFLE", "if R[I.{A}] <= R[I.{B}] then | PC += I.{D} | continue | else | PC += 1 | continue | end"),
        ("JUMPIFNOTLE", "if R[I.{A}] <= R[I.{B}] then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("JUMPXEQK", "T1 = I.{K} | T2 = I.{NOT} | T3 = R[I.{A}] | if (T3 == T1) == T2 then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("JUMPXEQKNIL", "T1 = I.{NOT} | if (R[I.{A}] == nil) == T1 then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("JUMPXEQKNIL2", "T1 = I.{NOT} | if (R[I.{A}] == nil) ~= T1 then | PC += I.{D} | continue | else | PC += 1 | continue | end"),
        ("JUMPXEQKB", "T1 = I.{K} | T2 = I.{NOT} | T3 = R[I.{A}] | T4 = nil | ...type(T#) == \"boolean\" | if (T4 and T3 == T1) == T2 then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("JUMPXEQKB2", "T1 = I.{K} | T2 = I.{NOT} | T3 = R[I.{A}] | T4 = nil | ...type(T#) == \"boolean\" | if (T4 and T3 == T1) ~= T2 then | PC += I.{D} | continue | else | PC += 1 | continue | end"),
        ("ORK", "T# = R[I.{B}] | R[I.{A}] = if T# then T# else I.{K} or false | continue"),
        ("OR", "T# = R[I.{B}] | R[I.{A}] = if T# then T# else R[I.{C}] or false | continue"),
        ("ANDK", "T# = R[I.{B}] | R[I.{A}] = if T# then I.{K} or false else T# | continue"),
        ("AND", "T# = R[I.{B}] | R[I.{A}] = if T# then R[I.{C}] or false else T# | continue"),
        ("CONCAT", "T1 = I.{B} | T2 = I.{C} | T3, T4 = pcall(table.concat, R, \"\", T1, T2) | ...R[I.{A}] = T4 | continue | end"),
        ("CONCAT", "T1 = I.{B} | T2 = I.{C} | T3, T4 = pcall(table.concat, R, \"\", T1, T2) | ...R[I.{A}] = T4 | continue"),
        ("SETLIST", "T1 = I.{A} | T2 = I.{B} | T3 = I.{C} - 1 | if T3 == -1 then | T3 = TOP - T2 + 1 | end | table.move(R, T2, T2 + T3 - 1, I.{AUX}, R[T1]) | PC += 1 | continue"),
        ("GETVARARGS", "T1 = I.{A} | T2 = I.{B} - 1 | if T2 == -1 then | ...table.move(VA[...], 1, T2, T1, R) | continue"),
        ("GETIMPORT", "T1 = I.{N} | T2 = I.{K0} | T3 = ENV[T2] or ... | if T1 == 1 then | R[I.{A}] = T3 | elseif T1 == 2 then | R[I.{A2}] = T3[I.{K1}] | elseif T1 == 3 then | R[I.{A3}] = T3[I.{K1b}][I.{K2}] | end | PC += 1 | continue"),
        ("FORNLOOP", "T1 = I.{A} | T2 = R[T1] | T3 = R[T1 + 1] | T4 = R[T1 + 2] + T3 | R[T1 + 2] = T4 | if T3 > 0 then | ...PC += I.{D} | continue"),
        ("FORNPREP", "T1 = I.{A} | T2 = R[T1] | ...tonumber(...PC += I.{D} | continue"),
        ("FORGLOOP", "T1 = I.{A} | T2 = I.{N} | TOP = T1 + 6 | ...PC += I.{D} | continue | ..."),
        ("FORGPREP", "T# = R[I.{A}] | ...ITERCO[T#] == nil then | ...PC += I.{D} | continue"),
        ("FORGPREP_CHK", "T1 = nil | T2 = R[I.{A}] | T1 = type(T2) == \"function\" | if T1 then | PC += I.{D} | continue | else | error(...) | end"),
        ("CLOSEUPVALS", "T1, T2, T3 = OPEN | ...>= I.{A} then | ..."),
        ("STRDECRYPT", "T1 = CODE[PC] | T2 = nil | T3 = T1[N1] | T4 = I.{K} | T4 = S1 .. T4 | ...I.OP = OPV | continue"),
        ("IMPORTDECRYPT", "T1 = I.{N} | T2 = CODE[PC + 1] | T3 = nil | T4 = T2[N1] | T5 = I.{K0} | T5 = S1 .. T5 | ...I.OP = OPV | PC += 1 | continue"),
        ("CALL", "T1, T2, T3 = XOR(I.{A}), XOR(I.{B}), XOR(I.{C}) | T4 = T2 == 0 and TOP - T1 or T2 - 1 | ..."),
        ("LOADN_X", "T1, T2 = nil, XOR(I.{D}) | T1 = if T2 < 32768 then T2 else T2 - 65536 | T3 = T1 | R[XOR(I.{A})] = T3 | continue"),
        ("LOADN_X", "T1 = nil | T2 = XOR(I.{D}) | T1 = if T2 < 32768 then T2 else T2 - 65536 | T3 = T1 | R[XOR(I.{A})] = T3 | continue"),
        ("NEWCLOSURE_X", "T1, T2 = nil, XOR(I.{D}) | ...PROTOS[T3 + 1] | ...R[XOR(I.{A})] = WRAP(..."),
        ("NEWCLOSURE_X", "T1 = nil | T2 = XOR(I.{D}) | ...PROTOS[T3 + 1] | ...R[XOR(I.{A})] = WRAP(..."),
        ("NEWCLOSURE", "T1 = PROTOS[I.{D} + 1] | ...R[I.{A}] = WRAP(..."),
        ("RETURN", "T1 = I.{A} | T2 = I.{B} | if T2 - 1 == T# then | T# = TOP - T1 + 1 | else | T# = T2 - 1 | end | return UNPACK(R, T1, T1 + T# - 1)"),
        ("FORNLOOP", "T1 = I.{A} | T2 = R[T1] | T3 = R[T1 + 1] | T4 = R[T1 + 2] + T3 | R[T1 + 2] = T4 | if T3 > 0 then | ...PC += I.{D} | continue | ..."),
        ("FORNPREP", "T1 = I.{A} | T2 = R[T1] | ...tonumber(...PC += I.{D} | continue | ..."),
        ("NAMECALL", "T1 = I.{A} | T2 = I.{B} | T# = I.{K} | T# = R[T2] | R[T1 + 1] = T# | R[T1] = T#[T#] | PC += 1 | continue"),
        ("GETIMPORT", "T1 = I.{N} | T# = I.{K0} | T# = T#[T#] or ... | if T1 == 1 then | R[I.{A}] = T# | elseif T1 ~= 2 then | if T1 == 3 then | R[I.{A3}] = T#[I.{K1b}][I.{K2}] | end | else | R[I.{A2}] = T#[I.{K1}] | end | PC += 1 | continue"),
        ("STRDECRYPT", "T1 = CODE[PC] | T1[N1] = (function(P, P) | ...end)(T1[N1], I.{K}) | I.OP = OPV | continue"),
        ("IMPORTDECRYPT", "T1 = I.{N} | T2 = CODE[PC + 1] | T2[N1] = (function(P, P) | ...I.OP = OPV | PC += 1 | continue"),
        ("LOADN_X", "T# = T#(XOR(I.{D})) | R[XOR(I.{A})] = T# | continue"),
        ("FORGPREP_CHK", "if T#(R[I.{A}]) then | PC += I.{D} | continue | else | error(...) | end"),
        ("NEWCLOSURE_X", "T1 = PROTOS[(T#(XOR(I.{D}))) + 1] | ...T# = WRAP(...| R[XOR(I.{A})] = T# | ..."),
        ("NEWCLOSURE", "T1 = PROTOS[I.{D} + 1] | ...T# = WRAP(...| R[I.{A}] = T# | ..."),
        ("SETTABLEKS", "R[I.{B}][I.{K}] = R[I.{A}] | PC += 1 | continue"),
        ("GETTABLEKS", "R[I.{A}] = R[I.{B}][I.{K}] | PC += 1 | continue"),
        ("FORGLOOP", "T1 = I.{A} | T# = I.{N} | TOP = T1 + 6 | ...PC += I.{D} | continue | ..."),
        ("CLOSEUPVALS", "for T#, T# in OPEN do | if T#[b] >= I.{A} then | ..."),
        ("NEWTABLE", "T# = table.create(I.{AUX}) | R[I.{A}] = T# | PC += 1 | continue"),
        ("CALL", "T1 = XOR(I.{A}) | T2 = XOR(I.{B}) | T3 = XOR(I.{C}) | ..."),
        ("GETVARARGS", "T1 = I.{A} | T2 = I.{B} - 1 | if T2 == T# then | ...table.move(VA[...], 1, T2, T1, R) | continue"),
        ("JUMPXEQK", "if (R[I.{A}] == I.{K}) == I.{NOT} then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("FORGPREP", "if not T#(R[I.{A}]) then | T# = CODE[PC + I.{D2}] | ...ITERCO[T#] == nil then | ...PC += I.{D} | continue"),
        ("SETLIST", "T1 = I.{A} | T2 = I.{B} | T3 = I.{C} - 1 | if T3 == T# then | T3 = TOP - T2 + 1 | end | table.move(R, T2, T2 + T3 - 1, I.{AUX}, R[T1]) | PC += 1 | continue"),
        ("ORK", "T# = R[I.{B}] | T# = T# | if T# then | T# = T# | else | T# = I.{K} or false | end | R[I.{A}] = T# | continue"),
        ("OR", "T# = R[I.{B}] | T# = T# | if T# then | T# = T# | else | T# = R[I.{C}] or false | end | R[I.{A}] = T# | continue"),
        ("ANDK", "T# = R[I.{B}] | T# = T# | if T# then | T# = I.{K} or false | else | T# = T# | end | R[I.{A}] = T# | continue"),
        ("AND", "T# = R[I.{B}] | T# = T# | if T# then | T# = R[I.{C}] or false | else | T# = T# | end | R[I.{A}] = T# | continue"),
        ("STRDECRYPT", "T1 = CODE[PC] | T2 = T1[N1] | T3 = S1 .. I.{K} | T4 = \"\" | ...T1[N1] = T4 | I.OP = OPV | continue"),
        ("GETIMPORT", "T3 = I.{N} | T1 = I.{K0} | T4 = ENV[T1] or T2[T1] | ...R[I.{A}] = T4 | ...PC += 1 | continue"),
        ("NEWCLOSURE", "T2 = XOR(I.{D}) | T1 = PROTOS[(if T2 < 32768 then T2 else T2 - 65536) + 1] | ...R[XOR(I.{A})] = WRAP(..."),
        ("JUMPXEQK", "T1 = I.{K} | T2 = I.{NOT} | if (R[I.{A}] == T1) == T2 then | PC += 1 | continue | else | PC += I.{D} | continue | end"),
        ("IMPORTDECRYPT", "T6 = I.{N} | T2 = CODE[PC + 1] | T1 = T2[N1] | T5 = S1 .. I.{K0} | ...T2[N1] = T3 | ...I.OP = OPV | PC += 1 | continue"),
    };

    private static readonly (string Name, Regex Rx)[] Compiled = Build();

    public static string OneLine(string text)
    {
        var parts = new List<string>();
        foreach (var line in text.Trim().Split('\n'))
        {
            var s = line.Trim();
            if (s.Length > 0) parts.Add(s);
        }
        return string.Join(" | ", parts);
    }

    private static Regex Tpl(string s)
    {
        var outText = new System.Text.StringBuilder();
        int i = 0;
        while (i < s.Length)
        {
            if (i + 3 <= s.Length && s.Substring(i, 3) == "...")
            {
                outText.Append(".*?");
                i += 3;
                continue;
            }
            if (i + 2 <= s.Length && s.Substring(i, 2) == "T#")
            {
                outText.Append(@"T\d+");
                i += 2;
                continue;
            }
            if (s[i] == '{')
            {
                int j = s.IndexOf('}', i + 1);
                if (j > i + 1)
                {
                    string name = s.Substring(i + 1, j - i - 1);
                    bool ok = char.IsLetter(name[0]) && name.All(ch => char.IsLetterOrDigit(ch) || ch == '_');
                    if (ok)
                    {
                        outText.Append(@"F(?<").Append(name).Append(@">\d+)");
                        i = j + 1;
                        continue;
                    }
                }
            }
            outText.Append(Regex.Escape(s[i].ToString()));
            i++;
        }
        return new Regex("^" + outText + "$", RegexOptions.Singleline);
    }

    private static (string Name, Regex Rx)[] Build()
    {
        var res = new (string, Regex)[Templates.Length];
        for (int i = 0; i < Templates.Length; i++)
            res[i] = (Templates[i].Name, Tpl(Templates[i].Text));
        return res;
    }

    public static (string? Name, Dictionary<string, int>? Roles) Classify(string text)
    {
        string s = OneLine(text);
        foreach (var (name, rx) in Compiled)
        {
            var m = rx.Match(s);
            if (!m.Success) continue;
            var roles = new Dictionary<string, int>();
            foreach (var g in rx.GetGroupNames())
            {
                if (g == "0") continue;
                var grp = m.Groups[g];
                if (grp.Success) roles[g] = int.Parse(grp.Value);
            }
            return (Alias.TryGetValue(name, out var canon) ? canon : name, roles);
        }
        return (null, null);
    }
}
