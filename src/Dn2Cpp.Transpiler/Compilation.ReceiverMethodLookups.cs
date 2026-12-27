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
    private readonly Dictionary<(string Name, int Flags), HashSet<ClassInfo>> _namedReceiverQueries = new();

    internal IReadOnlyDictionary<(string Name, int Flags), HashSet<ClassInfo>> NamedReceiverQueries => _namedReceiverQueries;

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
        if (TryKeepReceiverDeclarations(receiver, lookup))
        {
            NoteReflectionMetadataOwner(receiver, identityOnly: true);
            return true;
        }
        // A missing name must be distinguishable from a stripped table. A
        // lookup alone never justifies reaching the selected method bodies.
        NoteReflectionMetadataOwner(receiver);
        foreach (string name in lookup.Names)
            foreach (int flags in lookup.Flags)
                NoteListedRows(SelectMembers(receiver, LookupMemberKind.Method, name, flags, lookup.Types, lookup.Arity));
        return true;
    }

    private bool TryKeepReceiverDeclarations(ClassInfo receiver, ReceiverLookup lookup)
    {
        const int allowed = ReflectionApis.Instance | ReflectionApis.Public | ReflectionApis.NonPublic
            | ReflectionApis.DeclaredOnly;
        if (_reflectionTrimLevel != ReflectionTrimLevel.Aggressive || _hotUpdateBase
            || lookup.Flags is not [var flags] || (flags & ~allowed) != 0 || (flags & ReflectionApis.Instance) == 0
            || lookup.Names is not [var name] || name.Length == 0 || name.Contains('\0') || name.Any(char.IsSurrogate)
            || CoreIntrinsics.IsObjectMemberRowName(name))
            return false;

        var key = (name, flags);
        if (!_namedReceiverQueries.TryGetValue(key, out var receivers))
            _namedReceiverQueries.Add(key, receivers = new());
        if (receivers.Contains(receiver)) return true;

        // Only skip levels with no matching declaration. Keep complete owners
        // for hits so subsequent GetBaseDefinition and inherited attribute
        // walks can still inspect the intermediate overrides. Account for all
        // overloads, since the run-time check does not compare parameter types.
        for (var c = receiver; c is not null; c = c.BaseClass)
        {
            if (c.Module.AssemblyName == "System.Private.CoreLib" && c.FullName == "System.Object") break;
            if (c.Module.IsTargetFramework || c.IsDelegate || c.Handle.IsNil || c.GenericArity != 0
                || CoreIntrinsics.RuntimeOwnsTypeInfo(c) || CoreIntrinsics.IsIntrinsicType(c.FullName))
                return false;
            // Slot hiding precedes name matching in the runtime. An explicit
            // class override can therefore affect a query for another name.
            foreach (var (declaration, body) in c.ExplicitInterfaceImpls)
            {
                if (declaration.DeclaringClass.IsInterface || declaration.Name != name || body.Name == name) continue;
                NoteReflectionMetadataOwner(c);
                ListReflectionRow(body);
            }
            var methods = SelectMembers(c, LookupMemberKind.Method, name,
                flags | ReflectionApis.DeclaredOnly, null, -1);
            if (methods.Count == 0) continue;
            if (methods.Any(e => e.Method is not { } m || m.Handle.IsNil
                    || m.Context.MethodArgs.Length != 0 || GenericParameterCount(m) != 0))
                return false;
            NoteReflectionMetadataOwner(c);
            NoteListedRows(methods);
        }
        receivers.Add(receiver);
        return true;
    }
}
