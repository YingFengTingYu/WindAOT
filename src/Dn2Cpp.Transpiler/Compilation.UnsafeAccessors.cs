using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal readonly Dictionary<MethodInfo, (MethodInfo? Method, FieldInfo? Field)> UnsafeAccessorTargets = new();

    private void ReachUnsafeAccessor(MethodInfo accessor)
    {
        if (UnsafeAccessorTargets.ContainsKey(accessor) || BindUnsafeAccessor(accessor) is not { } target) return;
        if (target.Member.Kind == HandleKind.FieldDefinition)
        {
            var field = (FieldDefinitionHandle)target.Member;
            var owner = GetClass(target.Module, target.Module.Reader.GetFieldDefinition(field).GetDeclaringType());
            // A native-owned layout need not contain the fields declared in the managed image.
            owner.EnsureMembers();
            var slot = owner.Fields.First(f => f.Handle == field);
            bool source = owner is { FullName: "System.Exception", Module.AssemblyName: "System.Private.CoreLib" }
                && slot is { Name: "_source", IsStatic: false, Type.IsString: true };
            if (!source && (owner.IntrinsicCppName is not null || owner.IsIntrinsicType || owner.IsDelegate))
                return;
            NoteDynamicDependencySource(owner, field);
            UnsafeAccessorTargets.Add(accessor, (null, slot));
            if (slot.IsStatic)
            {
                NoteTypeContracts(owner);
                NoteTypeContracts(slot.Type);
                ReachCctor(ReflectionStaticFieldOwner(owner, slot.Name));
            }
        }
        else
        {
            var method = (MethodDefinitionHandle)target.Member;
            var owner = GetClass(target.Module, target.Module.Reader.GetMethodDefinition(method).GetDeclaringType());
            owner.EnsureMembers();
            var callee = GetMethod(target.Module, method);
            callee.EnsureSignature();
            if (callee.Name == ".ctor")
            {
                if (owner.IsDelegate || owner.IsByRefLike) return;
                if ((owner.IntrinsicCppName is not null || owner.IsIntrinsicType) &&
                    !CoreIntrinsics.IsDateTimeManagedBody(callee)) return;
                if (owner.IsValueType) ReachCctor(owner);
                else ReachAllocatedType(owner);
            }
            if (callee.IsStatic) ReachCctor(owner);
            else if (callee.IsVirtual) ReachUsedVirtual(callee);
            UnsafeAccessorTargets.Add(accessor, (callee, null));
            if (ResolveCallTarget(callee.Module, callee.Handle, callee.Context) is { } body)
            {
                _predTrace.TryAdd(body, accessor);
                Reach(body);
            }
        }
        NoteInterceptFtnTarget(accessor);
        _predTrace.TryAdd(accessor, _currentScan);
    }

    private (Module Module, EntityHandle Member)? BindUnsafeAccessor(MethodInfo accessor) =>
        accessor.Rva == 0 && accessor.IsStatic && accessor.PInvoke is null && !accessor.Handle.IsNil
            ? UnsafeAccessorBinding.Bind(accessor.Module, accessor.Handle, static module => module.Reader, ResolveAccessorType,
                UnsafeAccessorShape,
                (assembly, name) => AssemblyTypeResolver.ResolveNamed(accessor.Module, assembly, name, AccessorTypeCandidates),
                (assembly, ns, name, definition) => AssemblyTypeResolver.ForwardsTo(assembly, ns, name, definition))
            : null;

    private UnsafeAccessorBinding.TypeShape UnsafeAccessorShape(Module module, TypeDefinitionHandle type)
    {
        // A closed marker such as Task<T> names an open definition that
        // has no ClassInfo. Only the constructed type gets one.
        var definition = module.Reader.GetTypeDefinition(type);
        if (definition.GetGenericParameters().Count != 0)
            return IsValueTypeDef(module.Reader, definition)
                ? UnsafeAccessorBinding.TypeShape.Value : UnsafeAccessorBinding.TypeShape.Reference;
        return EnsureShape(GetClass(module, type)) switch
        {
            { IsEnum: true } => UnsafeAccessorBinding.TypeShape.Enum,
            { IsValueType: true } => UnsafeAccessorBinding.TypeShape.Value,
            _ => UnsafeAccessorBinding.TypeShape.Reference,
        };
    }

    private void ValidateUnsafeAccessorReference(Module caller, MemberReference reference, MethodInfo method, MethodSignature<TypeDesc> decoded)
    {
        var signature = caller.Reader.GetBlobReader(reference.Signature);
        if (!UnsafeAccessorBinding.GetterReceiver(signature).IsNil && decoded.ParameterTypes is [{ Class: { } receiver }]
            && method.Signature.ParameterTypes is [{ Class: { } declared }] && receiver == declared) return;
        var fieldEnum = UnsafeAccessorBinding.FieldEnum(signature);
        if (!fieldEnum.IsNil && decoded.ParameterTypes is [{ IsObject: true }]
            && method.Signature.ParameterTypes is [{ IsObject: true }] && decoded.ReturnType is { Kind: TypeKind.ByRef, Element.Class: { } result }
            && method.Signature.ReturnType is { Kind: TypeKind.ByRef, Element.Class: { } expected } && result == expected
            && ResolveAccessorType(caller, reference.Parent, true) is not null
            && ResolveAccessorType(caller, fieldEnum, true) is { } incoming
            && incoming.Module == expected.Module && incoming.Type == expected.Handle) return;
        if (BindUnsafeAccessor(method) is null) return;
        if (signature.RemainingBytes != 0 && signature.ReadSignatureHeader().RawValue == 0 &&
            decoded.ParameterTypes.Length == method.Signature.ParameterTypes.Length &&
            SameTypeArg(decoded.ReturnType, method.Signature.ReturnType) &&
            decoded.ParameterTypes.Zip(method.Signature.ParameterTypes).All(p => SameTypeArg(p.First, p.Second)) &&
            ResolveAccessorType(caller, reference.Parent, true) is { } identity &&
            identity.Module == method.Module && identity.Type == method.DeclaringClass.Handle) return;
        throw new NotSupportedException($"UnsafeAccessor {method.Name} requires its exact static signature and receiver type");
    }

    private IEnumerable<(Module Module, TypeDefinitionHandle Handle)> AccessorTypeCandidates(string ns, string name) =>
        TypeIndex().TryGetValue((ns, name), out var candidates) ? candidates : [];

    private (Module Module, TypeDefinitionHandle Type)? ResolveAccessorType(Module source, EntityHandle token, bool checkReferences)
    {
        if (checkReferences) return AssemblyTypeResolver.ResolveType(source, token, AccessorTypeCandidates, true);
        if (token.Kind == HandleKind.TypeDefinition) return (source, (TypeDefinitionHandle)token);
        if (token.Kind == HandleKind.TypeReference
            && ResolveTypeRef(source, (TypeReferenceHandle)token) is { Class: { } type })
            return (type.Module, type.Handle);
        return null;
    }
}
