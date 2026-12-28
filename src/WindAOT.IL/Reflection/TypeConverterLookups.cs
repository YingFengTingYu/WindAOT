namespace Dn2Cpp;

// A Type can cross a virtual property or cache between typeof(T) and
// TypeDescriptor.GetConverter. Only an unresolved application lookup needs
// the fallback. Pair it with closed type tokens in reachable application IL,
// in either discovery order, without admitting every model or attribute.
internal sealed class TypeConverterLookups<TOwner> where TOwner : class
{
    private readonly HashSet<TOwner> _seen = new();
    private readonly List<TOwner> _pending = new();
    private Action<TOwner>? _select;

    internal void NoteTypeToken(TOwner type)
    {
        if (!_seen.Add(type)) return;
        if (_select is null) _pending.Add(type);
        else _select(type);
    }

    internal void NoteUnknownLookup(Action<TOwner> select)
    {
        if (_select is not null) return;
        _select = select;
        foreach (var type in _pending) select(type);
        _pending.Clear();
    }
}
