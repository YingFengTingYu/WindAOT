using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly List<ClassInfo> _allocatedTypeOrder = new();
    private readonly Dictionary<DispatchKey, List<ClassInfo>> _dispatchReceivers = new();
    private int _dispatchReceiverCursor;
    private int _dispatchInterfaceVersion;
    private bool _dispatchProvisional;
    private int _boxedEqualityCursor;
    private long _virtualIndexFallbacks;
    private long _genericVirtualCandidatePairs;

    private readonly record struct DispatchKey(int Module, TypeDefinitionHandle Handle, ClassInfo? Exact);

    private static DispatchKey DispatchDefinition(ClassInfo cls) => new(cls.Module.Index, cls.Handle, null);

    // A class slot can only be inherited through that exact closed base. Keep
    // definition lookup for class GVMs, which can target runtime template levels.
    // Reference arrays have an additional erased/covariant path even for the
    // invariant IList<T> and ICollection<T> interfaces implemented by the adapter.
    private DispatchKey DispatchLookup(ClassInfo owner, bool generic = false)
    {
        if (owner.Context.TypeArgs.Length == 0 || owner.Handle.IsNil || generic && !owner.IsInterface
            || owner.IsInterface && (GenericVarianceMask(owner) != 0 || GenericDefFullName(owner) is
                "System.Collections.Generic.IList" or "System.Collections.Generic.ICollection"
                or "System.Collections.Generic.IReadOnlyList" or "System.Collections.Generic.IReadOnlyCollection"
                or "System.Collections.Generic.IEnumerable" or "System.Collections.Generic.IEnumerator"))
            return DispatchDefinition(owner);
        return new(owner.Module.Index, owner.Handle, owner);
    }

    private List<DispatchKey> ReceiverDefinitions(ClassInfo cls, out bool complete)
    {
        var definitions = new List<DispatchKey>();
        var seen = new HashSet<DispatchKey>();
        void Index(ClassInfo owner)
        {
            var family = DispatchDefinition(owner);
            if (seen.Add(family)) definitions.Add(family);
            var exact = DispatchLookup(owner);
            if (exact.Exact != null && seen.Add(exact)) definitions.Add(exact);
        }
        for (var b = cls; b is not null; b = b.BaseClass)
            Index(b);
        var closure = GetInterfaceClosure(cls);
        complete = ReferenceEquals(cls.InterfaceClosureCache, closure);
        foreach (var itf in closure.Ordered) Index(itf);
        return definitions;
    }

    private void IndexDispatchReceivers()
    {
        // A comparer can gain an interface after allocation; descendants inherit it.
        if (_dispatchProvisional || _dispatchInterfaceVersion != _interfaceClosureVersion)
        {
            _dispatchReceivers.Clear();
            _dispatchReceiverCursor = 0;
            _dispatchInterfaceVersion = _interfaceClosureVersion;
            _dispatchProvisional = false;
        }
        while (_dispatchReceiverCursor < _allocatedTypeOrder.Count)
        {
            var cls = _allocatedTypeOrder[_dispatchReceiverCursor++];
            var definitions = ReceiverDefinitions(cls, out bool complete);
            _dispatchProvisional |= !complete;
            foreach (var definition in definitions)
            {
                if (!_dispatchReceivers.TryGetValue(definition, out var receivers))
                    _dispatchReceivers.Add(definition, receivers = new List<ClassInfo>());
                receivers.Add(cls);
            }
        }
    }

    private List<ClassInfo> DispatchReceivers(DispatchKey lookup)
    {
        IndexDispatchReceivers();
        // A pending inherited interface can add another definition when its shape
        // completes. Until then retain the original candidate set and retry indexing.
        if (_dispatchProvisional)
        {
            _virtualIndexFallbacks++;
            return _allocatedTypeOrder.ToList();
        }
        return _dispatchReceivers.TryGetValue(lookup, out var receivers)
            ? receivers.ToList() : new List<ClassInfo>();
    }

    // The reachability walk can fall back to every allocation while the index
    // is provisional. A direct-call optimization needs a small, complete set.
    internal List<ClassInfo>? SmallDispatchReceivers(MethodInfo declaration)
    {
        if (Phase != EmitPhase.Emission || !_usedVirtualDecls.Contains(declaration) || _dispatchProvisional)
            return null;
        IndexDispatchReceivers();
        if (_dispatchProvisional
            || !_dispatchReceivers.TryGetValue(DispatchDefinition(declaration.DeclaringClass), out var receivers)
            || receivers.Count is < 1 or > 3)
            return null;
        var ordered = receivers.ToList();
        ordered.Sort(ClassInfo.CompareByOrder);
        return ordered;
    }

    private void DispatchConstructedReceiver(ClassInfo cls)
    {
        var definitions = ReceiverDefinitions(cls, out bool complete);
        if (!complete) _virtualIndexFallbacks++;
        foreach (var use in _dependencyGraph.Construct(cls, definitions, complete))
        {
            if (use.Generic is { } gvm)
                ReachGvmImpl(gvm, cls);
            else
                ReachVirtualImpl(cls, use.Method);
        }
    }

    // Count the final join by definition without materializing the pairs.
    // During discovery the exact resolvers can run more than once per pair.
    internal void WriteDispatchReport(string directory)
    {
        IndexDispatchReceivers();
        var rows = new Dictionary<(string Assembly, string Name, int Token, bool Generic), (int Uses, long Full, long Indexed)>();
        int Count(DispatchKey key) => _dispatchProvisional ? _allocatedTypeOrder.Count
            : _dispatchReceivers.TryGetValue(key, out var values) ? values.Count : 0;
        foreach (var use in _dependencyGraph.Uses)
        {
            bool generic = use.Generic != null;
            var owner = use.Generic?.Decl ?? use.Method.DeclaringClass;
            var key = (owner.Module.AssemblyName, owner.Handle.IsNil ? owner.FullName : GenericDefFullName(owner),
                System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(owner.Handle), generic);
            var row = rows.GetValueOrDefault(key);
            rows[key] = (row.Uses + 1, row.Full + Count(DispatchDefinition(owner)),
                row.Indexed + Count(DispatchLookup(owner, generic)));
        }
        var report = new System.Text.StringBuilder();
        report.AppendLine("assembly\ttype\ttoken\tkind\tslots\tdefinitionPairs\tindexedPairs");
        foreach (var (key, row) in rows.OrderByDescending(p => p.Value.Indexed)
            .ThenBy(p => p.Key.Assembly, StringComparer.Ordinal).ThenBy(p => p.Key.Token)
            .ThenBy(p => p.Key.Name, StringComparer.Ordinal).ThenBy(p => p.Key.Generic))
        {
            var name = key.Name.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            report.AppendLine($"{key.Assembly}\t{name}\t{key.Token:x8}\t{(key.Generic ? "gvm" : "virtual")}\t{row.Uses}\t{row.Full}\t{row.Indexed}");
        }
        File.WriteAllText(Path.Combine(directory, "s0-dispatch.tsv"), report.ToString());
    }
}
