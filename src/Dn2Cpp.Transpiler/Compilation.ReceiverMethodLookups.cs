using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // The incoming Type and the name/signature belong to different IL contexts.
    // Only the closed receiver bound crosses the call or delegate boundary.
    private sealed record ReceiverLookup(List<string> Names, List<int> Flags, RResolved? Types, int Arity);
    private readonly HashSet<(MethodInfo Method, int Offset)> _observedReceiverLookups = new();
    private readonly Dictionary<ClassInfo, List<ReceiverLookup>> _receiverLookups = new();
    private readonly Queue<(ClassInfo Bound, ReceiverLookup Lookup)> _newReceiverLookups = new();
    private int _lookupAllocationCursor;

    private void ObserveReceiverMethodLookup(ReflectionApplication app, RSite site)
    {
        if (site.Api.Name < 0 || site.Api.Target != ReflectionApi.Receiver
            || site.Receiver.TypeParameters is null && !HasRuntimeReceiver(app.Method, app.Summary, site.Receiver)
            || !GetReflectionSummarizer(app.Method.Module).IsCoreCall(site.Token, "Type")
            || !_observedReceiverLookups.Add((app.Method, site.Offset)))
            return;

        var names = LookupNames(Operand(app, site, site.Api.Name), out bool runtimeName);
        if (runtimeName || names is not { Count: > 0 }) return;
        var flags = FlagAlternatives(Operand(app, site, site.Api.Flags), site.Api.DefaultFlags, out bool known);
        if (!known) return;
        var types = site.Api.Types >= 0 ? Operand(app, site, site.Api.Types) : null;
        int arity = site.Api.Arity >= 0 && SingleInt(Operand(app, site, site.Api.Arity)) is long count
            ? (int)count : -1;
        var lookup = new ReceiverLookup(names, flags, types, arity);

        void Observe(MethodInfo source, ReflectionSummary summary, RValue value)
        {
            if (HasRuntimeReceiver(source, summary, value))
                _newReceiverLookups.Enqueue((source.DeclaringClass, lookup));
        }

        Observe(app.Method, app.Summary, site.Receiver);
        if (site.Receiver.TypeParameters is { } parameters)
        {
            void Receive(TypeParameterFlow<MethodInfo>.Input input) =>
                Observe(input.Caller, input.Summary, input.Argument);
            foreach (int position in parameters)
                _typeParameterFlow.Watch(app.Method, position, Receive);
        }
    }

    private static bool HasRuntimeReceiver(MethodInfo source, ReflectionSummary summary, RValue value)
    {
        if (value.Alternatives is null || source.IsStatic || source.DeclaringClass.Handle.IsNil) return false;
        foreach (int id in value.Alternatives)
            if (summary.Terms[id] is { Kind: TermKind.RuntimeThisType } term
                && term.Token == SRME.GetToken(source.DeclaringClass.Handle))
                return true;
        return false;
    }

    private bool ReplayReceiverMethodLookups()
    {
        // Existing lookups see new receivers. New lookups use the same closed
        // class index as virtual dispatch, including allocations seen earlier.
        bool changed = false;
        int end = _allocatedTypeOrder.Count;
        if (_receiverLookups.Count != 0)
            for (int i = _lookupAllocationCursor; i < end; i++)
            {
                var receiver = _allocatedTypeOrder[i];
                for (var owner = receiver; owner is not null; owner = owner.BaseClass)
                    if (_receiverLookups.TryGetValue(owner, out var lookups))
                        foreach (var lookup in lookups)
                            changed |= ApplyReceiverLookup(receiver, lookup);
            }
        _lookupAllocationCursor = end;
        while (_newReceiverLookups.TryDequeue(out var request))
        {
            var (bound, lookup) = request;
            if (bound.IsInterface || bound.IsValueType || bound.FullName == "System.Object"
                || ContainsGenericVar(bound) || ContainsCanonPlaceholder(bound)) continue;
            if (!_receiverLookups.TryGetValue(bound, out var lookups))
                _receiverLookups.Add(bound, lookups = new());
            if (lookups.Contains(lookup)) continue;
            lookups.Add(lookup);
            foreach (var receiver in DispatchReceivers(DispatchLookup(bound)))
                if (BaseChain(receiver).Contains(bound))
                    changed |= ApplyReceiverLookup(receiver, lookup);
        }
        return changed;
    }

    private bool ApplyReceiverLookup(ClassInfo receiver, ReceiverLookup lookup)
    {
        if (receiver.IsValueType || receiver.IsInterface || receiver.IsAbstract
            || ContainsGenericVar(receiver) || ContainsCanonPlaceholder(receiver)) return false;
        // A missing name must be distinguishable from a stripped table. A
        // lookup alone never justifies reaching the selected method bodies.
        NoteReflectionMetadataOwner(receiver);
        foreach (string name in lookup.Names)
            foreach (int flags in lookup.Flags)
                NoteListedRows(SelectMembers(receiver, LookupMemberKind.Method, name, flags, lookup.Types, lookup.Arity));
        return true;
    }
}
