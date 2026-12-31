using System.Collections.Immutable;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed record InitialFieldAddress(FieldInfo Field, bool Native);

internal sealed partial class Compilation
{
    private sealed partial class ConstantEvaluator
    {
        private static bool IsAddressType(TypeDesc type) => type is
            { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr }
            or { Kind: TypeKind.Pointer, IsFunctionPointer: false, Element.Primitive: PrimitiveTypeCode.Void };

        private static bool IsAddressHelper(MethodInfo method) => method.IsStatic
            && method.Signature.ParameterTypes.Length == 0 && IsAddressType(method.Signature.ReturnType);

        private ConstValue AddressDependency(FieldInfo field, int depth)
        {
            var fields = ReadOnlyFields(field.DeclaringClass, depth);
            if (!fields.TryGetValue(field, out var value) || value.Capability is not null
                || !(value.Scalar.Struct is { } table && IsFunctionTable(table.Type)
                    || field.Type is { Kind: TypeKind.Primitive,
                        Primitive: >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.UInt64 }))
                throw new NotSupportedException("unsupported readonly static address");
            // Never lend the mutable storage of another evaluator to this one.
            return ConstValue.Address(new InitialFieldAddress(field, Native: false));
        }

        private ConstValue? TablePointer(MethodInfo caller, EntityHandle handle, ConstValue source)
        {
            if (source.Kind != StackKind.Ptr || source.FieldAddress is { Native: true }
                || (source.FieldAddress?.Field ?? source.Struct?.Storage) is not { } field)
                return null;
            if (compilation.ResolveMethodHandle(caller.Module, handle, caller.Context) is not
                { IsStatic: true, DeclaringClass.FullName: "System.Runtime.CompilerServices.Unsafe",
                    Module.AssemblyName: "System.Private.CoreLib", Context.MethodArgs: [var type],
                    Signature.ParameterTypes: [{ Kind: TypeKind.ByRef, Element: { } argument }] } method
                || IdentityMangle(type) != IdentityMangle(field.Type)
                || IdentityMangle(argument) != IdentityMangle(field.Type))
                return null;
            if (method.Name == "AsRef" && method.Signature.ReturnType is { Kind: TypeKind.ByRef, Element: { } result }
                && IdentityMangle(result) == IdentityMangle(type))
                return source;
            if (method.Name != "AsPointer" || method.Signature.ReturnType is not
                { Kind: TypeKind.Pointer, Element.Primitive: PrimitiveTypeCode.Void })
                return null;
            return ConstValue.Address(new InitialFieldAddress(field, Native: true));
        }

        private ConstValue LoadTable(MethodInfo method, Instruction op, InitialFieldAddress address, int depth)
        {
            var field = address.Field;
            var fields = field.DeclaringClass == initializer!.DeclaringClass ? Fields! : ReadOnlyFields(field.DeclaringClass, depth);
            if (!fields.TryGetValue(field, out var entry) || entry.Scalar.Struct is not { } source
                || ValueElement(method.Module, SRME.EntityHandle(op.Token), allowTable: true).Class is not { } type)
                throw new NotSupportedException("unsupported indirect table load");
            var result = new InitialStruct(type);
            CopySlots(source, result, type);
            return ConstValue.Value(result);
        }

        private void StoreTable(MethodInfo method, Instruction op, ConstValue address, ConstValue contents)
        {
            if (address.FieldAddress is not { Native: true, Field: { } field }
                || field.DeclaringClass != initializer!.DeclaringClass
                || !Fields!.TryGetValue(field, out var entry) || entry.Scalar.Struct is not { } destination
                || contents is not { Kind: StackKind.Struct, Struct: { } source }
                || source.Type.Module != method.Module || source.Type.Handle != SRME.EntityHandle(op.Token))
                throw new NotSupportedException("unsupported indirect table store");
            CopySlots(source, destination, source.Type);
        }

        private void CopySlots(InitialStruct source, InitialStruct destination, ClassInfo prefix)
        {
            Spend(source.Type.Fields.Count + destination.Type.Fields.Count + 1);
            if (!IsFunctionTable(source.Type) || !IsFunctionTable(destination.Type))
                throw new NotSupportedException("expected two function pointer tables");
            var from = source.Type.Fields.Where(f => !f.IsStatic).ToArray();
            var to = destination.Type.Fields.Where(f => !f.IsStatic).ToArray();
            int count = prefix == source.Type ? from.Length : to.Length;
            if (count > from.Length || count > to.Length)
                throw new NotSupportedException("function pointer copy exceeds its storage");
            for (int i = 0; i < count; i++)
            {
                if (IdentityMangle(from[i].Type) != IdentityMangle(to[i].Type)
                    || SlotConvention(from[i]) != SlotConvention(to[i]))
                    throw new NotSupportedException("incompatible function pointer slots");
                if (source.Fields.TryGetValue(from[i], out var slot))
                    destination.Fields[to[i]] = slot;
                else
                    destination.Fields.Remove(to[i]);
            }
        }

        private static bool SupportedInitialFieldAttributes(Module module, FieldDefinition field)
        {
            var reader = module.Reader;
            foreach (var handle in field.GetCustomAttributes())
            {
                var ctor = reader.GetCustomAttribute(handle).Constructor;
                if (ctor.Kind != HandleKind.MemberReference
                    || reader.GetMemberReference((MemberReferenceHandle)ctor).Parent is not
                        { Kind: HandleKind.TypeReference } type)
                    return false;
                var reference = (TypeReferenceHandle)type;
                const string compiler = "System.Runtime.CompilerServices";
                if (IsRuntimeSystemTypeReference(module, reference, "NullableAttribute", compiler))
                    continue;
                if ((field.Attributes & System.Reflection.FieldAttributes.Static) != 0
                    ? !IsRuntimeSystemTypeReference(module, reference, "FixedAddressValueTypeAttribute", compiler)
                    : !IsRuntimeSystemTypeReference(module, reference, "CompilerGeneratedAttribute", compiler)
                        && !IsRuntimeSystemTypeReference(module, reference, "DebuggerBrowsableAttribute", "System.Diagnostics"))
                    return false;
            }
            return true;
        }

        // TypePreinit.VTableLikeStructValue accepts only consecutive function
        // pointer slots. No integer, native handle or GC reference can alias one.
        private static bool IsFunctionTable(ClassInfo type) =>
            type is { IsValueType: true, GenericArity: 0, IsAutoLayout: false, IsExplicitLayout: false,
                LayoutPack: 0, LayoutSize: 0, InlineArrayLength: 0 }
            && type.Fields.Any(f => !f.IsStatic)
            && type.Fields.All(f => f.IsStatic || f.Type.FunctionSignature is { Convention: 0 or 9 });

        private bool IsFunctionTableResult(Module module, TypeDesc type) =>
            type.Class is { IsValueType: true, GenericArity: 0 } cls && cls.Module == module
            && ValueElement(module, cls.Handle, allowTable: true).Class == cls && IsFunctionTable(cls);

        private ConstValue LoadFunction(Module module, Instruction instruction)
        {
            var handle = SRME.EntityHandle(instruction.Token);
            if (handle.Kind != HandleKind.MethodDefinition
                || !module.MethodMap.TryGetValue((MethodDefinitionHandle)handle, out var method)
                || !method.IsStatic || method.IsVirtual || method.IsAbstract || method.UnmanagedEntryPoint is not null
                || method.Signature.Header.RawValue != 0 || method.Name is ".ctor" or ".cctor"
                || method.DeclaringClass.GenericArity != 0 || method.DeclaringClass.IsIntrinsicType
                || method.IsRuntimeAsync || method.IsObfuscationTarget || method.InlineCppBody is not null
                || method.Rva == 0 || compilation.ReplacesReachableBody(method)
                || CoreIntrinsics.TryFindCallable(method, CallableBody.Refused, out _)
                || MethodCompiler.NeedsNfiErasedAdapter(method))
                throw new NotSupportedException("unsupported function pointer target");
            return ConstValue.Address(method);
        }

        // CLR type identity deliberately normalizes unmanaged calling conventions.
        // Publishing an address also requires the concrete call ABI. Inspect the
        // field signature and UCO attribute before using the normal ldftn target.
        private enum SlotAbi { Managed, Platform, MemberFunction, Cdecl, Stdcall }

        private static SlotAbi SlotConvention(FieldInfo field)
        {
            var module = field.DeclaringClass.Module;
            var reader = module.Reader;
            var blob = reader.GetBlobReader(reader.GetFieldDefinition(field.Handle).Signature);
            if (blob.ReadSignatureHeader().Kind != SignatureKind.Field
                || blob.ReadSignatureTypeCode() != SignatureTypeCode.FunctionPointer)
                throw new NotSupportedException("expected a direct function pointer field");
            var convention = blob.ReadSignatureHeader().RawValue switch
            {
                0 => SlotAbi.Managed,
                1 => SlotAbi.Cdecl,
                2 => SlotAbi.Stdcall,
                9 => SlotAbi.Platform,
                _ => throw new NotSupportedException("unsupported function pointer convention"),
            };
            blob.ReadCompressedInteger(); // parameter count
            var code = blob.ReadSignatureTypeCode();
            if (code == SignatureTypeCode.OptionalModifier && convention == SlotAbi.Platform
                && blob.ReadTypeHandle() is { Kind: HandleKind.TypeReference } marker
                && IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)marker, "CallConvMemberFunction",
                    "System.Runtime.CompilerServices"))
            {
                convention = SlotAbi.MemberFunction;
                code = blob.ReadSignatureTypeCode();
            }
            if (code is SignatureTypeCode.OptionalModifier or SignatureTypeCode.RequiredModifier)
                throw new NotSupportedException("unsupported function pointer modifier");
            return convention;
        }

        private static SlotAbi TargetConvention(MethodInfo method)
        {
            if (!method.IsUnmanagedCallersOnly)
                return SlotAbi.Managed;
            var module = method.Module;
            var reader = module.Reader;
            foreach (var handle in reader.GetMethodDefinition(method.Handle).GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(handle);
                var ctor = attribute.Constructor;
                if (ctor.Kind != HandleKind.MemberReference
                    || reader.GetMemberReference((MemberReferenceHandle)ctor).Parent is not
                        { Kind: HandleKind.TypeReference } type
                    || module.Owner.ResolveTypeRef(module, (TypeReferenceHandle)type)?.Class is not
                        { FullName: "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute",
                            Module.AssemblyName: "System.Private.CoreLib" })
                    continue;
                var args = attribute.DecodeValue(module.Owner.AttrProvider).NamedArguments;
                if (args.Length == 0)
                    return SlotAbi.Platform;
                if (args is [{ Name: "CallConvs", Value: ImmutableArray<CustomAttributeTypedArgument<TypeDesc>> markers }]
                    && markers is [{ Value: TypeDesc { Class: { Module.AssemblyName: "System.Private.CoreLib" } marker } }])
                    return marker.FullName switch
                    {
                        "System.Runtime.CompilerServices.CallConvMemberFunction" => SlotAbi.MemberFunction,
                        "System.Runtime.CompilerServices.CallConvCdecl" => SlotAbi.Cdecl,
                        "System.Runtime.CompilerServices.CallConvStdcall" => SlotAbi.Stdcall,
                        _ => throw new NotSupportedException("unsupported unmanaged method convention"),
                    };
                break;
            }
            throw new NotSupportedException("unsupported unmanaged method attribute");
        }

        private static void StoreFunctionSlot(InitialMember member, ConstValue value)
        {
            if (member.Field.Type.FunctionSignature is not { } slot
                || value.MethodAddress is not { } method
                || SlotConvention(member.Field) != TargetConvention(method)
                || slot.Types.Length != method.Signature.ParameterTypes.Length + 1
                || !Matches(slot.Types[0], method.Signature.ReturnType))
                throw new NotSupportedException("unsupported function pointer store");
            for (int i = 1; i < slot.Types.Length; i++)
                if (!Matches(slot.Types[i], method.Signature.ParameterTypes[i - 1]))
                    throw new NotSupportedException("function pointer parameter mismatch");
            member.Value.Fields[member.Field] = value;

            static bool Matches(TypeDesc slot, TypeDesc method)
            {
                bool pointer = false;
                while (slot is { Kind: TypeKind.Pointer, IsFunctionPointer: false }
                    && method is { Kind: TypeKind.Pointer, IsFunctionPointer: false })
                {
                    slot = slot.Element!;
                    method = method.Element!;
                    pointer = true;
                }
                return pointer && slot.Class is { IsValueType: true, GenericArity: 0 } value && method.Class == value
                    || slot.Kind == TypeKind.Primitive && method.Kind == TypeKind.Primitive
                    && slot.Primitive == method.Primitive && slot.Primitive is
                        >= PrimitiveTypeCode.Void and <= PrimitiveTypeCode.Double
                        or PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr;
            }
        }

        private void ClearFunctionSlot(MethodInfo method, Instruction instruction, InitialMember member)
        {
            if (member.Field.Type.FunctionSignature is not { Convention: 0 }
                || compilation.ResolveTypeTokenForScan(method.Module, SRME.EntityHandle(instruction.Token), method.Context)
                    is not { IsFunctionPointer: true } type
                || IdentityMangle(type) != IdentityMangle(member.Field.Type))
                throw new NotSupportedException("expected a matching function pointer slot");
            member.Value.Fields.Remove(member.Field);
        }
    }
}
