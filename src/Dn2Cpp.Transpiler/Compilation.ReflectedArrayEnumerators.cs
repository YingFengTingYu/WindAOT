using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly HashSet<MethodInfo> _requestedArrayEnumerators = new();
    private readonly HashSet<MethodInfo> _reflectedEnumeratorRequests = new();
    internal readonly Dictionary<ClassInfo, MethodInfo> CalledArrayEnumerators = new();
    internal readonly HashSet<MethodInfo> BoundArrayEnumerators = new();
    private readonly HashSet<string> _allocatedArrayValueElements = new(StringComparer.Ordinal);
    private readonly HashSet<PrimitiveTypeCode> _arrayIntegerKinds = new();
    private int _checkedValueElements;
    private readonly HashSet<string> _allocatedArrayElements = new(StringComparer.Ordinal);
    private readonly List<TypeDesc> _pendingArrayReceivers = new();
    private readonly HashSet<(ClassInfo? Owner, int Depth)> _arrayElementBases = new();
    internal readonly Dictionary<MethodInfo, MethodInfo> ReflectedArrayEnumerators = new();
    private int _checkedArrayEnumeratorRequests;
    private readonly Dictionary<(DispatchKey Family, int Depth), HashSet<ClassInfo>> _arrayInterfaceCandidates = new();
    private int _arrayInterfaceVersion;
    private bool _arrayInterfacesProvisional;

    internal bool IsArrayEnumeratorSlot(MethodInfo slot) =>
        slot.Name == "GetEnumerator" && !slot.IsStatic && slot.IsVirtual && slot.DeclaringClass.IsInterface
        && slot.Module.AssemblyName == "System.Private.CoreLib" && slot.Signature.ParameterTypes.Length == 0
        && slot.DeclaringClass.Context.TypeArgs.Length == 1
        && GenericDefFullName(slot.DeclaringClass) == "System.Collections.Generic.IEnumerable";

    private bool IsClosedArrayEnumeratorSlot(MethodInfo slot)
    {
        if (!IsArrayEnumeratorSlot(slot))
            return false;
        var item = slot.DeclaringClass.Context.TypeArgs[0];
        return item.Kind is TypeKind.Primitive or TypeKind.Class or TypeKind.SZArray or TypeKind.MDArray
            && !ContainsCanonPlaceholder(item) && !ContainsGenericVar(item)
            && !ContainsCanonAny(item) && !CppEmitter.HasSignatureShape(item);
    }

    // Register actual IL calls. Wiring a map on an array for compatibility
    // alone is not a request for another CoreLib enumerator.
    private bool RequestArrayEnumeratorCall(MethodInfo slot)
    {
        if (!IsClosedArrayEnumeratorSlot(slot))
            return false;
        CalledArrayEnumerators.TryAdd(slot.DeclaringClass, slot);
        _requestedArrayEnumerators.Add(slot);
        return true;
    }

    internal static string ArrayCursorEntry(ClassInfo itf) => "szcursor_" + itf.CppTypeInfoName;

    internal static bool CanUseIntegerArrayAlias(TypeDesc element) => ReducedArrayInteger(element) is not null;

    internal MethodInfo? ReflectedArrayEnumerator(MethodInfo method) =>
        _reflectedEnumeratorRequests.Contains(method) ? ReflectedArrayEnumerators.GetValueOrDefault(method) : null;

    private static (TypeDesc Element, int Depth) ArrayLeaf(TypeDesc element)
    {
        int depth = 0;
        while (element.Kind == TypeKind.SZArray)
        {
            element = element.Element!;
            depth++;
        }
        return (element, depth);
    }

    private void IndexArrayInterfaces(ClassInfo source, int depth)
    {
        void Consider(ClassInfo have)
        {
            if (_arrayInterfaceCandidates.TryGetValue((DispatchDefinition(have), depth), out var candidates))
                candidates.Add(have);
        }
        if (source.IsInterface) Consider(source);
        var closure = GetInterfaceClosure(source);
        _arrayInterfacesProvisional |= !ReferenceEquals(closure, source.InterfaceClosureCache);
        foreach (var itf in closure.Ordered) Consider(itf);
    }

    // Index only real allocation sites. Keep the jagged depth when walking
    // already known bases. Do not allocate variant interfaces to search for a
    // possible match. The null owner denotes Object at that depth.
    private void IndexArrayReceivers()
    {
        // Look only for requested interface definitions, including a variant
        // definition implemented by an element's base class. A new family or
        // a changed interface closure needs the previously seen sources too.
        bool revisit = _arrayInterfacesProvisional || _arrayInterfaceVersion != _interfaceClosureVersion;
        foreach (var request in _requestedArrayEnumerators)
        {
            var (leaf, depth) = ArrayLeaf(request.DeclaringClass.Context.TypeArgs[0]);
            if (leaf.Class is not { IsInterface: true } itf) continue;
            var key = (DispatchDefinition(itf), depth);
            if (!_arrayInterfaceCandidates.ContainsKey(key))
            {
                _arrayInterfaceCandidates.Add(key, new());
                revisit = true;
            }
        }
        _arrayInterfacesProvisional = false;
        _arrayInterfaceVersion = _interfaceClosureVersion;
        if (revisit && _arrayInterfaceCandidates.Count > 0)
            foreach (var (source, depth) in _arrayElementBases)
                if (source is not null) IndexArrayInterfaces(source, depth);
        // A class or one of its ancestors may still have a pending generic
        // shape. Keep that source for the next drain. Its allocation key is
        // already interned, so observing it again would not enqueue it again.
        int retry = 0;
        for (int i = 0; i < _pendingArrayReceivers.Count; i++)
        {
            var element = _pendingArrayReceivers[i];
            var current = element;
            bool incomplete = false;
            for (int depth = 0; IsReferenceArg(current); depth++)
            {
                var cls = current.IsString ? FindClassByFullName("System.String")
                    : current.Kind is TypeKind.SZArray or TypeKind.MDArray
                        ? FindClassByFullName("System.Array") : current.Class;
                if (cls is { ShapeReady: false })
                {
                    incomplete = true;
                    break;
                }
                _arrayElementBases.Add((null, depth));
                for (var c = cls; c is not null; c = c.BaseClass)
                {
                    if (!c.ShapeReady)
                    {
                        incomplete = true;
                        break;
                    }
                    if (_arrayElementBases.Add((c, depth)) && _arrayInterfaceCandidates.Count > 0)
                        IndexArrayInterfaces(c, depth);
                }
                if (current.Kind != TypeKind.SZArray) break;
                current = current.Element!;
            }
            if (incomplete) _pendingArrayReceivers[retry++] = element;
        }
        _pendingArrayReceivers.RemoveRange(retry, _pendingArrayReceivers.Count - retry);
    }

    private bool HasArrayReceiver(TypeDesc element)
    {
        if (element.Class is { ShapeReady: false }) return false;
        if (!IsReferenceArg(element))
            return _allocatedArrayValueElements.Contains(ArrayElemMangle(element))
                || ReducedArrayInteger(element) is { } code && _arrayIntegerKinds.Contains(code);
        if (_allocatedArrayElements.Contains(ArrayElemMangle(element))) return true;
        var (leaf, depth) = ArrayLeaf(element);
        if (leaf.IsObject) return _arrayElementBases.Contains((null, depth));
        if (leaf.Class is not { } target) return false;
        if (_arrayElementBases.Contains((target, depth))) return true;
        if (!target.IsInterface || !_arrayInterfaceCandidates.TryGetValue((DispatchDefinition(target), depth), out var candidates))
            return false;
        if (candidates.Contains(target)) return true;
        int mask = GenericVarianceMask(target);
        return mask != 0 && candidates.Any(have => VariantMatches(have, target, mask));
    }

    // Only select a requested IEnumerable<T>.GetEnumerator on a
    // known compatible vector. Its enumerator closes over the
    // requested T including when a derived array served the request.
    // CoreLib's own IL implements both the empty singleton and fresh cursors.
    internal void ReachReflectedArrayEnumerators()
    {
        if (_requestedArrayEnumerators.Count == ReflectedArrayEnumerators.Count
            || _allocatedArrayElements.Count == 0 && _allocatedArrayValueElements.Count == 0
            || _pendingArrayReceivers.Count == 0 && _checkedArrayEnumeratorRequests == _requestedArrayEnumerators.Count
                && _checkedValueElements == _allocatedArrayValueElements.Count
                && !_arrayInterfacesProvisional && _arrayInterfaceVersion == _interfaceClosureVersion)
            return;
        IndexArrayReceivers();
        _checkedValueElements = _allocatedArrayValueElements.Count;
        _checkedArrayEnumeratorRequests = _requestedArrayEnumerators.Count;
        foreach (var decl in _requestedArrayEnumerators.ToList())
        {
            if (ReflectedArrayEnumerators.ContainsKey(decl))
                continue;
            var elem = decl.DeclaringClass.Context.TypeArgs[0];
            if (!HasArrayReceiver(elem))
                continue;
            if (FindClassByFullName("System.SZArrayHelper") is not { } helper || helper.Module != decl.Module
                || IsBoundedMethod(helper.FullName, "GetEnumerator"))
                continue;
            helper.EnsureMembers();
            foreach (var handle in helper.Module.Reader.GetTypeDefinition(helper.Handle).GetMethods())
            {
                var definition = helper.Module.Reader.GetMethodDefinition(handle);
                if (!helper.Module.Reader.StringComparer.Equals(definition.Name, "GetEnumerator")
                    || definition.GetGenericParameters().Count != 1)
                    continue;
                var method = InstantiateMethodOnClass(helper, helper.Module, handle, new[] { elem });
                method.EnsureSignature();
                if (method.IsStatic || method.Signature.ParameterTypes.Length != 0 || method.Rva == 0
                    || !SameTypeArg(method.Signature.ReturnType, decl.Signature.ReturnType))
                    continue;
                ReflectedArrayEnumerators.Add(decl, method);
                // Reflection validates and resolves the interface slot before
                // entering the typed invoker. An equivalent integer array may
                // be the only actual receiver of a request for this element.
                if (_reflectedEnumeratorRequests.Contains(decl) && ReducedArrayInteger(elem) is not null)
                    NoteArrayEnumerableElement(elem);
                NoteReferencedType(helper);
                Reach(method);
                DrainReachability();
                break;
            }
        }
    }
}
