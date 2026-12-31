using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly List<ClassInfo> _allocatedTypeOrder = new();
    private readonly Dictionary<DispatchKey, List<int>> _dispatchReceivers = new();
    private int _dispatchReceiverCursor;
    private int _dispatchInterfaceVersion;
    private bool _dispatchProvisional;
    private int _boxedEqualityCursor;
    private long _virtualIndexFallbacks;
    private long _genericVirtualCandidatePairs;
    private readonly HashSet<MethodInfo> _receiverCalls = new();

    // NativeAOT's TentativeInstanceMethodNode depends on a constructed owner.
    // A callvirt on a reference class checks this before entering the body.
    // A direct call, a function pointer and an explicit root can all reach
    // that body independently. Keep their unconditional edges.
    private bool DeferReceiverCall(MethodInfo target)
    {
        var owner = target.DeclaringClass;
        if (_hotUpdatePosture || ReflectionMembers == ReflectionMemberPolicy.Default
            || _backend is not ConsoleBackend || !IsUserModule(owner.Module)
            || target.IsStatic || target.IsAbstract || target.Rva == 0 || target.Handle.IsNil
            || owner.IsInterface || owner.IsValueType || owner.IsDelegate || owner.IsIntrinsicType
            || owner.IntrinsicCppName is not null || owner.Handle.IsNil || owner.FullName == "<Module>"
            || owner.GenericArity != 0 || target.Context.MethodArgs.Length != 0
            || target.Name == ".ctor" || target.InlineCppBody is not null || Reachable.Contains(target))
            return false;

        // The ordinary slot use below already reaches each allocated receiver's
        // actual override, including an inherited implementation.
        if (target.IsVirtual) return target.VtableSlot >= 0;
        if (_receiverCalls.Add(target))
        {
            var lookup = DispatchLookup(owner);
            if (_dependencyGraph.UseSlot(lookup, target))
                foreach (var receiver in DispatchReceivers(lookup))
                    if (DerivesFromOrIs(receiver, owner))
                    {
                        Reach(target);
                        break;
                    }
        }
        return true;
    }

    internal bool IsUnallocatedReceiverCall(MethodInfo target) =>
        _receiverCalls.Contains(target) && !Reachable.Contains(target);

    // A closed, ordinary application class can match isinst only when it or
    // one of its subclasses is constructed. Keep the producer (including
    // side effects) and defer just the successful arm. The dispatch graph
    // indexes every base of a newly allocated class.
    internal bool DeferInstanceTest(MethodInfo caller, int token)
    {
        if (Phase != EmitPhase.Discovery || _dependencyGraph.ActiveImporter != caller
            || _hotUpdatePosture || ReflectionMembers == ReflectionMemberPolicy.Default
            || _backend is not ConsoleBackend || !IsUserModule(caller.Module)
            || caller.IsRuntimeAsync || caller.Context.TypeArgs.Length != 0
            || caller.Context.MethodArgs.Length != 0 || (uint)token >> 24 != 0x02)
            return false;
        var handle = (TypeDefinitionHandle)System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(token);
        if (!caller.Module.ClassMap.TryGetValue(handle, out var target)
            || target.GenericArity != 0 || target.IsInterface || target.IsValueType
            || target.IsDelegate || target.IsIntrinsicType || target.IntrinsicCppName is not null)
            return false;
        return _dependencyGraph.WatchReceiver(DispatchDefinition(target), caller);
    }

    private enum ReceiverGroup : byte
    {
        Type, ReferenceArgument, ReferenceArray, ObjectArray, ArrayArgument, CovariantBase, UnknownBase,
    }

    private readonly record struct DispatchKey(int Module, TypeDefinitionHandle Handle, ClassInfo? Exact,
        ReceiverGroup Group = ReceiverGroup.Type);
    private readonly record struct DispatchQuery(DispatchKey Primary, DispatchKey? Additional = null);

    private static DispatchKey DispatchDefinition(ClassInfo cls) => new(cls.Module.Index, cls.Handle, null);

    // A class slot can only be inherited through that exact closed base. Keep
    // definition lookup for class GVMs, which can target runtime template levels.
    // Reference arrays have an additional erased/covariant path even for the
    // invariant IList<T> and ICollection<T> interfaces implemented by the adapter.
    private DispatchQuery DispatchLookup(ClassInfo owner, bool generic = false)
    {
        var family = DispatchDefinition(owner);
        if (owner.Context.TypeArgs.Length == 0 || owner.Handle.IsNil || generic && !owner.IsInterface)
            return new(family);
        var exact = family with { Exact = owner };
        if (!owner.IsInterface) return new(exact);
        int variance = GenericVarianceMask(owner);
        bool array = !generic && GenericDefFullName(owner) is
            "System.Collections.Generic.IList" or "System.Collections.Generic.ICollection"
            or "System.Collections.Generic.IReadOnlyList" or "System.Collections.Generic.IReadOnlyCollection"
            or "System.Collections.Generic.IEnumerable" or "System.Collections.Generic.IEnumerator";
        if (variance == 0 && !array) return new(exact);
        if (owner.Context.TypeArgs is not [var argument]) return new(family);

        // Variance cannot convert value arguments. Covariance into a sealed
        // reference type can only match that same type. A delegate or array
        // can itself be variant, and a contravariant slot can accept a base.
        if (argument.Class is { ShapeReady: false }) return new(family);
        // RefAssignable treats canonical placeholders as exact matches, and
        // ReachArrayWrapperItfImpl never crosses a placeholder boundary.
        if (!IsReferenceArg(argument)) return new(exact);
        // A conversion *to* an array in RefAssignable requires another
        // array. Keep every rank and element type for the exact resolver,
        // including reduced integer elements and nested covariance. The
        // erased SZArrayEnumerable<object> adapter is indexed separately
        // from the argument it physically implements. This implication does
        // not hold in reverse for a contravariant request.
        if (variance is 0 or VarianceCovariant && argument.Kind is TypeKind.SZArray or TypeKind.MDArray)
            return new(exact, family with { Group = ReceiverGroup.ArrayArgument });
        if (variance != VarianceContravariant &&
            (argument.IsString || argument.Class is { IsSealed: true, IsDelegate: false, IsInterface: false }))
            return array ? new(exact, family with { Group = ReceiverGroup.ObjectArray }) : new(exact);
        if (variance == 0)
            return new(exact, family with { Group = ReceiverGroup.ReferenceArray });
        if (variance == VarianceCovariant &&
            argument.Class is { IsInterface: false, IsDelegate: false, FullName: not "System.Object" } target)
            return new(family with { Group = ReceiverGroup.CovariantBase, Exact = target },
                family with { Group = ReceiverGroup.UnknownBase });
        // Reference variance never accepts a value-type argument. Leave
        // interface inheritance, nested variance and contravariance to the
        // full resolver after this inexpensive partition.
        return new(family with { Group = ReceiverGroup.ReferenceArgument });
    }

    private List<DispatchKey> ReceiverDefinitions(ClassInfo cls, out bool complete)
    {
        var definitions = new List<DispatchKey>();
        var seen = new HashSet<DispatchKey>();
        bool referenceArray = cls.Context.TypeArgs is [var elem] && (IsReferenceArg(elem) || elem.Class is { ShapeReady: false })
            && GenericDefFullName(cls) == "Dn2Cpp.Runtime.SZArrayEnumerable";
        bool objectArray = referenceArray && cls.Context.TypeArgs[0].IsObject;
        bool servesArrayArgument = referenceArray && (objectArray
            || cls.Context.TypeArgs[0].Kind is TypeKind.SZArray or TypeKind.MDArray);
        void Add(DispatchKey key)
        {
            if (seen.Add(key)) definitions.Add(key);
        }
        void Index(ClassInfo owner)
        {
            var family = DispatchDefinition(owner);
            Add(family);
            if (owner.Context.TypeArgs.Length == 0) return;
            Add(family with { Exact = owner });
            if (!owner.IsInterface || owner.Context.TypeArgs is not [var arg]) return;
            if (referenceArray) Add(family with { Group = ReceiverGroup.ReferenceArray });
            if (objectArray) Add(family with { Group = ReceiverGroup.ObjectArray });
            if (servesArrayArgument || arg.Kind is TypeKind.SZArray or TypeKind.MDArray)
                Add(family with { Group = ReceiverGroup.ArrayArgument });
            if (!IsReferenceArg(arg) && arg.Class is not { ShapeReady: false }) return;
            int variance = GenericVarianceMask(owner);
            if (variance == 0) return;
            Add(family with { Group = ReceiverGroup.ReferenceArgument });
            if (variance != VarianceCovariant) return;

            // Only a real class hierarchy proves which non-sealed base
            // requests can match. Keep an extra candidate for opaque
            // arguments, unfinished chains and the erased object adapter.
            if (arg.Class == null || objectArray)
            {
                Add(family with { Group = ReceiverGroup.UnknownBase });
                return;
            }
            for (var level = arg.Class; level is not null; level = level.BaseClass)
            {
                if (!level.ShapeReady)
                {
                    Add(family with { Group = ReceiverGroup.UnknownBase });
                    break;
                }
                if (!level.IsSealed && !level.IsInterface && !level.IsDelegate && level.FullName != "System.Object")
                    Add(family with { Group = ReceiverGroup.CovariantBase, Exact = level });
            }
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
            int index = _dispatchReceiverCursor++;
            var cls = _allocatedTypeOrder[index];
            var definitions = ReceiverDefinitions(cls, out bool complete);
            _dispatchProvisional |= !complete;
            foreach (var definition in definitions)
            {
                if (!_dispatchReceivers.TryGetValue(definition, out var receivers))
                    _dispatchReceivers.Add(definition, receivers = new List<int>());
                receivers.Add(index);
            }
        }
    }

    private List<ClassInfo> DispatchReceivers(DispatchQuery lookup)
    {
        IndexDispatchReceivers();
        // A pending inherited interface can add another definition when its shape
        // completes. Until then retain the original candidate set and retry indexing.
        if (_dispatchProvisional)
        {
            _virtualIndexFallbacks++;
            return _allocatedTypeOrder.ToList();
        }
        var direct = _dispatchReceivers.GetValueOrDefault(lookup.Primary);
        var additional = lookup.Additional is { } extra ? _dispatchReceivers.GetValueOrDefault(extra) : null;
        int count = direct?.Count ?? 0, others = additional?.Count ?? 0;
        var result = new List<ClassInfo>(count + others);
        // Both lists are sorted by allocation order. Preserve it on the slow
        // path as well, independent of which edge satisfied the condition.
        int i = 0, j = 0;
        while (i < count || j < others)
        {
            int x = i < count ? direct![i] : int.MaxValue;
            int y = j < others ? additional![j] : int.MaxValue;
            if (x <= y) i++;
            if (x >= y) j++;
            result.Add(_allocatedTypeOrder[Math.Min(x, y)]);
        }
        return result;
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
        var ordered = receivers.Select(i => _allocatedTypeOrder[i]).ToList();
        ordered.Sort(ClassInfo.CompareByOrder);
        return ordered;
    }

    private void DispatchConstructedReceiver(ClassInfo cls)
    {
        var definitions = ReceiverDefinitions(cls, out bool complete);
        if (!complete) _virtualIndexFallbacks++;
        int last = -1;
        foreach (var use in _dependencyGraph.Construct(cls, definitions, complete))
        {
            // A single receiver can implement both the primary and the
            // additional bucket. Construct sorts both by registration order.
            if (use.Order == last) continue;
            last = use.Order;
            if (use.Generic is { } gvm)
                ReachGvmImpl(gvm, cls);
            else if (_receiverCalls.Contains(use.Method))
            {
                if (DerivesFromOrIs(cls, use.Method.DeclaringClass))
                    Reach(use.Method);
            }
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
        int UnionCount(DispatchQuery query)
        {
            if (_dispatchProvisional || query.Additional is not { } extra
                || !_dispatchReceivers.TryGetValue(extra, out var b)) return Count(query.Primary);
            if (!_dispatchReceivers.TryGetValue(query.Primary, out var a)) return b.Count;
            if (a.Count > b.Count) (a, b) = (b, a);
            int result = b.Count;
            foreach (int index in a)
                if (b.BinarySearch(index) < 0) result++;
            return result;
        }
        foreach (var use in _dependencyGraph.Uses)
        {
            bool generic = use.Generic != null;
            var owner = use.Generic?.Decl ?? use.Method.DeclaringClass;
            var key = (owner.Module.AssemblyName, owner.Handle.IsNil ? owner.FullName : GenericDefFullName(owner),
                System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(owner.Handle), generic);
            var row = rows.GetValueOrDefault(key);
            var query = DispatchLookup(owner, generic);
            int matched = UnionCount(query);
            rows[key] = (row.Uses + 1, row.Full + Count(DispatchDefinition(owner)), row.Indexed + matched);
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
