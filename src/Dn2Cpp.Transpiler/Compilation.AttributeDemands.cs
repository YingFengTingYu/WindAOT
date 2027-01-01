using System.Reflection.Metadata;
using Tokens = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal bool FieldNullabilityDataUsed { get; private set; }
    private HashSet<(int Module, TypeDefinitionHandle Handle)>? _fieldNullabilityDefinitions;
    private Dictionary<string, (Module Module, TypeDefinitionHandle Handle)>? _nullableContextEnclosures;

    internal enum AttributeRows { All, ReachedConstructors, FieldNullability, NullableContext, Bound, FieldNullabilityOrBound, EnumFlags }

    // NativeAOT conditions method attributes on the metadata reader, separately
    // from the method itself. A MethodBase identity alone does not read them.
    // Use the shared attribute capability conservatively for opaque providers.
    // Keep factories selected independently (e.g. by the backend).
    internal AttributeRows MethodAttributeRows =>
        ReflectionMembers != ReflectionMemberPolicy.Default && !_reflectionAttrUsed
            ? AttributeRows.ReachedConstructors : AttributeRows.All;
    private const string NullableContextAttributeName = "System.Runtime.CompilerServices.NullableContextAttribute";

    private static bool ReadsFieldNullability(MethodInfo method) =>
        method.Name == "Create" && method.DeclaringClass.FullName == "System.Reflection.NullabilityInfoContext"
        && method.Module.AssemblyName == "System.Private.CoreLib" && !method.IsStatic
        && method.Signature.ParameterTypes is [{ Class: { FullName: "System.Reflection.FieldInfo" } field }]
        && field.Module == method.Module && method.Signature.ReturnType.Class?.FullName == "System.Reflection.NullabilityInfo";

    // The CoreLib reader compares attribute names and namespaces. No user typeof
    // is present, and reading the metadata does not invoke the attribute constructor.
    private bool ReadsFieldNullabilityRow(Module module, CustomAttribute attribute)
    {
        if (!FieldNullabilityDataUsed || attribute.Parent.Kind is not (HandleKind.FieldDefinition
            or HandleKind.TypeDefinition or HandleKind.GenericParameter or HandleKind.ModuleDefinition))
            return false;
        string? name = AttributeTypeName(module.Reader, attribute);
        return attribute.Parent.Kind switch
        {
            HandleKind.ModuleDefinition => name == "System.Runtime.CompilerServices.NullablePublicOnlyAttribute",
            HandleKind.TypeDefinition => name is NullableContextAttributeName
                or "System.Runtime.CompilerServices.NullableAttribute",
            HandleKind.GenericParameter => name == "System.Runtime.CompilerServices.NullableAttribute",
            _ => name is "System.Runtime.CompilerServices.NullableAttribute" or "System.Diagnostics.CodeAnalysis.NotNullAttribute"
                or "System.Diagnostics.CodeAnalysis.MaybeNullAttribute" or "System.Diagnostics.CodeAnalysis.MaybeNullWhenAttribute"
                or "System.Diagnostics.CodeAnalysis.AllowNullAttribute" or "System.Diagnostics.CodeAnalysis.DisallowNullAttribute",
        };
    }

    internal bool HasFieldNullabilityDefinition(Module module, TypeDefinitionHandle handle) =>
        _fieldNullabilityDefinitions?.Contains((module.Index, handle)) == true;

    private void NoteFieldNullabilityDefinition(Module module, TypeDefinitionHandle handle)
    {
        _fieldNullabilityDefinitions ??= new();
        if (!_fieldNullabilityDefinitions.Add((module.Index, handle)))
            return;
        var reader = module.Reader;
        var definition = reader.GetTypeDefinition(handle);
        var attributes = definition.GetCustomAttributes();
        ReachAttributesOf(module, attributes, false, AttributeRows.FieldNullability);
        foreach (var field in definition.GetFields())
            ReachAttributesOf(module, reader.GetFieldDefinition(field).GetCustomAttributes(), false, AttributeRows.FieldNullability);
        foreach (var parameter in definition.GetGenericParameters())
            ReachAttributesOf(module, reader.GetGenericParameter(parameter).GetCustomAttributes(), false, AttributeRows.FieldNullability);

        // GetNullableContext follows DeclaringType until it finds the first context.
        var parent = definition.GetDeclaringType();
        if (!parent.IsNil && !HasNullableContext(module, attributes))
            NoteEnclosingNullableContext(module, parent);
    }

    private static bool HasNullableContext(Module module, CustomAttributeHandleCollection attributes) =>
        attributes.Any(handle => AttributeTypeName(module.Reader, module.Reader.GetCustomAttribute(handle))
            == NullableContextAttributeName);

    private bool NoteEnclosingNullableContext(Module module, TypeDefinitionHandle handle)
    {
        if (handle.IsNil)
            return false;
        var definition = module.Reader.GetTypeDefinition(handle);
        var attributes = definition.GetCustomAttributes();
        if (HasNullableContext(module, attributes))
            ReachAttributesOf(module, attributes, false, AttributeRows.NullableContext);
        else if (!NoteEnclosingNullableContext(module, definition.GetDeclaringType()))
            return false;
        if (module.GenericTemplates.Contains(handle))
        {
            _nullableContextEnclosures ??= new(StringComparer.Ordinal);
            _nullableContextEnclosures.TryAdd(GenericDefinitionKey(module, handle), (module, handle));
        }
        else
            NoteTypeIdentityClosure(GetTypeDescForDefinition(module, handle), keepSeed: false);
        return true;
    }

    internal bool IsNullableContextEnclosure(string key) => _nullableContextEnclosures?.ContainsKey(key) == true;

    // A declaring-type link needs a handle even when no site requested the definition's members.
    internal void NoteNullableContextEnclosureHandles()
    {
        if (_nullableContextEnclosures is null)
            return;
        foreach (var (name, owner) in _nullableContextEnclosures)
            NoteTypeofOpenGenericDef(name, ResolveOpenGenericDefKind(owner.Module, owner.Handle),
                GenericParamNames(owner.Module, owner.Handle));
    }

    // A generic definition does not have a ClassInfo. Keep its defining
    // module and TypeDef instead of creating a placeholder instantiation.
    private readonly record struct AttributeFilter(Module Module, TypeDefinitionHandle Definition,
        ClassInfo? Closed = null, bool MetadataOnly = false)
    {
        public AttributeFilter(ClassInfo type) : this(type.Module, type.Handle, type) { }

        public bool Matches(ClassInfo attribute)
        {
            if (Closed is not null) return DerivesFromOrIs(attribute, Closed);
            for (ClassInfo? level = attribute; level is not null; level = level.BaseClass)
                if (level.Module == Module && level.Handle == Definition)
                    return true;
            return false;
        }
    }

    private bool IsFrameworkAttributeScope(string name) => _verifiedFramework && _bclResourcePaths != null
        ? name == "Dn2Cpp.Runtime" || _bclResourcePaths.ContainsKey(name)
        : IsFrameworkAssemblyName(name);

    private readonly List<AttributeFilter> _boundAttributeFilters = new();
    private readonly HashSet<(Module, CustomAttributeHandle)> _filteredFrameworkRows = new();

    // GetCustomAttribute<T> encodes T in a MethodSpec. There need not be a
    // corresponding ldtoken in user IL. Admit the matching row on the selected
    // provider without turning T into a global root for unrelated assemblies.
    private void NoteFrameworkAttributeFilter(Module provider, CustomAttributeHandle handle, List<AttributeFilter> filters)
    {
        if (_filteredFrameworkRows.Contains((provider, handle))) return;
        var attribute = provider.Reader.GetCustomAttribute(handle);
        MethodInfo? constructor = null;
        foreach (var filter in filters)
        {
            if (IsUserModule(filter.Module))
                continue;
            if (filter.Closed is { } type)
            {
                if (type.FullName is "System.Attribute" or "System.Object"
                    || type.IsInterface || ContainsGenericVar(type) || ContainsCanonPlaceholder(type))
                    continue;
                // A name only rules out impossible sealed matches. Resolve
                // positive matches through the actual implementation module.
                if (type.IsSealed && AttributeTypeName(provider.Reader, attribute) is { } name
                    && name != type.FullName) continue;
            }
            else
            {
                // Walk definitions, including TypeSpec parents, before decoding
                // a framework constructor. Unrelated rows need no specialization.
                var owner = DeclaringDefinitionOf(provider, attribute.Constructor);
                if (owner is not { } first || IsUserModule(first.Module))
                    continue;
                while (owner is ({ } module, var handleType))
                {
                    if (module == filter.Module && handleType == filter.Definition)
                    {
                        _filteredFrameworkRows.Add((provider, handle));
                        return;
                    }
                    var parent = module.Reader.GetTypeDefinition(handleType).BaseType;
                    owner = parent.IsNil ? null : TypeDefinitionOf(module, parent);
                }
                continue;
            }
            constructor ??= ResolveAttributeConstructor(provider, attribute.Constructor, scopedFrameworkRow: true);
            if (constructor is null || IsUserModule(constructor.Module)) return;
            if (filter.Matches(EnsureShape(constructor.DeclaringClass)))
            {
                _filteredFrameworkRows.Add((provider, handle));
                return;
            }
        }
    }

    private readonly HashSet<(int Module, TypeDefinitionHandle Type)> _boundAttributeProviders = new();
    // A read with a known provider can select a different attribute from
    // any read with an unknown provider. Keep that selection local to the
    // exact metadata row, including on a type carried only for its identity.
    private readonly Dictionary<(int Module, TypeDefinitionHandle Type), HashSet<CustomAttributeHandle>>
        _selectedTypeAttributes = new();
    private int _appliedBoundAttributeFilters;
    internal bool ReadsBoundAttributesOn(ClassInfo owner) =>
        _boundAttributeProviders.Contains((owner.Module.Index, owner.Handle))
        || _selectedTypeAttributes.ContainsKey((owner.Module.Index, owner.Handle));

    private bool SelectedTypeAttribute(Module module, EntityHandle parent, CustomAttributeHandle handle) =>
        parent.Kind == HandleKind.TypeDefinition
        && _selectedTypeAttributes.TryGetValue((module.Index, (TypeDefinitionHandle)parent), out var rows)
        && rows.Contains(handle);

    private void NoteBoundAttributeReader(MethodInfo target)
    {
        if (!CoreIntrinsics.MsCustomAttributesOfT.Matches(target.DeclaringClass.FullName, target.Name)
            || target.Module.AssemblyName is not ("System.Private.CoreLib" or "mscorlib")
            || target.Context.MethodArgs is not [{ Kind: TypeKind.Class, Class: { } filter }]
            || ContainsGenericVar(filter) || ContainsCanonPlaceholder(filter)
            // The catch-all admits every retained attribute and has no bounded filter.
            || filter.FullName == "System.Attribute" && IsFrameworkAssemblyName(filter.Module.AssemblyName))
            return;
        NoteBoundAttributeFilter(new AttributeFilter(filter));
    }

    private void NoteBoundAttributeFilter(AttributeFilter filter)
    {
        if (!_boundAttributeFilters.Contains(filter))
            _boundAttributeFilters.Add(filter);
    }

    // A reflected parameter can cross a field or opaque helper before its
    // attribute is read. Keep closed parameter attribute demands separate from
    // the general bound filters: they must not activate rows on other members.
    private readonly List<AttributeFilter> _parameterAttributeFilters = new();
    private readonly List<AttributeFilter> _inheritedParameterFilters = new();
    // Keep the exact declaring instantiation to recover the override chain.
    private readonly HashSet<(MethodInfo, bool)> _parameterProviders = new();
    private readonly List<(MethodInfo Method, bool Return)> _parameterProviderOrder = new();
    private bool _unknownParameters, _unknownReturnParameter;
    private int _parameterFilterCount, _parameterProviderCursor, _listedParameterCursor;

    private void NoteParameterAttributeRead(MethodInfo caller, int token, List<AttributeFilter> filters,
        bool inherit, bool construct)
    {
        if (GetReflectionSummarizer(caller.Module).Call(token) is not
                { Name: "GetCustomAttribute" or "GetCustomAttributes" or "IsDefined",
                  Parent: "System.Attribute" or "System.Reflection.CustomAttributeExtensions",
                  Parameters: ["System.Reflection.ParameterInfo", ..] }
            || DeclaringDefinitionOf(caller.Module, Tokens.EntityHandle(token)) is not
                { Module.AssemblyName: "System.Private.CoreLib" or "mscorlib" })
            return;
        foreach (var filter in filters)
            if (filter.Closed is { } type && !ContainsGenericVar(type) && !ContainsCanonPlaceholder(type)
                && !(type.FullName is "System.Attribute" or "System.Object" && IsFrameworkAssemblyName(type.Module.AssemblyName)))
            {
                var demand = filter with { MetadataOnly = !construct };
                if (!_parameterAttributeFilters.Contains(demand))
                    _parameterAttributeFilters.Add(demand);
                if (inherit && !_inheritedParameterFilters.Contains(demand))
                    _inheritedParameterFilters.Add(demand);
            }
    }

    private void NoteParameterProviders(RResolved owners, bool returns)
    {
        if (OwnerUnknown(owners) is not null && !(returns ? _unknownReturnParameter : _unknownParameters))
        {
            if (returns) _unknownReturnParameter = true;
            else _unknownParameters = true;
            // Previously listed methods can now expose the other kind of
            // parameter too. A new filter only revisits known providers.
            _listedParameterCursor = 0;
        }
        foreach (var owner in owners.Items)
            if ((owner.Metadata ?? owner).Method is { } method)
                AddParameterProvider(method, returns);
    }

    private void AddParameterProvider(MethodInfo method, bool returns)
    {
        if (!method.Handle.IsNil && IsUserModule(method.Module) && _parameterProviders.Add((method, returns)))
            _parameterProviderOrder.Add((method, returns));
    }

    private bool ReachParameterAttributeRows()
    {
        if (_parameterAttributeFilters.Count == 0) return false;
        // An unknown MethodBase can expose only an already listed method
        // or constructor. Never enumerate all types or root a method body.
        if (_unknownParameters || _unknownReturnParameter)
        {
            void Add(MethodInfo method)
            {
                if (_unknownParameters) AddParameterProvider(method, false);
                if (_unknownReturnParameter) AddParameterProvider(method, true);
            }
            while (_listedParameterCursor < _reflectionListedRowOrder.Count)
                Add(_reflectionListedRowOrder[_listedParameterCursor++]);
            foreach (var (owner, handle) in _reflectionListedDefinitions)
                if (IsUserModule(owner.Module) && MethodOf(owner, handle) is { } definition)
                    Add(definition);
        }
        int demandCount = _parameterAttributeFilters.Count + _inheritedParameterFilters.Count;
        if (_parameterFilterCount != demandCount)
        {
            _parameterProviderCursor = 0;
            _parameterFilterCount = demandCount;
        }
        if (_parameterProviderCursor == _parameterProviderOrder.Count) return false;
        while (_parameterProviderCursor < _parameterProviderOrder.Count)
        {
            var (method, returns) = _parameterProviderOrder[_parameterProviderCursor++];
            ReachParameterAttributes(method, returns ? 0 : null, _inheritedParameterFilters.Count != 0,
                _parameterAttributeFilters, construct: true, inherited: _inheritedParameterFilters);
        }
        DrainReachability();
        return true;
    }

    // A runtime Type parameter may be a framework enum. The enum formatting
    // flag cannot answer MemberInfo.GetCustomAttributes or IsDefined. Admit
    // only the actual CoreLib FlagsAttribute row, once its type token is used.
    internal bool ReadsFrameworkEnumFlags => IsUserTypeofNamedFrameworkType("System.FlagsAttribute");
    private int _enumFlagsCursor;

    private bool ReachFrameworkEnumFlags()
    {
        if (!ReadsFrameworkEnumFlags) return false;
        int before = Reachable.Order.Count;
        for (; _enumFlagsCursor < Classes.Count; _enumFlagsCursor++)
        {
            var cls = Classes[_enumFlagsCursor];
            if (!cls.IsEnum || cls.Handle.IsNil || IsUserModule(cls.Module) || KeepsTypeAttributeMetadata(cls))
                continue;
            ReachAttributesOf(cls.Module, cls.Module.Reader.GetTypeDefinition(cls.Handle).GetCustomAttributes(),
                reach: true, AttributeRows.EnumFlags);
        }
        if (before == Reachable.Order.Count) return false;
        DrainReachability();
        return true;
    }

    private bool ReachBoundAttributeRows()
    {
        bool parametersChanged = ReachParameterAttributeRows() | ReachFrameworkEnumFlags();
        if (_boundAttributeFilters.Count == 0)
            return parametersChanged;
        bool changed = _appliedBoundAttributeFilters != _boundAttributeFilters.Count;
        if (changed)
        {
            // A constructor may discover another bound reader. Revisit carried
            // providers for the new batch, never every assembly type per bind.
            _appliedBoundAttributeFilters = _boundAttributeFilters.Count;
            _boundAttributeProviders.Clear();
            ReachAssemblyAttributes(reach: false, AttributeRows.Bound);
        }
        foreach (var cls in Classes.ToList())
        {
            // A framework type explicitly retained for reflection is also an
            // eligible provider for a typed attribute read. Keep only its
            // admitted type-level rows, not the unrelated framework attributes.
            if (!cls.Handle.IsNil && !IsUserModule(cls.Module) && IsReflectionRoot(cls)
                && _boundAttributeProviders.Add((cls.Module.Index, cls.Handle)))
            {
                var attributes = cls.Module.Reader.GetTypeDefinition(cls.Handle).GetCustomAttributes();
                ReachAttributeRows(cls.Module, attributes, _boundAttributeFilters, construct: true);
                changed = true;
            }
            if (!(CarriesUnretainedRows(cls) || ReferencedTypes.Contains(cls)
                || ForceEmittedClasses.Contains(cls) || _reflectionMetadataOwnersSeen.Contains(cls)))
                continue;
            // Reference-only types carry their bases' identities too. A bound
            // read can observe an inherited attribute on one of those bases.
            for (ClassInfo? provider = cls; provider is { Handle.IsNil: false } && IsUserModule(provider.Module);
                 provider = EnsureShape(provider).BaseClass)
            {
                if (!_boundAttributeProviders.Add((provider.Module.Index, provider.Handle)))
                    break;
                ReachClassAttributes(provider, reach: false, bound: true);
                changed = true;
            }
        }
        if (changed)
            DrainReachability();
        return changed || parametersChanged;
    }

    private readonly Dictionary<string, List<(Module Module, CustomAttributeHandle Handle)>> _backendAttributeDemands = new(StringComparer.Ordinal);
    internal (MethodInfo ArgumentCtor, MethodInfo AsReadOnly)? AttributeArgumentMethods { get; private set; }
    internal (MethodInfo ArgumentCtor, MethodInfo AsReadOnly)? NamedArgumentMethods { get; private set; }
    internal bool ReadsFixedArguments { get; private set; }

    private void ReachAttributeArgumentMethods(MethodInfo getter)
    {
        bool named = getter.Name == "get_NamedArguments";
        if (!named)
            ReadsFixedArguments = true;
        var arg = getter.Signature.ReturnType.Class!.Context.TypeArgs[0];
        if (named)
        {
            if (NamedArgumentMethods is not null)
                return;
            var namedCtor = arg.Class!.EnsureMembers().Methods.Single(m => m.Name == ".ctor" && !m.IsStatic
                && m.Signature.ParameterTypes is [{ Class.FullName: "System.Reflection.MemberInfo" },
                    { Class.FullName: "System.Reflection.CustomAttributeTypedArgument" }]);
            NamedArgumentMethods = BindAttributeArguments(namedCtor);
            foreach (var pending in _pendingNamedDescriptions)
                BindNamedDescription(pending);
            _pendingNamedDescriptions.Clear();
            // The typed argument constructor preserves the encoded type of object slots.
            // Array-valued arguments contain a read-only list of typed arguments.
            arg = namedCtor.Signature.ParameterTypes[1];
        }
        if (AttributeArgumentMethods is not null)
            return;
        var element = arg.Class!;
        var ctor = element.EnsureMembers().Methods.First(m => m.Name == ".ctor" && !m.IsStatic
            && m.Signature.ParameterTypes is [{ Class.FullName: "System.Type" }, { IsObject: true }]);
        AttributeArgumentMethods = BindAttributeArguments(ctor);
    }

    private (MethodInfo, MethodInfo) BindAttributeArguments(MethodInfo ctor)
    {
        var element = ctor.DeclaringClass;
        var arg = TypeDesc.MakeClass(element);
        if (RawMetadataDefinition(ctor.Module, "System.Array") is not { } arrayHandle
            || !ctor.Module.ClassMap.TryGetValue(arrayHandle, out var array))
            throw new NotSupportedException("Custom attribute arguments require the CoreLib Array definition.");
        var reader = array.Module.Reader;
        foreach (var handle in reader.GetTypeDefinition(array.Handle).GetMethods())
        {
            var definition = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(definition.Name, "AsReadOnly") || definition.GetGenericParameters().Count != 1)
                continue;
            var wrapper = InstantiateMethodOnClass(array, array.Module, handle, new[] { arg });
            if (wrapper.Signature.ParameterTypes is not [{ Kind: TypeKind.SZArray, Element: { } e }] || e != arg)
                continue;
            NoteArrayEnumerableElement(arg);
            NoteReferencedType(element);
            Reach(ctor);
            ReachIntrinsicTypeMethod(wrapper);
            return (ctor, wrapper);
        }
        throw new NotSupportedException($"Custom attribute arguments require Array.AsReadOnly<{element.FullName}>.");
    }

    // Reflection enumerates fields before properties and derived declarations
    // before their bases. A blob's source order can be different.
    internal readonly record struct NamedDescription(ClassInfo Owner, int Token, int Depth, TypeDesc DeclaredType);
    private readonly Dictionary<(ClassInfo Owner, CustomAttributeNamedArgumentKind Kind, string Name),
        NamedDescription> _namedDescriptions = new();
    // The row can precede discovery of the getter. Do not keep attribute
    // constants (in particular, object arrays) alive during that interval.
    private readonly record struct NamedDemand(ClassInfo Attribute, CustomAttributeNamedArgumentKind Kind,
        string Name, TypeDesc Encoded);
    private readonly HashSet<NamedDemand> _pendingNamedDescriptions = new();

    internal NamedDescription? AttributeNamedDescription(ClassInfo owner, CustomAttributeNamedArgument<TypeDesc> arg) =>
        arg.Name is { } name && _namedDescriptions.TryGetValue((owner, arg.Kind, name), out var row) ? row : null;

    private void NoteNamedDescriptions(DecodedAttribute row)
    {
        foreach (var argument in row.Named)
        {
            if (argument.Name is not { } name)
                continue;
            var demand = new NamedDemand(row.AttrClass, argument.Kind, name, argument.Type);
            if (NamedArgumentMethods is null)
                _pendingNamedDescriptions.Add(demand);
            else
                BindNamedDescription(demand);
        }
    }

    private void BindNamedDescription(NamedDemand demand)
    {
        NoteTypeIdentityClosure(demand.Encoded, keepSeed: false);
        var key = (demand.Attribute, demand.Kind, demand.Name);
        if (_namedDescriptions.ContainsKey(key))
            return;
        int depth = 0;
        for (ClassInfo? owner = demand.Attribute; owner is { Handle.IsNil: false }; owner = owner.BaseClass, depth++)
        {
            EnsureCompleted(owner);
            var reader = owner.Module.Reader;
            if (demand.Kind == CustomAttributeNamedArgumentKind.Field)
            {
                foreach (var field in owner.Fields)
                    if (!field.IsStatic && !field.Handle.IsNil && field.Name == demand.Name)
                    {
                        Keep(owner, Tokens.GetToken(field.Handle), field.Type);
                        return;
                    }
                continue;
            }
            foreach (var handle in reader.GetTypeDefinition(owner.Handle).GetProperties())
            {
                var property = reader.GetPropertyDefinition(handle);
                if (!reader.StringComparer.Equals(property.Name, demand.Name))
                    continue;
                var accessors = property.GetAccessors();
                if (accessors.Setter.IsNil || MethodOf(owner, accessors.Setter) is not
                    { IsStatic: false, Signature.ParameterTypes: [{ } parameter] } setter)
                    continue;
                // A metadata read does not run the setter or the attribute constructor.
                Keep(owner, Tokens.GetToken(handle), parameter);
                ListReflectionRow(setter);
                if (!accessors.Getter.IsNil && MethodOf(owner, accessors.Getter) is { } getter)
                    ListReflectionRow(getter);
                return;
            }
        }

        void Keep(ClassInfo owner, int token, TypeDesc declared)
        {
            _namedDescriptions.Add(key, new(owner, token, depth, declared));
            NoteReflectionMetadataOwner(owner);
            EmitRowOwnerInFull(owner);
        }
    }

    private readonly HashSet<(int Module, CustomAttributeHandle Handle)> _backendAttributeRows = new();
    private readonly Queue<(Module Module, CustomAttributeHandle Handle)> _pendingBackendAttributes = new();
    private long _backendAttributeReplayCount;
    private int _backendAllocationCursor;

    private void ReachBackendAttributes(Module module, CustomAttributeHandleCollection handles)
    {
        foreach (var handle in handles)
        {
            string? name = AttributeTypeName(module.Reader, module.Reader.GetCustomAttribute(handle));
            if (name is null || IsUserTypeofNamedFrameworkType(name)
                || !_backendAttributeRows.Add((module.Index, handle)))
                continue;
            if (!_backendAttributeDemands.TryGetValue(name, out var rows))
                _backendAttributeDemands.Add(name, rows = new List<(Module, CustomAttributeHandle)>());
            rows.Add((module, handle));
        }
        ReachAttributesOf(module, handles, reach: true);
    }

    private void NoteUserTypeofFrameworkType(string name)
    {
        if (!_userTypeofNamedFrameworkTypes.Add(name))
            return;
        // A backend's instance read also constructs rows admitted by a later typeof.
        // Only the registered rows for that type need another admission attempt.
        if (_backendAttributeDemands.TryGetValue(name, out var rows))
        {
            foreach (var row in rows)
                _pendingBackendAttributes.Enqueue(row);
            _backendAttributeDemands.Remove(name);
        }
    }

    private bool ReachPendingBackendDemands()
    {
        bool pending = false;
        if (_backend is not null)
            while (_backendAllocationCursor < _allocatedTypeOrder.Count)
            {
                var allocated = _allocatedTypeOrder[_backendAllocationCursor++];
                if (_backend.AllocatedTypeRoots(this, allocated) is not { } roots)
                    continue;
                pending = true;
                foreach (var method in roots.Methods)
                {
                    Reach(method);
                    ReachRootInitializer(method);
                }
                foreach (var cls in roots.AttributeReadClasses)
                    ReachBackendAttributeRows(cls);
                foreach (var field in roots.NamedStaticFields)
                    KeepNamedStaticFieldRow(field);
            }
        pending |= _pendingBackendAttributes.Count > 0;
        while (_pendingBackendAttributes.Count > 0)
        {
            var row = _pendingBackendAttributes.Dequeue();
            _backendAttributeReplayCount++;
            if (DecodeCustomAttribute(row.Module, row.Handle, AttributeRows.All) is { } attribute)
                ConstructAttributeRow(attribute);
        }
        return pending;
    }
}
