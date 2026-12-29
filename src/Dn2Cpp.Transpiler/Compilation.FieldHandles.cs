using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // A FieldDef is module-local. A MemberRef names the same definition
    // through a TypeSpec in the caller's generic context.
    internal FieldInfo? ResolveFieldToken(MethodInfo caller, EntityHandle token, out EntityHandle declaringToken)
    {
        declaringToken = default;
        var owner = ResolveFieldClass(caller, token);
        if (owner is null)
            return null;
        if (token.Kind == HandleKind.FieldDefinition)
            return EnsureShape(owner).Fields.FirstOrDefault(f => f.Handle == (FieldDefinitionHandle)token);

        var reader = caller.Module.Reader;
        var member = reader.GetMemberReference((MemberReferenceHandle)token);
        string name = reader.GetString(member.Name);
        var signature = member.DecodeFieldSignature(SigProvider, owner.Context);
        for (var level = owner; level is not null; level = level.BaseClass)
            foreach (var field in EnsureShape(level).Fields)
                if (field.Name == name && SameTypeArg(field.Type, signature))
                {
                    if (level == owner)
                        declaringToken = member.Parent;
                    return field;
                }
        return null;
    }

    private void ReachFieldHandle(MethodInfo caller, EntityHandle token)
    {
        // InitializeArray and CreateSpan consume the raw bytes, not reflection metadata.
        if (token.Kind == HandleKind.FieldDefinition
            && caller.Module.Reader.GetFieldDefinition((FieldDefinitionHandle)token).GetRelativeVirtualAddress() != 0)
            return;
        ReachFieldHandle(ResolveFieldToken(caller, token, out _));
    }

    private void ReachFieldHandle(FieldInfo? field)
    {
        if (field is null || field.Handle.IsNil)
            return;
        var owner = field.DeclaringClass;
        if (ContainsCanonPlaceholder(owner) || ContainsGenericVar(owner))
            return;
        NoteReflectionMetadataOwner(owner);
        EmitRowOwnerInFull(owner);
        NoteTypeIdentityClosure(TypeDesc.MakeClass(owner));
        ReachReflectedField(field, reads: true);
    }

    // A compatible generic context can select a different closed row of
    // the same FieldDef. Propagate its substituted FieldType to later sites.
    private RResolved ResolveScopedField(RResolved handles, RResolved scopes)
    {
        var owners = ClassesOf(scopes);
        if (owners.Count == 0)
            return handles;
        var result = new RResolved { Unknown = handles.Unknown };
        if (scopes.Unknown is not null)
            result.Merge(handles);
        foreach (var entry in handles.Items)
        {
            if (entry.Field is not { } field)
            {
                result.Add(entry);
                continue;
            }
            var declaration = field.DeclaringClass;
            foreach (var owner in owners)
            {
                if (owner == declaration)
                    result.Add(entry);
                else if (!field.IsStatic && owner.Module == declaration.Module && owner.Handle == declaration.Handle
                    && EnsureShape(owner).Fields.FirstOrDefault(f => f.Handle == field.Handle) is { } rebound)
                    result.Add(new REntity { Kind = REntityKind.Field, Owner = owner, Field = rebound });
            }
        }
        return result;
    }

    private void ReachScopedField(RResolved handles, RResolved scopes)
    {
        var fields = ResolveScopedField(handles, scopes);
        foreach (var entry in fields.Items)
            if (entry.Field is { } field)
                ReachFieldHandle(field);
        // A handle stored in a closure or integer can lose its provenance.
        // Only instance fields can rebind, and only reference arguments can
        // vary. Restrict fallback to the supplied closed declaring types.
        if (handles.Unknown is null && handles.Items.Any(e => e.Field is not null))
            return;
        foreach (var owner in ClassesOf(scopes))
            if (owner.Context.TypeArgs.Any(IsReferenceArg) && !ContainsGenericVar(owner) && !ContainsCanonPlaceholder(owner))
                foreach (var field in EnsureShape(owner).Fields)
                    if (!field.IsStatic)
                        ReachFieldHandle(field);
    }
}

internal static partial class CoreIntrinsics
{
    // Only the two CoreCLR FieldDesc conversions require a native representation.
    // Equality, hashing, boxing and ToIntPtr use CoreLib's own IL.
    internal static bool IsFieldHandleAccess(MethodInfo method)
    {
        if (method.Name is not ("get_Value" or "FromIntPtr") || method.Rva == 0
            || method.Module.AssemblyName != "System.Private.CoreLib" || method.DeclaringClass.Module != method.Module
            || method.DeclaringClass.FullName != "System.RuntimeFieldHandle" || method.Signature.GenericParameterCount != 0)
            return false;
        var signature = method.Signature;
        return method.Name == "get_Value"
            ? !method.IsStatic && signature.ParameterTypes.Length == 0
                && signature.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr }
            : method.IsStatic && signature.ReturnType.Class == method.DeclaringClass
                && signature.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr }];
    }
}

internal sealed partial class MethodCompiler
{
    private (ClassInfo Type, FieldInfo Field) FieldHandleLayout()
    {
        var type = Comp.CoreLibSystemType("RuntimeFieldHandle")
            ?? throw new NotSupportedException("Missing System.RuntimeFieldHandle");
        Comp.EnsureCompleted(type);
        var field = type.Fields.SingleOrDefault(f => !f.IsStatic && f.Name == "m_ptr"
            && f.Type.Class?.FullName == "System.IRuntimeFieldInfo")
            ?? throw new NotSupportedException("Unexpected RuntimeFieldHandle layout");
        Comp.NoteForceEmit(type);
        return (type, field);
    }

    private void PushFieldHandle(string member)
    {
        var (type, field) = FieldHandleLayout();
        string temp = NewTemp(type.CppStructName);
        Emit($"{temp}.{field.CppAccess} = ({CppTypes.FieldOf(field)})({member});");
        PushEntry(new StackEntry(temp, StackKind.Struct, type.CppStructName) { StaticType = TypeDesc.MakeClass(type) });
    }

    private void LoadFieldToken(EntityHandle token)
    {
        var field = Comp.ResolveFieldToken(_method, token, out var declaringToken);
        if (field is null || field.Handle.IsNil)
            throw new NotSupportedException($"Cannot resolve field token in {_method.DeclaringClass.FullName}.{_method.Name}");
        var owner = TypeDesc.MakeClass(field.DeclaringClass);
        // A shared body can use the declaring TypeSpec's existing dictionary
        // slot. An inherited field instead needs the actual declaring owner.
        string? info = declaringToken.IsNil ? TypeInfoExpr(owner) : TypeInfoExpr(owner, SRME.GetToken(declaringToken));
        if (info is null)
            throw new NotSupportedException($"Field token has no declaring type: {field.DeclaringClass.FullName}.{field.Name}");
        PushFieldHandle($"dn2cpp_fieldref_for_token({info}, {SRME.GetToken(field.Handle)})");
    }

    private void FieldFromHandle(bool scoped)
    {
        string scope = scoped ? Cast(Pop(), "const Dn2CppTypeInfo*") : "nullptr";
        var value = Pop();
        var (type, field) = FieldHandleLayout();
        if (value.Kind != StackKind.Struct || value.CppType != type.CppStructName)
            throw new NotSupportedException($"GetFieldFromHandle requires a RuntimeFieldHandle, got {value.CppType}");
        string member = $"(Dn2CppFieldRef*)({StructLValue(value)}.{field.CppAccess})";
        Push(StackKind.Ref, "Dn2CppObject*",
            $"(Dn2CppObject*)dn2cpp_fieldref_from_handle({member}, {scope}, {(scoped ? 1 : 0)})");
    }

    private void EmitFieldHandleAccess(MethodInfo callee)
    {
        var argument = Pop();
        if (callee.Name == "FromIntPtr")
            PushFieldHandle($"dn2cpp_fieldref_from_intptr((intptr_t)({argument.Expr}))");
        else
        {
            var (type, field) = FieldHandleLayout();
            var result = callee.Signature.ReturnType;
            Push(CppTypes.KindOf(result), CppTypes.Of(result),
                $"(intptr_t)(({type.CppStructName}*)({argument.Expr}))->{field.CppAccess}");
        }
    }
}
