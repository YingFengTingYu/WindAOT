using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    private void MarkSignatureType(TypeReference? reference, bool used = false)
    {
        if (_passiveAttributeMetadataDepth != 0) NotePassiveAttributeType(reference);
        RequireType(reference, TypeState.Metadata);
        if (used) NoteTypeContractUse(reference);
    }

    private readonly HashSet<MethodDefinition> _listedInitializers = new();

    private void KeepMethodSignature(MethodDefinition method, bool keepInitializerRow = false)
    {
        // Only an explicitly observed initializer needs a metadata-only row.
        if (IsRuntimeStaticCtor(method) && !_methods.Contains(method))
        {
            if (!keepInitializerRow) return;
            if (_listedInitializers.Add(method)) Spend();
        }
        if (_passiveAttributeMetadataDepth != 0)
        {
            _passiveAttributeMethods.Add(method);
            NotePassiveAttributeType(method.DeclaringType);
        }
        else _independentMetadataMethods.Add(method);
        Require(method, MethodState.Metadata);
    }

    private readonly HashSet<PropertyDefinition> _rowOnlyProperties = new();

    // Analysis still sees the original, unmodified methods. A property which
    // already has no accessors can only contribute its row, even when all
    // members are selected. The original signature is checked before writing.
    private static bool HasPropertyAccessors(PropertyDefinition property) =>
        property.GetMethod is not null || property.SetMethod is not null || property.HasOtherMethods;

    private void KeepPropertyRow(PropertyDefinition property, bool allowAccessorless = false)
    {
        if (_passiveAttributeMetadataDepth == 0) ReplayPassiveBindings(property);
        var bindingOwner = _passiveBindingOwner;
        if (_passiveAttributeMetadataDepth != 0) _passiveBindingOwner = property;
        try { KeepPropertyRowCore(property, allowAccessorless); }
        finally { _passiveBindingOwner = bindingOwner; }
    }

    private void KeepPropertyRowCore(PropertyDefinition property, bool allowAccessorless)
    {
        if (UsesReachedCopyTraversal(property.DeclaringType))
        {
            MarkSignatureType(property.PropertyType);
            foreach (var parameter in property.Parameters) MarkSignatureType(parameter.ParameterType);
            return;
        }
        if (allowAccessorless || !HasPropertyAccessors(property)) _rowOnlyProperties.Add(property);
        // Losing an unused setter would turn a writable guard into a read-only one.
        if (property.GetMethod is { IsStatic: true } && property.SetMethod is { } setter
            && (HasAttribute(property, FeatureGuardMetadata.AttributeName)
                || HasAttribute(property, FeatureGuardMetadata.SwitchAttributeName)))
            KeepMethodSignature(setter);
        if (!_properties.Add(property)) return;
        MarkSignatureType(property.PropertyType);
        foreach (var parameter in property.Parameters)
        {
            MarkSignatureType(parameter.ParameterType);
            MarkAttributes(parameter);
            MarkMarshal(parameter);
        }
        MarkAttributes(property);
    }

    private void KeepPropertySignature(PropertyDefinition property)
    {
        KeepPropertyRow(property);
        if (HasPropertyAccessors(property)) _rowOnlyProperties.Remove(property);
        if (property.GetMethod is not null) KeepMethodSignature(property.GetMethod);
        if (property.SetMethod is not null) KeepMethodSignature(property.SetMethod);
        foreach (var method in property.OtherMethods) KeepMethodSignature(method);
    }

    private void KeepEventSignature(EventDefinition item)
    {
        if (_passiveAttributeMetadataDepth == 0) ReplayPassiveBindings(item);
        var bindingOwner = _passiveBindingOwner;
        if (_passiveAttributeMetadataDepth != 0) _passiveBindingOwner = item;
        try { KeepEventSignatureCore(item); }
        finally { _passiveBindingOwner = bindingOwner; }
    }

    private void KeepEventSignatureCore(EventDefinition item)
    {
        if (_events.Add(item))
        {
            MarkSignatureType(item.EventType);
            if (!UsesReachedCopyTraversal(item.DeclaringType)) MarkAttributes(item);
        }
        if (item.AddMethod is not null) KeepMethodSignature(item.AddMethod);
        if (item.RemoveMethod is not null) KeepMethodSignature(item.RemoveMethod);
        if (item.InvokeMethod is not null) KeepMethodSignature(item.InvokeMethod);
        foreach (var method in item.OtherMethods) KeepMethodSignature(method);
    }

    private void MarkGenericParameter(GenericParameter parameter)
    {
        if (_passiveAttributeMetadataDepth == 0) ReplayPassiveBindings(parameter);
        var bindingOwner = _passiveBindingOwner;
        if (_passiveAttributeMetadataDepth != 0) _passiveBindingOwner = parameter;
        try { MarkGenericParameterCore(parameter); }
        finally { _passiveBindingOwner = bindingOwner; }
    }

    private void MarkGenericParameterCore(GenericParameter parameter)
    {
        if (!_genericParameters.Add(parameter)) return;
        MarkAttributes(parameter);
        foreach (var constraint in parameter.Constraints)
        {
            MarkSignatureType(constraint.ConstraintType);
            MarkAttributes(constraint);
        }
    }

    private void KeepMethodToken(MethodReference reference)
    {
        NoteMediumMethod(reference);
        MarkSignatureType(reference.DeclaringType);
        MarkSignatureType(reference.ReturnType);
        foreach (var parameter in reference.Parameters) MarkSignatureType(parameter.ParameterType);
        if (reference.DeclaringType is ArrayType) return;
        var method = ResolveMember(reference) as MethodDefinition;
        if (reference is GenericInstanceMethod generic)
        {
            if (method is not null) BindParameters(method.GenericParameters, generic.GenericArguments);
            foreach (var argument in generic.GenericArguments) MarkSignatureType(argument);
        }
        if (method is null)
        {
            if (Resolve(reference.DeclaringType) is { } owner && IsStripped(owner)
                && !KeepDisplacedOverloads(reference, owner, token: true))
                throw new NotSupportedException("cannot resolve managed method: " + reference.FullName);
            return;
        }
        // The token can be consumed by GetMethodFromHandle and then Invoke,
        // including through compiler-generated expression trees. Retain this
        // exact operand and its generic arguments, not every overload by name.
        if (IsStripped(method.DeclaringType)) MarkMethod(reference);
        else KeepMethodSignature(method);
    }

    private void MarkMethod(MethodReference reference)
    {
        int modelDepth = _observingOriginalModel, passiveDepth = _passiveAttributeMetadataDepth;
        _observingOriginalModel = 0;
        _passiveAttributeMetadataDepth = 0;
        try { MarkExecutableMethod(reference); }
        finally
        {
            _observingOriginalModel = modelDepth;
            _passiveAttributeMetadataDepth = passiveDepth;
        }
    }

    private bool _markedAssemblyEntryPoints;

    private void MarkExecutableMethod(MethodReference reference)
    {
        // A referenced executable's private entry point is callable through
        // Assembly.EntryPoint even when it has no direct callers.
        if (!_markedAssemblyEntryPoints && reference.Name == "get_EntryPoint"
            && reference.HasThis && reference.Parameters.Count == 0
            && reference.DeclaringType.FullName is "System.Reflection.Assembly" or "System.Reflection.RuntimeAssembly")
        {
            _markedAssemblyEntryPoints = true;
            foreach (var assembly in _assemblies)
                if (assembly.Assembly.MainModule.EntryPoint is { } entry)
                    MarkMethod(entry);
        }
        NoteMediumMethod(reference);
        MarkType(reference.DeclaringType);
        MarkSignatureType(reference.ReturnType, used: true);
        foreach (var parameter in reference.Parameters) MarkSignatureType(parameter.ParameterType, used: true);
        if (reference.DeclaringType is ArrayType) return;
        var method = ResolveMember(reference) as MethodDefinition;
        if (reference is GenericInstanceMethod generic)
        {
            if (method is not null) BindParameters(method.GenericParameters, generic.GenericArguments);
            foreach (var argument in generic.GenericArguments)
            {
                MarkSignatureType(argument, used: true);
                if (method is null || !IsStripped(method.DeclaringType)) QueueDemand(argument, Demand.OpaqueData);
            }
        }
        if (method is null)
        {
            if (Resolve(reference.DeclaringType) is { } owner && IsStripped(owner)
                && !KeepDisplacedOverloads(reference, owner))
                throw new NotSupportedException("cannot resolve managed method: " + reference.FullName);
            return;
        }
        Require(method, MethodState.Body);
    }

    // Preserve evidence of an ABI mismatch for the importer. Do not invent a
    // call edge to a same-arity method with a different parameter layout.
    private bool KeepDisplacedOverloads(MethodReference reference, TypeDefinition owner, bool token = false)
    {
        if (reference.MetadataToken.TokenType != TokenType.MemberRef
            || reference.MetadataToken.RID == 0 || reference.Module == owner.Module
            || !_byModule.TryGetValue(reference.Module, out var caller)
            || !_byModule.TryGetValue(owner.Module, out var provider)
            || PreservationReader.IsFrameworkAssemblyName(caller.Assembly.Name.Name)
            || PreservationReader.IsFrameworkAssemblyName(provider.Assembly.Name.Name))
            return false;
        if (MethodReferenceBinding.MissingOverload(
            System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(caller.PE),
            System.Reflection.Metadata.Ecma335.MetadataTokens.MemberReferenceHandle((int)reference.MetadataToken.RID),
            System.Reflection.Metadata.PEReaderExtensions.GetMetadataReader(provider.PE),
            System.Reflection.Metadata.Ecma335.MetadataTokens.TypeDefinitionHandle((int)owner.MetadataToken.RID), original: true, token: token) is null)
            return false;
        // Only the legacy interface path consults the retained overloads.
        // Concrete upgrades are verified against the original provider.
        if (!owner.IsInterface) return true;
        foreach (var method in owner.Methods)
            if (method.Name == reference.Name && method.Parameters.Count == reference.Parameters.Count)
                KeepMethodSignature(method);
        return true;
    }

    private void KeepAll(TypeDefinition type)
    {
        Require(type, TypeState.Runtime | TypeState.Members | TypeState.Explicit);
        foreach (var method in type.Methods) MarkMethod(method);
        foreach (var property in type.Properties) MarkProperty(property, true, true);
        foreach (var item in type.Events) MarkEvent(item);
        foreach (var nested in type.NestedTypes) KeepAll(nested);
    }

    private bool KeepsMethod(MethodDefinition method) => _signatureMethods.Contains(method) || _methods.Contains(method);

    private static void StubBody(MethodDefinition method)
    {
        method.Body = new MethodBody(method);
        method.Body.Instructions.Add(Mono.Cecil.Cil.Instruction.Create(OpCodes.Ldc_I4, 0x494C4454));
        method.Body.Instructions.Add(Mono.Cecil.Cil.Instruction.Create(OpCodes.Pop));
        method.Body.Instructions.Add(Mono.Cecil.Cil.Instruction.Create(OpCodes.Ldnull));
        method.Body.Instructions.Add(Mono.Cecil.Cil.Instruction.Create(OpCodes.Throw));
    }
}
