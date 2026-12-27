using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly List<ClassInfo> _allocatedTypeOrder = new();
    private readonly Dictionary<(int, TypeDefinitionHandle), List<ClassInfo>> _dispatchReceivers = new();
    private int _dispatchReceiverCursor;
    private int _dispatchInterfaceVersion;
    private bool _dispatchProvisional;
    private int _boxedEqualityCursor;
    private long _virtualIndexFallbacks;
    private long _genericVirtualCandidatePairs;

    private static (int, TypeDefinitionHandle) DispatchDefinition(ClassInfo cls) =>
        (cls.Module.Index, cls.Handle);

    // Definition identity includes every closed variant of an interface. Exact,
    // variant and array-wrapper dispatch still use their existing resolution rules.
    private List<(int, TypeDefinitionHandle)> ReceiverDefinitions(ClassInfo cls, out bool complete)
    {
        var definitions = new List<(int, TypeDefinitionHandle)>();
        var seen = new HashSet<(int, TypeDefinitionHandle)>();
        for (var b = cls; b is not null; b = b.BaseClass)
            if (seen.Add(DispatchDefinition(b)))
                definitions.Add(DispatchDefinition(b));
        var closure = GetInterfaceClosure(cls);
        complete = ReferenceEquals(cls.InterfaceClosureCache, closure);
        foreach (var itf in closure.Ordered)
            if (seen.Add(DispatchDefinition(itf)))
                definitions.Add(DispatchDefinition(itf));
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

    private List<ClassInfo> DispatchReceivers(ClassInfo owner)
    {
        IndexDispatchReceivers();
        // A pending inherited interface can add another definition when its shape
        // completes. Until then retain the original candidate set and retry indexing.
        if (_dispatchProvisional)
        {
            _virtualIndexFallbacks++;
            return _allocatedTypeOrder.ToList();
        }
        return _dispatchReceivers.TryGetValue(DispatchDefinition(owner), out var receivers)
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
}
