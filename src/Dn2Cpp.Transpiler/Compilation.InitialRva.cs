using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// A view of immutable image data. Only a checked reinterpretation gives
// these bytes a structure type, and only ldobj turns it into a value.
internal sealed record InitialData(byte[] Bytes, ClassInfo? Type = null);

internal sealed partial class Compilation
{
    private sealed partial class ConstantEvaluator
    {
        // Restrict raw structure loads to sequential, padding-free integer
        // fields at both pointer widths. The emitter checks the target size.
        private int? PayloadSize(TypeDesc type)
        {
            if (type.Kind != TypeKind.Class || type.Class is not { IsValueType: true, IsEnum: false, GenericArity: 0,
                    IsByRefLike: false, IsExplicitLayout: false, IsAutoLayout: false,
                    LayoutSize: 0, LayoutPack: 0, InlineArrayLength: 0, IntrinsicCppName: null,
                    IsIntrinsicType: false } cls)
                return null;
            compilation.EnsureShape(cls);
            Spend(cls.Fields.Count + 1);
            int size = 0, alignment = 1;
            foreach (var field in cls.Fields)
            {
                if (field.IsStatic) continue;
                if (field.Type.Kind != TypeKind.Primitive
                    || field.Type.Primitive is < PrimitiveTypeCode.SByte or > PrimitiveTypeCode.UInt64
                    || MethodCompiler.PrimitiveByteWidth(field.Type.Primitive) is not { } width
                    || size % width != 0)
                    return null;
                size += width;
                alignment = Math.Max(alignment, width);
            }
            return size > 0 && size % alignment == 0 ? size : null;
        }

        private ConstValue? AddressRva(MethodInfo method, Instruction op)
        {
            var token = SRME.EntityHandle(op.Token);
            if (token.Kind != HandleKind.FieldDefinition)
                return null;
            var handle = (FieldDefinitionHandle)token;
            var module = method.Module;
            var field = module.Reader.GetFieldDefinition(handle);
            if (field.GetRelativeVirtualAddress() == 0)
                return null;
            const FieldAttributes required = FieldAttributes.Static | FieldAttributes.InitOnly | FieldAttributes.HasFieldRVA;
            if ((field.Attributes & required) != required || field.GetCustomAttributes().Count != 0
                || compilation.GetTypeDescForDefinition(module, field.GetDeclaringType()).Class is not
                    { GenericArity: 0, DeclaredStaticCctor: null })
                throw new NotSupportedException("expected immutable RVA data without an initializer");
            var data = MethodCompiler.FieldRvaBlob(compilation, method, handle, maxSize: 8192);
            Spend(data.Length + 1);
            return ConstValue.Address(new InitialData(data));
        }

        private ConstValue DataReference(MethodInfo caller, Instruction op, ConstValue source)
        {
            var handle = SRME.EntityHandle(op.Token);
            if (compilation.ResolveMethodHandle(caller.Module, handle, caller.Context) is not
                { IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
                  Signature.ParameterTypes: [var arg], Signature.ReturnType: { Kind: TypeKind.ByRef, Element: { } result } } target)
                throw new NotSupportedException("unsupported constant data reference");
            if (source.Span is { Rva: not null, ReadOnly: true, Length: > 0 } span
                && target.DeclaringClass.FullName == "System.Runtime.InteropServices.MemoryMarshal"
                && target.Name == "GetReference" && target.Context.MethodArgs is [{ Primitive: PrimitiveTypeCode.Byte }]
                && IsReadOnlySpan(arg) && arg.Class!.Context.TypeArgs[0].Primitive == PrimitiveTypeCode.Byte
                && result.Primitive == PrimitiveTypeCode.Byte)
                return ConstValue.Address(new InitialSpanItem(span, span.Start));

            if (source.SpanItem is { View: { Rva: { } bytes, ReadOnly: true } view, Index: var index }
                && target.DeclaringClass.FullName == "System.Runtime.CompilerServices.Unsafe"
                && target.Name == "As" && target.Context.MethodArgs is [{ Primitive: PrimitiveTypeCode.Byte }, var type]
                && arg is { Kind: TypeKind.ByRef, Element.Primitive: PrimitiveTypeCode.Byte }
                && result.Class == type.Class && PayloadSize(type) is { } size
                && index >= view.Start && size <= view.Start + view.Length - index)
            {
                Spend(size);
                return ConstValue.Address(new InitialData(bytes.AsSpan(index, size).ToArray(), type.Class));
            }
            throw new NotSupportedException("unsupported cast or insufficient readonly data");
        }

        private ConstValue LoadPayload(MethodInfo method, Instruction op, ConstValue address)
        {
            if (address is not { Kind: StackKind.Ptr, Data: { Type: not null } data }
                || compilation.ResolveTypeTokenForScan(method.Module, SRME.EntityHandle(op.Token), method.Context)?.Class != data.Type)
                throw new NotSupportedException("expected an address of the declared payload type");
            return ConstValue.Value(data);
        }
    }
}
