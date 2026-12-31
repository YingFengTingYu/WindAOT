using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private sealed partial class ConstantEvaluator
    {
        private static bool SupportedStaticAttributes(Module module, FieldDefinition field)
        {
            var reader = module.Reader;
            foreach (var handle in field.GetCustomAttributes())
            {
                var ctor = reader.GetCustomAttribute(handle).Constructor;
                if (ctor.Kind != HandleKind.MemberReference
                    || reader.GetMemberReference((MemberReferenceHandle)ctor).Parent is not
                        { Kind: HandleKind.TypeReference } type
                    || !IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)type,
                        "FixedAddressValueTypeAttribute", "System.Runtime.CompilerServices"))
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
            && type.Fields.All(f => f.IsStatic || f.Type.FunctionSignature is { Convention: 0 });

        private bool IsFunctionTableResult(Module module, TypeDesc type) =>
            type.Class is { IsValueType: true, GenericArity: 0 } cls && cls.Module == module
            && ValueElement(module, cls.Handle, allowTable: true).Class == cls && IsFunctionTable(cls);

        private ConstValue LoadFunction(Module module, Instruction instruction)
        {
            var handle = SRME.EntityHandle(instruction.Token);
            if (handle.Kind != HandleKind.MethodDefinition
                || !module.MethodMap.TryGetValue((MethodDefinitionHandle)handle, out var method)
                || !method.IsStatic || method.IsVirtual || method.IsAbstract || method.IsUnmanagedCallersOnly
                || method.Signature.Header.RawValue != 0 || method.Name is ".ctor" or ".cctor"
                || method.DeclaringClass.GenericArity != 0 || method.DeclaringClass.IsIntrinsicType
                || method.IsRuntimeAsync || method.IsObfuscationTarget || method.InlineCppBody is not null
                || method.Rva == 0 || compilation.ReplacesReachableBody(method)
                || CoreIntrinsics.TryFindCallable(method, CallableBody.Refused, out _)
                || MethodCompiler.NeedsNfiErasedAdapter(method))
                throw new NotSupportedException("unsupported function pointer target");
            return ConstValue.Address(method);
        }

        private static void StoreFunctionSlot(InitialMember member, ConstValue value)
        {
            if (member.Field.Type.FunctionSignature is not { Convention: 0 } slot
                || value.MethodAddress is not { } method
                || slot.Types.Length != method.Signature.ParameterTypes.Length + 1
                || !Matches(slot.Types[0], method.Signature.ReturnType))
                throw new NotSupportedException("unsupported function pointer store");
            for (int i = 1; i < slot.Types.Length; i++)
                if (!Matches(slot.Types[i], method.Signature.ParameterTypes[i - 1]))
                    throw new NotSupportedException("function pointer parameter mismatch");
            member.Value.Fields[member.Field] = value;

            static bool Matches(TypeDesc slot, TypeDesc method) =>
                slot.Kind == TypeKind.Primitive && method.Kind == TypeKind.Primitive
                && slot.Primitive == method.Primitive && slot.Primitive is
                    >= PrimitiveTypeCode.Void and <= PrimitiveTypeCode.Double
                    or PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr;
        }

        private void ClearFunctionSlot(MethodInfo method, Instruction instruction, InitialMember member)
        {
            if (!member.Field.Type.IsFunctionPointer
                || compilation.ResolveTypeTokenForScan(method.Module, SRME.EntityHandle(instruction.Token), method.Context)
                    is not { IsFunctionPointer: true } type
                || IdentityMangle(type) != IdentityMangle(member.Field.Type))
                throw new NotSupportedException("expected a matching function pointer slot");
            member.Value.Fields.Remove(member.Field);
        }
    }
}
