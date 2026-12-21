namespace MoonVeil.Core;

public sealed class PyList : List<object>
{
    public PyList() { }
    public PyList(IEnumerable<object> items) : base(items) { }
}

public sealed class PyMap
{
    private readonly List<object> _keys = new();
    private readonly List<object> _values = new();

    public int Count => _keys.Count;
    public IReadOnlyList<object> Keys => _keys;
    public IReadOnlyList<object> Values => _values;

    private static bool Same(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a is string x && b is string y) return x == y;
        if (a is bool && b is bool) return (bool)a == (bool)b;
        if (a is long la && b is long lb) return la == lb;
        if (a is double da && b is double db) return da == db;
        if (a is long && b is double || a is double && b is long) return Convert.ToDouble(a) == Convert.ToDouble(b);
        return false;
    }

    public object? Get(object key)
    {
        for (int i = 0; i < _keys.Count; i++) if (Same(_keys[i], key)) return _values[i];
        return null;
    }

    public bool TryGet(object key, out object? value)
    {
        for (int i = 0; i < _keys.Count; i++)
            if (Same(_keys[i], key)) { value = _values[i]; return true; }
        value = null;
        return false;
    }

    public bool Has(object key)
    {
        for (int i = 0; i < _keys.Count; i++) if (Same(_keys[i], key)) return true;
        return false;
    }

    public void Set(object key, object? value)
    {
        for (int i = 0; i < _keys.Count; i++)
            if (Same(_keys[i], key)) { _values[i] = value!; return; }
        _keys.Add(key);
        _values.Add(value!);
    }

    public void Remove(object key)
    {
        for (int i = 0; i < _keys.Count; i++)
            if (Same(_keys[i], key)) { _keys.RemoveAt(i); _values.RemoveAt(i); return; }
    }
}
