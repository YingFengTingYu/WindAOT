using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly HashSet<TypeDesc> _arraySearchSeenTypes = new();
    private readonly HashSet<ClassInfo> _arraySearchCandidateClasses = new();
    private IReadOnlyList<TypeDesc> _arraySearchSelectedTypes = Array.Empty<TypeDesc>();
    private int _arraySearchCandidateVersion;
    private int _arraySearchSelectedVersion = -1;
    private int _arraySearchArrayTypesScanned;
    private int _arraySearchMdTypesScanned;
    private int _arraySearchAllocatedTypesScanned;
    private bool _arraySearchRuntimeFactoryUsed;
    private bool _unknownArrayFactoryElement;
    private readonly HashSet<ClassInfo> _arrayFactoryElements = new();
    private readonly HashSet<ClassInfo> _arrayTokenElements = new();
    private readonly HashSet<ClassInfo> _arrayDictionaryElements = new();

    // A value vector needs its own layout. An ldtoken of T[] or a newarr
    // supplies a constructed array. A dictionary argument alone can supply
    // a handle for T[], while a Type for T alone supplies neither.
    private void NoteArrayToken(TypeDesc? type, bool dictionary)
    {
        if (ReflectionMembers != ReflectionMemberPolicy.Default
            && type is { Kind: TypeKind.SZArray, Element.Class: { } cls } && cls.Module == AppModule)
            (dictionary ? _arrayDictionaryElements : _arrayTokenElements).Add(cls);
    }

    internal (bool MissingHandle, bool Unallocated) ValueVectorRestrictions(ClassInfo cls)
    {
        if (ReflectionMembers == ReflectionMemberPolicy.Default || cls.Module != AppModule
            || !cls.IsValueType || cls.IsEnum || cls.IsByRefLike || cls.Handle.IsNil
            || ContainsCanonPlaceholder(cls) || ContainsGenericVar(cls) || _arrayTokenElements.Contains(cls)
            || _allocatedArrayValueElements.Contains(ArrayElemMangle(TypeDesc.MakeClass(cls))))
            return default;
        return (!_arrayDictionaryElements.Contains(cls), true);
    }

    private bool _runtimeHandleBoxUsed;
    private bool _structuralArrayDispatchUsed;
    private bool _unknownArraySearchReceiver;
    private bool _unknownArrayReadReceiver;
    private readonly HashSet<ClassInfo> _createdArrayValues = new();
    private readonly HashSet<(Module Module, TypeDefinitionHandle Type)> _arrayReadFamilies = new();
    private readonly HashSet<ClassInfo> _requestedArrayBoxes = new();
    private readonly Queue<ClassInfo> _pendingArrayBoxes = new();
    private readonly HashSet<TypeDesc> _finiteArraySearchElements = new();
    private bool BoxesRuntimeLayouts =>
        _runtimeHandleBoxUsed || _structuralArrayDispatchUsed && _arraySearchRuntimeFactoryUsed
        || _unknownArrayReadReceiver && _unknownArrayFactoryElement;
    internal bool NeedsRuntimeArrayLayoutClosure =>
        _unknownArraySearchReceiver || BoxesRuntimeLayouts || (_runtimeArrayInitialize && _arraySearchRuntimeFactoryUsed);

    // A search without a call site (a replayed body) has no receiver to constrain.
    private void NoteNonGenericArraySearch(MethodInfo? method, int offset)
    {
        _nonGenericArrayEqualityDispatched = true;
        if (_unknownArraySearchReceiver)
            return;
        if (KnownArrayElements(method, offset, true) is { } elements)
        {
            foreach (var element in elements)
                if (element.Kind == TypeKind.Class)
                    _finiteArraySearchElements.Add(element);
        }
        else
            _unknownArraySearchReceiver = true;
    }

    // GetValue returns an object. The runtime boxes a value payload even when
    // no box instruction occurs in IL. A SetValue call only consumes a value.
    private void NoteArrayRead(MethodInfo? method, int offset)
    {
        if (KnownArrayElements(method, offset, false) is { } elements)
        {
            foreach (var element in elements)
            {
                if (ContainsCanonPlaceholder(element) || ContainsGenericVar(element))
                {
                    // Scanning a shared body still identifies the declaration of
                    // S<T>[] even though its T is a placeholder. Never allocate a
                    // placeholder. Match actual constructions in either order.
                    var family = (NullableUnderlying(element) ?? element).Class!;
                    if (_arrayReadFamilies.Add((family.Module, family.Handle)))
                        foreach (var c in _createdArrayValues)
                            if (c.Module == family.Module && c.Handle == family.Handle)
                                RequestArrayBox(c);
                }
                else
                    NoteCreatedValueArray(element, read: true);
            }
        }
        else if (!_unknownArrayReadReceiver)
        {
            _unknownArrayReadReceiver = true;
            var values = _createdArrayValues.ToList();
            values.Sort(ClassInfo.CompareByOrder);
            foreach (var value in values)
                RequestArrayBox(value);
            _createdArrayValues.Clear();
        }
    }

    // Record only concrete candidates. As with AddConservativeArraySearchType,
    // array creation is processed by the serial lowering and dictionary passes.
    // Different TypeDesc wrappers can describe the same interned ClassInfo.
    internal void NoteCreatedValueArray(TypeDesc element, bool read = false)
    {
        if (element.Kind != TypeKind.Class || ContainsGenericVar(element)
            || ContainsCanonPlaceholder(element) || ContainsCanonAny(element)
            || (NullableUnderlying(element) ?? element) is not { Kind: TypeKind.Class, Class: { } c }
            || c.Context.TypeArgs.Length != c.GenericArity)
            return;
        if (read || _unknownArrayReadReceiver || _arrayReadFamilies.Contains((c.Module, c.Handle)))
            RequestArrayBox(c);
        else
            _createdArrayValues.Add(c);
    }

    private void RequestArrayBox(ClassInfo c)
    {
        if (_requestedArrayBoxes.Add(c))
            _pendingArrayBoxes.Enqueue(c);
    }

    private void NoteArrayReadBox(ClassInfo c)
    {
        if (!IsBoxableArrayElement(c))
            return;
        if (!IsUserModule(c.Module) && !c.IsIntrinsicType
            && c.IntrinsicCppName is null && !CoreIntrinsics.RuntimeOwnsTypeInfo(c)
            && !CoreIntrinsics.IsDelegateStorage(c) && !HoldsUncomparableIntrinsic(c))
            ReachValueBox(c);
        else
            NoteReflectionBoxed(c);
    }

    // The dynamic Copy helper boxes only a value source and a compatible
    // reference destination. Keep all candidates for an unresolved destination.
    internal void NoteArrayCopy(MethodInfo method, int offset)
    {
        if (KnownArrayElements(method, offset, false, destination: true) is { } targets
            && !targets.Any(MayReceiveBox))
            return;
        NoteArrayRead(method, offset);
    }

    private bool MayReceiveBox(TypeDesc element)
    {
        if (element.Kind == TypeKind.Primitive)
            return element.Primitive == PrimitiveTypeCode.Object;
        if (element.Kind is TypeKind.SZArray or TypeKind.MDArray)
            return false;
        if (element.Kind != TypeKind.Class)
            return true;
        var type = EnsureShape(element.Class!);
        return type.IsInterface || type.FullName is "System.Object" or "System.ValueType" or "System.Enum";
    }

    private List<TypeDesc>? KnownArrayElements(MethodInfo? method, int offset, bool forSearch, bool destination = false)
    {
        if (method is not null && method.Module.ReflectionSummaries.TryGetValue(method.Handle, out var summary))
            foreach (var site in summary.ArraySearchSites)
                if (site.Offset == offset
                    && summary.ArrayElementTokens(destination ? site.Destination : site.Types) is { } tokens)
                {
                    var elements = new List<TypeDesc>();
                    foreach (int token in tokens)
                    {
                        var element = ResolveTypeTokenForScan(method.Module,
                            SRME.EntityHandle(token), method.Context);
                        if (element is null) break;
                        if ((ContainsGenericVar(element) || ContainsCanonPlaceholder(element) || ContainsCanonAny(element))
                            && (forSearch || (NullableUnderlying(element) ?? element) is not
                                { Kind: TypeKind.Class, Class: { Handle.IsNil: false } }))
                            break;
                        // Reference arrays may contain boxes whose runtime types the
                        // local array identity does not constrain.
                        bool value = element.Kind == TypeKind.Primitive
                            ? element.Primitive is not (PrimitiveTypeCode.Object or PrimitiveTypeCode.String
                                or PrimitiveTypeCode.Void)
                            : element.Kind == TypeKind.Class && EnsureShape(element.Class!).IsValueType;
                        if (forSearch && !value)
                            break;
                        elements.Add(element);
                    }
                    if (elements.Count == tokens.Length && elements.Count > 0)
                        return elements;
                    break;
                }
        return null;
    }

    private IReadOnlyList<TypeDesc> ArraySearchEqualityElements()
    {
        if (_unknownArraySearchReceiver)
            return SelectedArraySearchElements();
        var elements = _finiteArraySearchElements.ToList();
        elements.Sort((left, right) => ClassInfo.CompareByOrder(left.Class!, right.Class!));
        return elements;
    }

    internal void AddConservativeArraySearchType(TypeDesc? type)
    {
        if (type is null || !_arraySearchSeenTypes.Add(type)
            || ContainsCanonPlaceholder(type) || ContainsGenericVar(type) || ContainsCanonAny(type))
            return;
        if (type.Kind == TypeKind.Class && type.Class is { } cls)
        {
            if (cls.Context.TypeArgs.Length != cls.GenericArity)
                return;
            if (_arraySearchCandidateClasses.Add(cls))
                _arraySearchCandidateVersion++;
            foreach (var argument in cls.Context.TypeArgs)
                AddConservativeArraySearchType(argument);
        }
        else if (type.Element is { } element)
            AddConservativeArraySearchType(element);
    }

    internal void AddConservativeArraySearchLayouts(IEnumerable<ClassInfo> layouts)
    {
        if (!NeedsRuntimeArrayLayoutClosure
            || (!_arraySearchRuntimeFactoryUsed && !_runtimeHandleBoxUsed))
            return;
        // Runtime factories can select emitted metadata, not every held definition.
        // Layout closure includes types first named by reflected signatures and fields.
        foreach (var cls in layouts)
            if (!_arraySearchCandidateClasses.Contains(cls))
                AddConservativeArraySearchType(TypeDesc.MakeClass(cls));
    }

    private void CollectConservativeArraySearchTypes()
    {
        if (_arraySearchArrayTypesScanned != ArrayElementTypes.Count)
        {
            _arraySearchArrayTypesScanned = ArrayElementTypes.Count;
            foreach (var element in ArrayElementTypes.Values.ToList())
                AddConservativeArraySearchType(element);
        }
        if (_arraySearchMdTypesScanned != MdArrayTypes.Count)
        {
            _arraySearchMdTypesScanned = MdArrayTypes.Count;
            foreach (var type in MdArrayTypes.Values.ToList())
                AddConservativeArraySearchType(type.Element);
        }
        if (_arraySearchAllocatedTypesScanned != _allocatedRefTypes.Count)
        {
            _arraySearchAllocatedTypesScanned = _allocatedRefTypes.Count;
            foreach (var cls in _allocatedRefTypes.ToList())
                AddConservativeArraySearchType(TypeDesc.MakeClass(cls));
        }
    }

    private bool IsBoxableArrayElement(ClassInfo cls) =>
        EnsureShape(cls) is { IsValueType: true, IsByRefLike: false }
        && cls.Context.TypeArgs.Length == cls.GenericArity
        && !ContainsCanonPlaceholder(cls) && !ContainsGenericVar(cls)
        && !cls.Context.TypeArgs.Any(ContainsCanonAny);

    internal IReadOnlyList<TypeDesc> SelectedArraySearchElements()
    {
        CollectConservativeArraySearchTypes();
        if (_arraySearchSelectedVersion == _arraySearchCandidateVersion)
            return _arraySearchSelectedTypes;
        var selected = new List<TypeDesc>();
        foreach (var cls in _arraySearchCandidateClasses.ToList())
            if (IsBoxableArrayElement(cls))
                selected.Add(TypeDesc.MakeClass(cls));
        selected.Sort((left, right) => ClassInfo.CompareByOrder(left.Class!, right.Class!));
        _arraySearchSelectedTypes = selected;
        _arraySearchSelectedVersion = _arraySearchCandidateVersion;
        return _arraySearchSelectedTypes;
    }

    private IReadOnlyList<TypeDesc> SelectedRuntimeLayoutBoxes() =>
        BoxesRuntimeLayouts ? SelectedArraySearchElements() : Array.Empty<TypeDesc>();

    internal void NoteArraySearchRuntimeFactory(TypeDesc? element, bool knownVector = false)
    {
        _arraySearchRuntimeFactoryUsed = true;
        AddConservativeArraySearchType(element);
        // A factory with an exact typeof operand cannot box unrelated layouts
        // through GetValue. A dynamic Type can still select any emitted layout.
        if (element is null || ContainsGenericVar(element) || ContainsCanonPlaceholder(element)
            || ContainsCanonAny(element))
            _unknownArrayFactoryElement = true;
        else
        {
            if ((NullableUnderlying(element) ?? element) is { Kind: TypeKind.Class, Class: { } cls })
                _arrayFactoryElements.Add(cls);
            NoteCreatedValueArray(element);
            // A direct typeof(T) and a single Int32 length prove T[].
            // Leave runtime type interning alone. An unknown Type, a lengths
            // vector and explicit lower bounds provide no such evidence.
            if (knownVector && IsReferenceArg(element) && element.Kind != TypeKind.External
                && !CppEmitter.HasSignatureShape(element) && HasResolvedArrayLeaf(element)
                && OpenGenericDefBacktickNameOf(ArrayLeaf(element).Element) is null
                && _allocatedArrayElements.Add(ArrayElemMangle(element)))
                _pendingArrayReceivers.Add(element);
        }
    }

    internal void NoteRuntimeHandleBox() => _runtimeHandleBoxUsed = true;
}
