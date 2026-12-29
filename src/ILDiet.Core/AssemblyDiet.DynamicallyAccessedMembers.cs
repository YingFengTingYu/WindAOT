using Mono.Cecil;
using AccessedMembers = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;
using MetadataTokens = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    private readonly HashSet<TypeReference> _typeContractUses = new();
    private readonly Dictionary<TypeDefinition, Demand> _declaredTypeContracts = new();
    private readonly Dictionary<TypeDefinition, Demand> _inheritedTypeContracts = new();

    private void IndexTypeContract(TypeDefinition type, System.Reflection.Metadata.MetadataReader reader)
    {
        var handle = MetadataTokens.TypeDefinitionHandle((int)type.MetadataToken.RID);
        var members = ReflectionCoreContracts.GetDeclaredTypeAccessedMembers(reader, handle);
        if (members != AccessedMembers.None)
            _declaredTypeContracts.Add(type, (Demand)((ulong)(uint)members << AccessedMembersShift));
    }

    private void NoteTypeContractUse(TypeReference? reference)
    {
        if (_declaredTypeContracts.Count == 0 || reference is null || !_typeContractUses.Add(reference)) return;
        Spend();
        if (IsSymbolic(reference))
        {
            QueueDemand(reference, Demand.TypeContract);
            return;
        }
        if (reference is GenericInstanceType generic)
        {
            foreach (var argument in generic.GenericArguments) NoteTypeContractUse(argument);
        }
        else if (reference is FunctionPointerType pointer)
        {
            NoteTypeContractUse(pointer.ReturnType);
            foreach (var parameter in pointer.Parameters) NoteTypeContractUse(parameter.ParameterType);
            return;
        }
        else if (reference is TypeSpecification specification)
        {
            NoteTypeContractUse(specification.ElementType);
            return;
        }
        if (Resolve(reference) is not { } type) return;
        if (!_inheritedTypeContracts.TryGetValue(type, out var demand))
        {
            foreach (var ancestor in TypeRelations(type))
                if (_declaredTypeContracts.TryGetValue(ancestor, out var declared)) demand |= declared;
            _inheritedTypeContracts.Add(type, demand);
            // Each projected ancestor is itself a use, including the concrete
            // arguments in its signature and its own declared private members.
            NoteTypeContractUse(type.BaseType);
            foreach (var implementation in type.Interfaces) NoteTypeContractUse(implementation.InterfaceType);
        }
        QueueDemand(reference, demand);
    }

    private void NoteNamedTypeContracts(TypeReference reference)
    {
        if (_declaredTypeContracts.Count == 0) return;
        if (IsSymbolic(reference))
        {
            QueueDemand(reference, Demand.NamedTypeContract);
            return;
        }
        if (reference is TypeSpecification and not GenericInstanceType || Resolve(reference) is not { } type
            || reference is not GenericInstanceType && type.HasGenericParameters) return;
        NoteTypeContractUse(reference);
        // A constructed nested type exposes the same declaring definitions for every argument tuple.
        for (var owner = type.DeclaringType; owner is not null; owner = owner.DeclaringType)
            if (!owner.HasGenericParameters) NoteTypeContractUse(owner);
    }

    private readonly TypeParameterFlow<MethodDefinition> _typeParameterFlow =
        new(static (caller, token) => caller.Module.LookupToken(token) as MethodDefinition);

    private MethodDefinition? ForwardingTarget(MethodReference reference, bool callvirt)
    {
        if (ResolveMember(reference) is not MethodDefinition method || !_byModule.ContainsKey(method.Module)
            || method.RVA == 0 || callvirt && method.IsVirtual && !method.IsFinal && !method.DeclaringType.IsSealed)
            return null;
        return method;
    }

    private static AccessedMembers AccessedMask(Demand demand) => (AccessedMembers)((ulong)demand >> AccessedMembersShift);

    private void ReplayTypeParameters()
    {
        while (_typeParameterFlow.TryRead(out var request))
        {
            Spend();
            // The term cache belongs to one summary. A replay can resolve another
            // method's TypeSpec, including that method's generic parameter owners.
            _summaryValues.Clear();
            var demand = (Demand)((ulong)(uint)request.Members << AccessedMembersShift);
            foreach (var type in SummaryValueOf(request.Caller, request.Summary, request.Argument).Types)
                QueueDemand(type, demand);
            _summaryValues.Clear();
        }
    }

    private Demand AccessedMemberDemand(MethodReference reference, int parameter, bool byRefInput = false)
    {
        if (ResolveMember(reference) is not MethodDefinition method || !_byModule.ContainsKey(method.Module))
            return Demand.None;
        var members = GetReflectionSummarizer(method.Module).GetDynamicallyAccessedMemberTypes(
            MetadataTokens.MethodDefinitionHandle((int)method.MetadataToken.RID), parameter, byRefInput);
        return (Demand)((ulong)(uint)members << AccessedMembersShift);
    }

    private Demand ReturnMemberDemand(MethodDefinition method)
    {
        if (!ReflectionSummarizer.AccessedMemberCarrier(method.ReturnType.FullName))
            return Demand.None;
        var members = GetReflectionSummarizer(method.Module).ReturnMembers(
            MetadataTokens.MethodDefinitionHandle((int)method.MetadataToken.RID));
        return (Demand)((ulong)(uint)members << AccessedMembersShift);
    }

    private Demand FieldMemberDemand(FieldReference reference)
    {
        if (!ReflectionSummarizer.AccessedMemberCarrier(reference.FieldType.FullName)
            || ResolveMember(reference) is not FieldDefinition field || !_byModule.ContainsKey(field.Module))
            return Demand.None;
        var members = GetReflectionSummarizer(field.Module).FieldMembers(
            MetadataTokens.FieldDefinitionHandle((int)field.MetadataToken.RID));
        return (Demand)((ulong)(uint)members << AccessedMembersShift);
    }

    private void MarkAccessedValue(ModuleDefinition module, SummaryValue value, Demand demand)
    {
        foreach (var type in value.Types)
            QueueDemand(type, demand);
        foreach (string text in value.Strings)
            if (ReflectionTypeName.Parse(text) is { IsAssemblyQualified: true } name
                && ResolveSerializedTypeName(name, module) is { } type && IsClosedAttributeType(type))
                QueueDemand(type, demand);
    }

    private void MarkAttributeAccessedMembers(CustomAttributeArgument argument, Demand demand, ModuleDefinition scope)
    {
        if (demand == Demand.None || argument.Value is null) return;
        var type = argument.Value switch
        {
            TypeReference direct => direct,
            string text when ReflectionTypeName.Parse(text) is { } name => ResolveSerializedTypeName(name, scope),
            _ => null,
        };
        if (type is not null && IsClosedAttributeType(type)) QueueDemand(type, demand);
        else _summaryUnknown++;
    }

    // A serialized name is scoped to the attributed module. Use the same
    // ordered, case-sensitive identity and type-forwarder lookup as Type.GetType.
    private TypeReference? ResolveSerializedTypeName(ReflectionTypeName name, ModuleDefinition scope)
    {
        if (ProbeNamedTypeIdentity(name, scope, null, ignoreCase: false, out _) is not { } definition)
            return null;
        TypeReference type = definition;
        if (name.GenericArguments.Length != 0)
        {
            var instance = new GenericInstanceType(definition);
            foreach (var item in name.GenericArguments)
            {
                if (ResolveSerializedTypeName(item, scope) is not { } argument) return null;
                instance.GenericArguments.Add(argument);
            }
            type = instance;
        }
        foreach (int modifier in name.Modifiers)
            type = modifier == ReflectionTypeName.SZArray ? new ArrayType(type) : new ArrayType(type, modifier);
        return type;
    }

    private bool IsClosedAttributeType(TypeReference type) => type switch
    {
        GenericParameter => false,
        GenericInstanceType generic => generic.GenericArguments.All(IsClosedAttributeType),
        ArrayType array => IsClosedAttributeType(array.ElementType),
        TypeSpecification => false,
        _ => Resolve(type) is { HasGenericParameters: false },
    };

    private Demand AttributePropertyDemand(PropertyDefinition property, MethodDefinition setter)
    {
        if (property.PropertyType.FullName is not ("System.Type" or "System.String") || !_byModule.ContainsKey(property.Module))
            return Demand.None;
        var reader = GetReflectionSummarizer(property.Module).Reader;
        var handle = MetadataTokens.PropertyDefinitionHandle((int)property.MetadataToken.RID);
        var members = ReflectionCoreContracts.ReadAccessedMembers(reader, reader.GetPropertyDefinition(handle).GetCustomAttributes());
        return (Demand)((ulong)(uint)members << AccessedMembersShift) | AccessedMemberDemand(setter, 0);
    }

    private static Demand UnappliedDemands(Demand demands, Demand applied)
    {
        var delta = demands & ~applied;
        // Composite annotations need their earlier bits when a stronger demand
        // is replayed to an existing binding.
        if ((delta & Demand.AccessedMembers) != 0) delta |= demands & Demand.AccessedMembers;
        return delta;
    }

    private readonly HashSet<(TypeDefinition Owner, AccessedMembers Members, bool Inherited)> _accessedMemberSelections = new();

    private void MarkDynamicallyAccessedMembers(TypeReference reference, Demand demand)
    {
        var type = reference switch
        {
            ArrayType => _resolver.FindDefinition("System.Array"),
            TypeSpecification and not GenericInstanceType => null,
            _ => Resolve(reference),
        };
        if (type is null) return;
        var members = (AccessedMembers)((ulong)demand >> AccessedMembersShift);
        // Default construction can box a value type and reach its initializer
        // even when the type declares no constructor.
        if (type.IsValueType && (members & AccessedMembers.PublicParameterlessConstructor) != 0)
            MarkType(reference);
        else
            MarkSignatureType(reference);
        if ((members & AccessedMembers.Interfaces) != 0)
            foreach (var contract in InterfaceClosure(type))
            {
                if (Resolve(contract) is { } definition) NoteCopiedListedOwner(definition);
                if (members == AccessedMembers.All) QueueDemand(contract, Demand.AccessedMembers);
            }
        foreach (var owner in Ancestors(type))
        {
            bool inherited = owner != type || reference is ArrayType;
            if (!_accessedMemberSelections.Add((owner, members, inherited))) continue;
            Spend();
            MarkDeclaredAccessedMembers(owner, members, inherited);
        }
    }

    private static LookupVisibility MemberVisibility(bool isPublic, bool isPrivate) =>
        isPublic ? LookupVisibility.Public : isPrivate ? LookupVisibility.Private : LookupVisibility.NonPublic;

    private static LookupVisibility AccessorVisibility(MethodDefinition? first, MethodDefinition? second) =>
        MemberVisibility(first?.IsPublic == true || second?.IsPublic == true,
            first?.IsPrivate != false && second?.IsPrivate != false);

    private void MarkDeclaredAccessedMembers(TypeDefinition owner, AccessedMembers members, bool inherited)
    {
        bool Matches(LookupMemberKind kind, LookupVisibility visibility, bool parameterless = false) =>
            ReflectionLookupRules.MatchesAccessedMember(members, kind, visibility, inherited, parameterless);

        if ((members & (AccessedMembers.AllConstructors | AccessedMembers.AllMethods)) != 0)
            foreach (var method in owner.Methods)
            {
                Spend();
                if (!Matches(IsRuntimeCtor(method) ? LookupMemberKind.Constructor : LookupMemberKind.Method,
                    MemberVisibility(method.IsPublic, method.IsPrivate), !method.HasParameters)) continue;
                NoteCopiedListedOwner(owner);
                MarkReflectionCandidate(method);
            }
        if ((members & AccessedMembers.AllFields) != 0)
            foreach (var field in owner.Fields)
            {
                Spend();
                if (!Matches(LookupMemberKind.Field, MemberVisibility(field.IsPublic, field.IsPrivate))) continue;
                NoteCopiedListedOwner(owner);
                Require(owner, TypeState.Metadata);
                _fields.Add(field);
                MarkDynamicDependencies(field);
                MarkSignatureType(field.FieldType);
                if (field.IsLiteral) continue;
                QueueDemand(field.FieldType, Demand.Boxed);
                if (field.IsStatic) MarkPreservedInitializer(owner);
            }
        if ((members & AccessedMembers.AllProperties) != 0)
            foreach (var property in owner.Properties)
            {
                Spend();
                if (!Matches(LookupMemberKind.Property, AccessorVisibility(property.GetMethod, property.SetMethod))) continue;
                NoteCopiedListedOwner(owner);
                MarkProperty(property, true, true);
                foreach (var method in property.OtherMethods) MarkReflectedAccessor(method);
            }
        if ((members & AccessedMembers.AllEvents) != 0)
            foreach (var item in owner.Events)
            {
                Spend();
                if (!Matches(LookupMemberKind.Event, AccessorVisibility(item.AddMethod, item.RemoveMethod))) continue;
                NoteCopiedListedOwner(owner);
                MarkEvent(item);
            }
        if ((members & AccessedMembers.AllNestedTypes) != 0)
            foreach (var nested in owner.NestedTypes)
            {
                Spend();
                if (!Matches(LookupMemberKind.NestedType, MemberVisibility(nested.IsNestedPublic, nested.IsNestedPrivate))) continue;
                NoteCopiedListedOwner(nested);
                NoteNamedTypeContracts(nested);
                QueueDemand(nested, Demand.AccessedMembers);
            }
    }

    private readonly Dictionary<GenericParameter, Demand> _genericAccessedMemberDemands = new();

    private Demand GenericAccessedMemberDemand(GenericParameter parameter)
    {
        if (_genericAccessedMemberDemands.TryGetValue(parameter, out var demand))
            return demand;
        if (parameter.Module is not { } module || !_byModule.ContainsKey(module) || parameter.MetadataToken.RID == 0)
            return Demand.None;
        var reader = GetReflectionSummarizer(module).Reader;
        var handle = MetadataTokens.GenericParameterHandle((int)parameter.MetadataToken.RID);
        var members = ReflectionCoreContracts.ReadAccessedMembers(reader, reader.GetGenericParameter(handle).GetCustomAttributes());
        return _genericAccessedMemberDemands[parameter] = (Demand)((ulong)(uint)members << AccessedMembersShift);
    }
}
