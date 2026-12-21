#nullable enable
using System.Globalization;
using System.Reflection;
using System.Text;
using MoonVeil.Core;
using MoonVeil.Core.Vm;

namespace MoonVeil.Core.Decode;

public sealed class DecodeError : Exception
{
    public DecodeError(string msg) : base(msg) { }
}

public sealed class MarkOp
{
    public string Name;
    public MarkOp(string name) { Name = name; }
}

public sealed class ValMap
{
    private readonly List<string> _keys = new();
    private readonly List<object?> _vals = new();
    public int Count => _keys.Count;
    public IReadOnlyList<string> Keys => _keys;
    public object? Get(object? key)
    {
        string k = Obj.Key(key);
        for (int i = 0; i < _keys.Count; i++) if (_keys[i] == k) return _vals[i];
        return null;
    }
    public bool Has(object? key) => _keys.Contains(Obj.Key(key));
    public void Set(object? key, object? val)
    {
        string k = Obj.Key(key);
        for (int i = 0; i < _keys.Count; i++) if (_keys[i] == k) { _vals[i] = val; return; }
        _keys.Add(k);
        _vals.Add(val);
    }
    public IEnumerable<KeyValuePair<string, object?>> Sorted()
    {
        List<KeyValuePair<string, object?>> r = new();
        for (int i = 0; i < _keys.Count; i++) r.Add(new(_keys[i], _vals[i]));
        r.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        return r;
    }
}

public sealed class Ins
{
    public long Pc;
    public string Op;
    public ValMap V;
    public PyMap Raw;
    public Ins(long pc, string op, ValMap v, PyMap raw) { Pc = pc; Op = op; V = v; Raw = raw; }
    public override string ToString() => Pc.ToString(CultureInfo.InvariantCulture) + " " + Op + " " + V.Count;
}

public sealed class Proto
{
    public List<Ins> Code = new();
    public Dictionary<long, Ins> ByPc = new();
    public List<Proto> Protos = new();
    public long MaxStack;
    public long NumParams;
    public long Nups;
    public long NCode;
    public long Id;
}

public static class Decode
{
    public static Proto DecodeProto(VMSpec spec, PyMap proto, List<object> stack)
    {
        RepairSpec(spec);
        Proto P = new();
        P.Id = stack.Count;
        stack.Add(P);
        Dictionary<string, object?> pk = spec.Proto;
        PyMap code = Obj.AsMap(Obj.G(proto, Obj.G(pk, "code")));
        P.MaxStack = Obj.Num(Obj.G(proto, Obj.G(pk, "maxstack")));
        P.NumParams = Obj.Num(Obj.G(proto, Obj.G(pk, "numparams")));
        object? nupkey = Obj.G(pk, "nups");
        P.Nups = nupkey is null ? 0 : Obj.Num(Obj.G(proto, nupkey));
        long n = code.Count;
        P.NCode = n;
        Dictionary<long, ValMap> insts = new();
        for (long i = 1; i <= n; i++)
        {
            PyMap? t = Obj.G(code, i) as PyMap;
            if (t is null) throw new DecodeError("hole in code at " + i.ToString(CultureInfo.InvariantCulture));
            insts[i] = ApplyDisguise(spec, Obj.ToValMap(t));
        }
        for (long i = 1; i <= n; i++)
        {
            ValMap t = insts[i];
            OpSpec? os_ = FindOp(spec, t.Get(spec.Opkey));
            if (os_ is null) continue;
            if (os_.Name == "STRDECRYPT")
            {
                if (!insts.TryGetValue(i + 1, out ValMap? tgt)) continue;
                List<object?> nk = Obj.List(Obj.G(os_.Extra, "numkeys"));
                List<object?> strs = Obj.List(Obj.G(os_.Extra, "strings"));
                byte[] pre = strs.Count > 0 ? Obj.Bytes(strs[0]) : Array.Empty<byte>();
                byte[] key = Obj.Concat(pre, Obj.Bytes(t.Get(Obj.G(os_.Fields, "K"))));
                object? nkey = nk.Count > 0 ? nkey_ = nk[0] : null;
                tgt.Set(Obj.Key(nkey), Obj.FromBytes(XorDecrypt(Obj.Bytes(tgt.Get(nkey)), key)));
                t.Set(spec.Opkey, new MarkOp("NOP"));
            }
            else if (os_.Name == "IMPORTDECRYPT")
            {
                if (!insts.TryGetValue(i + 2, out ValMap? tgt)) continue;
                List<object?> nks = Obj.List(Obj.G(os_.Extra, "numkeys"));
                List<object?> strs = Obj.List(Obj.G(os_.Extra, "strings"));
                if (strs.Count == 0) strs = new List<object?> { "" };
                List<object?> own = Obj.List(Obj.G(os_.Extra, "allfields"));
                object? cnt = t.Get(Obj.G(own, 0));
                byte[] pre = Obj.Bytes(strs[0]);
                if (nks.Count > 0)
                    tgt.Set(Obj.Key(nks[0]), Obj.FromBytes(XorDecrypt(Obj.Bytes(tgt.Get(nks[0])), Obj.Concat(pre, Obj.Bytes(t.Get(Obj.G(own, 1)))))));
                long c = Obj.Num(cnt);
                if ((c == 2 || c == 3) && nks.Count > 1)
                {
                    byte[] p2 = Obj.Bytes(strs.Count > 1 ? strs[1] : strs[0]);
                    tgt.Set(Obj.Key(nks[1]), Obj.FromBytes(XorDecrypt(Obj.Bytes(tgt.Get(nks[1])), Obj.Concat(p2, Obj.Bytes(t.Get(Obj.G(own, 2)))))));
                }
                if (c == 3 && nks.Count > 2)
                {
                    byte[] p3 = Obj.Bytes(strs.Count > 2 ? strs[2] : strs[0]);
                    tgt.Set(Obj.Key(nks[2]), Obj.FromBytes(XorDecrypt(Obj.Bytes(tgt.Get(nks[2])), Obj.Concat(p3, Obj.Bytes(t.Get(Obj.G(own, 3)))))));
                }
                t.Set(spec.Opkey, new MarkOp("SKIP"));
            }
        }
        PyMap plist = Obj.AsMap(Obj.G(proto, Obj.G(pk, "protos")));
        HashSet<long> captures = new();
        for (long i = 1; i <= n; i++)
        {
            ValMap t = insts[i];
            if (captures.Contains(i))
            {
                ValMap cv = new();
                cv.Set("type", t.Get(Obj.G(spec.Capture, "type")));
                cv.Set("index", t.Get(Obj.G(spec.Capture, "index")));
                Ins ci = new(i, "CAPTURE", cv, Obj.ToPyMap(t));
                P.Code.Add(ci);
                P.ByPc[i] = ci;
                continue;
            }
            object? o = t.Get(spec.Opkey);
            if (o is null) continue;
            if (o is MarkOp mo)
            {
                Ins mi = new(i, mo.Name, new ValMap(), Obj.ToPyMap(t));
                P.Code.Add(mi);
                P.ByPc[i] = mi;
                continue;
            }
            OpSpec? os_ = FindOp(spec, o);
            if (os_ is null) throw new DecodeError("unknown opcode at pc " + i.ToString(CultureInfo.InvariantCulture));
            ValMap v = new();
            foreach ((string role, object? key) in os_.Fields)
            {
                object? val = t.Get(key);
                if (os_.Xors.TryGetValue(role, out object? xk) && Obj.IsNum(val))
                    val = Obj.U32(val) ^ Obj.Num(xk);
                v.Set(role, val);
            }
            if (os_.Name == "RETURN_BRK")
            {
                v.Set("A", t.Get(Obj.G(spec.Ret, "A")));
                v.Set("B", t.Get(Obj.G(spec.Ret, "B")));
            }
            if (os_.Name == "GETIMPORT")
            {
                List<object?> af = Obj.List(Obj.G(os_.Extra, "allfields"));
                List<object?> names = new() { t.Get(Obj.G(af, 1)) };
                if (af.Count > 3) names.Add(t.Get(Obj.G(af, 3)));
                if (af.Count > 4) names.Add(t.Get(Obj.G(af, 4)));
                v.Set("names", names);
            }
            if ((os_.Name == "LOADN" || os_.Name == "NEWCLOSURE") && os_.Xors.ContainsKey("D"))
            {
                long d = Obj.Num(v.Get("D"));
                v.Set("D", d < 32768 ? d : d - 65536);
            }
            Ins ins = new(i, os_.Name, v, Obj.ToPyMap(t));
            if (os_.Name == "NEWCLOSURE")
            {
                PyMap? child = Obj.G(plist, Obj.Num(v.Get("D")) + 1) as PyMap;
                if (child is null) throw new DecodeError("closure index out of range at pc " + i.ToString(CultureInfo.InvariantCulture));
                long nu = Obj.Num(Obj.G(child, Obj.G(pk, "nups")));
                for (long j = 1; j <= nu; j++) captures.Add(i + j);
            }
            P.Code.Add(ins);
            P.ByPc[i] = ins;
        }
        for (long j = 1; j <= plist.Count; j++)
        {
            PyMap? child = Obj.G(plist, j) as PyMap;
            if (child is not null) P.Protos.Add(DecodeProto(spec, child, stack));
        }
        return P;
    }

    private static void RepairSpec(VMSpec spec)
    {
        foreach (OpSpec o in spec.Ops.Values)
        {
            if (o.Name != "IMPORTDECRYPT") continue;
            List<object?> af = Obj.List(Obj.G(o.Extra, "allfields"));
            List<object?> nk = Obj.List(Obj.G(o.Extra, "numkeys"));
            if (af.Count < 4) continue;
            if (nk.Count == 3 && Obj.Eq(nk[0], af[1]) && Obj.Eq(nk[1], af[2]) && Obj.Eq(nk[2], af[3])) continue;
            o.Extra["numkeys"] = new List<object?> { af[1], af[2], af[3] };
        }
        if (spec.Capture.ContainsKey("type") && spec.Capture.ContainsKey("index") && spec.Proto.ContainsKey("nups")) return;
        foreach (OpSpec o in spec.Ops.Values)
        {
            if (o.Name != "NEWCLOSURE") continue;
            List<object?> nk = Obj.List(Obj.G(o.Extra, "numkeys"));
            if (nk.Count < 1) continue;
            if (!spec.Proto.ContainsKey("nups")) spec.Proto["nups"] = nk[0];
            if (!spec.Capture.ContainsKey("type")) spec.Capture["type"] = nk.Count > 1 ? nk[1] : Obj.G(spec.Ret, "A");
            if (!spec.Capture.ContainsKey("index")) spec.Capture["index"] = nk.Count > 2 ? nk[2] : Obj.G(spec.Ret, "B");
            return;
        }
    }

    private static object? nkey_;

    private static OpSpec? FindOp(VMSpec spec, object? o)
    {
        if (o is MarkOp) return null;
        if (o is null) return null;
        return spec.Ops.TryGetValue(Obj.Num(o), out OpSpec? v) ? v : null;
    }

    private static ValMap ApplyDisguise(VMSpec spec, ValMap inst)
    {
        for (int z = 0; z < 8; z++)
        {
            object? o = inst.Get(spec.Opkey);
            OpSpec? os_ = FindOp(spec, o);
            if (os_ is null || os_.Rules.Count == 0) return inst;
            object? hit = null;
            foreach (object r in os_.Rules)
            {
                if (Obj.Eq(inst.Get(Obj.Key(Obj.RuleMember(r, "cfield"))), Obj.Member(r, "magic"))) { hit = r; break; }
            }
            if (hit is null) return inst;
            ValMap nw = new();
            nw.Set(spec.Opkey, Obj.Member(hit, "newop"));
            object? xors = Obj.Member(hit, "xors");
            if (xors is System.Collections.IDictionary xd)
            {
                foreach (System.Collections.DictionaryEntry de in xd)
                {
                    string fld = Obj.Key(de.Key);
                    object[] how = Obj.List(de.Value).ToArray();
                    if (how.Length > 0 && Obj.Key(how[0]) == "xor")
                        nw.Set(fld, Obj.U32(inst.Get(Obj.Key(how[1]))) ^ (how.Length > 2 ? Obj.Num(how[2]) : 0));
                    else if (how.Length > 1) nw.Set(fld, how[1]);
                }
            }
            else if (xors is IEnumerable<KeyValuePair<object, object?>> kvps)
            {
                foreach ((object k, object? val) in kvps)
                {
                    object[] how = Obj.List(val).ToArray();
                    if (how.Length > 0 && Obj.Key(how[0]) == "xor")
                        nw.Set(k, Obj.U32(inst.Get(Obj.Key(how[1]))) ^ (how.Length > 2 ? Obj.Num(how[2]) : 0));
                    else if (how.Length > 1) nw.Set(k, how[1]);
                }
            }
            else if (xors is IEnumerable<XorPair> pairs)
            {
                foreach (XorPair pair in pairs)
                {
                    object[] how = Obj.List(pair.Value).ToArray();
                    if (how.Length > 0 && Obj.Key(how[0]) == "xor")
                        nw.Set(pair.Key, Obj.U32(inst.Get(Obj.Key(how[1]))) ^ (how.Length > 2 ? Obj.Num(how[2]) : 0));
                    else if (how.Length > 1) nw.Set(pair.Key, how[1]);
                }
            }
            inst = nw;
        }
        throw new DecodeError("disguise loop");
    }

    private sealed record XorPair(string Key, object? Value);

    public static byte[] XorDecrypt(byte[] data, byte[] key)
    {
        if (key.Length == 0) throw new DecodeError("bad decrypt operands");
        byte[] r = new byte[data.Length];
        for (int i = 0; i < data.Length; i++) r[i] = (byte)(data[i] ^ key[i % key.Length]);
        return r;
    }

    public static List<string> Listing(Proto P, VMSpec spec, int depth = 0)
    {
        List<string> outp = new();
        string ind = new string(' ', depth * 2);
        outp.Add(string.Format(CultureInfo.InvariantCulture, "{0}proto #{1} params={2} maxstack={3} nups={4} ncode={5}",
            ind, P.Id, P.NumParams, P.MaxStack, P.Nups, P.NCode));
        foreach (Ins ins in P.Code)
        {
            List<string> parts = new();
            foreach ((string k, object? v) in ins.V.Sorted()) parts.Add(k + "=" + Fmt(v));
            outp.Add(string.Format(CultureInfo.InvariantCulture, "{0}  {1,4}  {2,-14} {3}", ind, ins.Pc, ins.Op, string.Join(" ", parts)));
        }
        foreach (Proto q in P.Protos) outp.AddRange(Listing(q, spec, depth + 1));
        return outp;
    }

    private static string Fmt(object? v)
    {
        if (v is null) return "None";
        if (v is bool b) return b ? "True" : "False";
        if (v is string s) return "'" + s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n") + "'";
        if (v is byte[] by) return "'" + Encoding.Latin1.GetString(by).Replace("\\", "\\\\").Replace("'", "\\'").Replace("\n", "\\n") + "'";
        if (v is List<object?> ls)
            return "[" + string.Join(", ", ls.Select(Fmt)) + "]";
        if (v is MarkOp mo) return "('" + mo.Name + "',)";
        if (v is double d) return d.ToString("R", CultureInfo.InvariantCulture);
        return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
    }
}

public static class Obj
{
    public static object? G(PyMap m, object? key) => key is null ? null : m.Get(key);
    public static object? G(Dictionary<string, object?> d, object? key)
    {
        string? k = key as string;
        if (k is null) return null;
        return d.TryGetValue(k, out object? v) ? v : null;
    }
    public static object? G(Dictionary<string, object?> d, int idx) => idx >= 0 && idx < d.Count ? d.Values.ElementAt(idx) : null;
    public static object? G(IReadOnlyList<object?> l, int idx) => idx >= 0 && idx < l.Count ? l[idx] : null;
    public static string Key(object? v) => v is string s ? s : Num(v).ToString(CultureInfo.InvariantCulture);
    public static long Num(object? v)
    {
        switch (v)
        {
            case long l: return l;
            case int i: return i;
            case uint u: return u;
            case short sh: return sh;
            case ushort us: return us;
            case byte by: return by;
            case sbyte sb: return sb;
            case double d: return (long)d;
            case float f: return (long)f;
            case bool b: return b ? 1 : 0;
            default: return 0;
        }
    }
    public static bool IsNum(object? v) => v is long or int or uint or short or ushort or byte or sbyte or double or float;
    public static bool Eq(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (IsNum(a) && IsNum(b)) return Num(a) == Num(b);
        return a.Equals(b);
    }
    public static long U32(object? v)
    {
        if (v is double d) return (long)((ulong)(long)d & 0xFFFFFFFFUL);
        return (long)((ulong)Num(v) & 0xFFFFFFFFUL);
    }
    public static PyMap AsMap(object? v) => v as PyMap ?? new PyMap();
    public static PyMap ToPyMap(ValMap m)
    {
        PyMap r = new();
        for (int i = 0; i < m.Keys.Count; i++) r.Set(m.Keys[i], m.Get(m.Keys[i]));
        return r;
    }
    public static ValMap ToValMap(PyMap m)
    {
        ValMap r = new();
        for (int i = 0; i < m.Count; i++) r.Set(m.Keys[i], m.Values[i]);
        return r;
    }
    public static List<object?> List(object? v)
    {
        if (v is null) return new List<object?>();
        if (v is string) return new List<object?> { v };
        if (v is System.Runtime.CompilerServices.ITuple tu)
        {
            List<object?> r = new();
            for (int i = 0; i < tu.Length; i++) r.Add(tu[i]);
            return r;
        }
        if (v is IEnumerable<object> eo) return eo.Select(x => (object?)x).ToList();
        if (v is System.Collections.IEnumerable en)
        {
            List<object?> r = new();
            foreach (object? x in en) r.Add(x);
            return r;
        }
        return new List<object?> { v };
    }
    public static object? RuleMember(object? o, string name)
    {
        string alt = name == "cfield" ? "Field" : name == "magic" ? "Magic" : name == "newop" ? "Newop" : name == "xors" ? "Xors" : name;
        object? v = Member(o, alt);
        return v ?? Member(o, name);
    }
    public static object? Member(object? o, string name)
    {
        if (o is null) return null;
        Type t = o.GetType();
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase;
        PropertyInfo? p = t.GetProperty(name, flags);
        if (p is not null) return p.GetValue(o);
        FieldInfo? f = t.GetField(name, flags);
        if (f is not null) return f.GetValue(o);
        if (o is Dictionary<string, object?> d && d.TryGetValue(name, out object? v)) return v;
        if (o is PyMap m) return m.Get(name);
        return null;
    }
    public static byte[] Bytes(object? v)
    {
        if (v is null) return Array.Empty<byte>();
        if (v is byte[] by) return by;
        if (v is string s) return Encoding.Latin1.GetBytes(s);
        if (IsNum(v))
        {
            string text = v is double d
                ? d.ToString("R", CultureInfo.InvariantCulture)
                : Num(v).ToString(CultureInfo.InvariantCulture);
            return Encoding.Latin1.GetBytes(text);
        }
        throw new DecodeError("not a string");
    }
    public static object FromBytes(byte[] b) => Encoding.Latin1.GetString(b);
    public static byte[] Concat(byte[] a, byte[] b)
    {
        byte[] r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r, a.Length);
        return r;
    }
}
