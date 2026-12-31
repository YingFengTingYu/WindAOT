using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// The span itself is a value. Copies and slices share storage, and a
// managed pointer to a local refers to its slot even after reassignment.
internal readonly record struct InitialSpanType(PrimitiveTypeCode Element, bool ReadOnly);
internal sealed record InitialSpan(InitialArray Data, int Start, int Length, bool[]? Written, bool ReadOnly, byte[]? Rva = null)
{
    internal InitialSpanType Type => new(Data.Element.Primitive, ReadOnly);
}
internal sealed record InitialSpanItem(InitialSpan View, int Index);
internal sealed class InitialSpanSlot(InitialSpanType type)
{
    internal readonly InitialSpanType Type = type;
    internal InitialSpan? Value;
}

internal sealed class InitialStackMemory(int size)
{
    internal readonly int Size = size;
    internal bool Bound;
}

internal sealed partial class Compilation
{
    private sealed partial class ConstantEvaluator
    {
        // The ELEMENT_TYPE_GENERICINST prefix has already been consumed.
        private static InitialSpanType? ReadSpanType(Module module, ref BlobReader blob)
        {
            if (blob.ReadByte() != 0x11) return null; // ELEMENT_TYPE_VALUETYPE
            var handle = blob.ReadTypeHandle();
            if (handle.Kind != HandleKind.TypeReference || blob.ReadCompressedInteger() != 1)
                return null;
            bool readOnly = IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)handle, "ReadOnlySpan`1");
            if (!readOnly && !IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)handle, "Span`1"))
                return null;
            var element = (PrimitiveTypeCode)blob.ReadByte();
            return element is >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.UInt64
                ? new InitialSpanType(element, readOnly) : null;
        }

        private bool IsReadOnlySpan(TypeDesc type) =>
            type is { Kind: TypeKind.Class, Class: { Module.AssemblyName: "System.Private.CoreLib",
                Context.TypeArgs: [{ Kind: TypeKind.Primitive, Primitive: >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.UInt64 }] } cls }
            && compilation.GenericDefFullName(cls) == "System.ReadOnlySpan";

        private ConstValue RvaSpan(MethodInfo caller, Instruction token, Instruction call)
        {
            var module = caller.Module;
            var field = SRME.EntityHandle(token.Token);
            if (field.Kind != HandleKind.FieldDefinition
                || compilation.ResolveMethodHandle(module, SRME.EntityHandle(call.Token), caller.Context) is not
                    { Name: "CreateSpan", IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
                        DeclaringClass.FullName: "System.Runtime.CompilerServices.RuntimeHelpers",
                        Signature.ParameterTypes: [{ Class.FullName: "System.RuntimeFieldHandle" }],
                        Signature.ReturnType: var result, Context.MethodArgs: [var element] }
                || !IsReadOnlySpan(result) || element.Kind != TypeKind.Primitive
                || element.Primitive != result.Class!.Context.TypeArgs[0].Primitive
                || MethodCompiler.PrimitiveByteWidth(element.Primitive) is not { } width)
                throw new NotSupportedException("expected a primitive RVA span");
            var handle = (FieldDefinitionHandle)field;
            var definition = module.Reader.GetFieldDefinition(handle);
            if ((definition.Attributes & FieldAttributes.Static) == 0 || definition.GetRelativeVirtualAddress() == 0)
                throw new NotSupportedException("expected a static RVA field");
            var data = MethodCompiler.FieldRvaBlob(compilation, caller, handle, maxSize: 8192 * width);
            if (data.Length % width != 0)
                throw new NotSupportedException("misaligned span data length");
            int length = data.Length / width;
            Spend(length + 1);
            var array = new InitialArray(element, caller, token.Token, length);
            CopyRvaData(array, width, data);
            return ConstValue.Value(new InitialSpan(array, 0, length, null, true));
        }

        private ConstValue StringSpan(MethodInfo caller, Instruction call, ConstValue input)
        {
            if (input.Text is not { Length: <= 8192 } value
                || compilation.ResolveMethodHandle(caller.Module, SRME.EntityHandle(call.Token), caller.Context) is not
                    { Name: "AsSpan", IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
                        DeclaringClass.FullName: "System.MemoryExtensions", Signature.ParameterTypes: [{ IsString: true }],
                        Signature.ReturnType: var result }
                || !IsReadOnlySpan(result) || result.Class!.Context.TypeArgs[0].Primitive != PrimitiveTypeCode.Char)
                throw new NotSupportedException("expected a string span");
            Spend(value.Length + 1);
            var array = new InitialArray(TypeDesc.MakePrimitive(PrimitiveTypeCode.Char), caller, call.Token, value.Length);
            for (int i = 0; i < value.Length; i++) array.Bits[i] = value[i];
            return ConstValue.Value(new InitialSpan(array, 0, value.Length, null, true));
        }

        private ConstValue AllocateStack(ConstValue count)
        {
            if ((count.Kind != StackKind.I4 && !count.IsNative) || count.Bits is < 0 or > 8192)
                throw new NotSupportedException("unsupported stack allocation size");
            Spend((int)count.Bits + 1);
            return ConstValue.Address(new InitialStackMemory((int)count.Bits));
        }

        private static int SpanIndex(ConstValue value, int limit)
        {
            if (value.Kind != StackKind.I4 || value.Bits < 0 || value.Bits > limit)
                throw new NotSupportedException("invalid constant span range");
            return (int)value.Bits;
        }

        private ConstValue? SpanCall(MethodInfo caller, Instruction op, ConstValue[] stack, ref int top)
        {
            var module = caller.Module;
            var handle = SRME.EntityHandle(op.Token);
            if (handle.Kind != HandleKind.MemberReference)
                return null;
            var parent = module.Reader.GetMemberReference((MemberReferenceHandle)handle).Parent;
            if (parent.Kind != HandleKind.TypeSpecification)
                return null;
            var spec = module.Reader.GetTypeSpecification((TypeSpecificationHandle)parent);
            var blob = module.Reader.GetBlobReader(spec.Signature);
            if (blob.ReadByte() != 0x15 || ReadSpanType(module, ref blob) is not { } type || blob.RemainingBytes != 0)
                return null;
            var element = type.Element;

            // Check the resolved CoreLib method as well as the local signature.
            if (compilation.ResolveMethodHandle(module, handle, caller.Context) is not
                { Module.AssemblyName: "System.Private.CoreLib", DeclaringClass: var owner } method
                || compilation.GenericDefFullName(owner) != (type.ReadOnly ? "System.ReadOnlySpan" : "System.Span"))
                throw new NotSupportedException("expected a CoreLib span method");
            var parameters = method.Signature.ParameterTypes;
            var result = method.Signature.ReturnType;
            bool construct = op.OpCode == ILOpCode.Newobj;
            int count = parameters.Length + (method.IsStatic || construct ? 0 : 1);
            if (count > top)
                throw new NotSupportedException("missing span arguments");
            top -= count;
            if (construct && type.ReadOnly && element == PrimitiveTypeCode.Byte
                && method.Name == ".ctor" && !method.IsStatic && result.IsVoid
                && parameters is [{ Kind: TypeKind.Pointer, Element.IsVoid: true }, { Primitive: PrimitiveTypeCode.Int32 }]
                && stack[top] is { Kind: StackKind.Ptr, Data: { Type: null, Bytes: var bytes } })
            {
                int length = SpanIndex(stack[top + 1], bytes.Length);
                Spend(length + 1);
                var data = new InitialArray(TypeDesc.MakePrimitive(element), caller, op.Token, length);
                CopyRvaData(data, 1, bytes);
                return ConstValue.Value(new InitialSpan(data, 0, length, null, true, bytes));
            }
            if (construct && !type.ReadOnly && method.Name == ".ctor" && !method.IsStatic && result.IsVoid
                && parameters is [{ Kind: TypeKind.Pointer, Element.IsVoid: true }, { Primitive: PrimitiveTypeCode.Int32 }]
                && stack[top].Memory is { Bound: false } allocation)
            {
                // Bind a stack allocation exactly once. No reinterpretation, raw
                // pointer arithmetic or stack address may escape this evaluation.
                int width = MethodCompiler.PrimitiveByteWidth(element)!.Value;
                int length = SpanIndex(stack[top + 1], allocation.Size / width);
                allocation.Bound = true;
                var data = new InitialArray(TypeDesc.MakePrimitive(element), caller, op.Token, length);
                return ConstValue.Value(new InitialSpan(data, 0, length, new bool[length], false));
            }
            if (parameters is [{ Kind: TypeKind.SZArray, Element: { Kind: TypeKind.Primitive } item }]
                && item.Primitive == element && stack[top].Array is { } array
                && array.Element.Kind == TypeKind.Primitive && array.Element.Primitive == element
                && (construct && method.Name == ".ctor" && !method.IsStatic && result.IsVoid
                    || !construct && method.Name == "op_Implicit" && method.IsStatic && result.Class == owner))
                return ConstValue.Value(new InitialSpan(array, 0, array.Bits.Length, null, type.ReadOnly));

            if (construct || method.IsStatic || stack[top].Kind != StackKind.Ptr
                || stack[top].SpanSlot?.Value is not { } span || span.Type != type
                || parameters.Any(t => t.Kind != TypeKind.Primitive || t.Primitive != PrimitiveTypeCode.Int32))
                throw new NotSupportedException("unsupported span call");
            if (method.Name == "get_Length" && parameters.Length == 0 && result.Primitive == PrimitiveTypeCode.Int32)
                return ConstValue.I4(span.Length);
            if (method.Name == "get_Item" && parameters.Length == 1
                && result.Kind == TypeKind.ByRef && result.Element?.Primitive == element)
                return ConstValue.Address(new InitialSpanItem(span, span.Start + SpanIndex(stack[top + 1], span.Length - 1)));
            if (method.Name == "Slice" && parameters.Length is 1 or 2 && result.Class == owner)
            {
                int start = SpanIndex(stack[top + 1], span.Length);
                int remaining = span.Length - start;
                int length = parameters.Length == 1 ? remaining : SpanIndex(stack[top + 2], remaining);
                return ConstValue.Value(span with { Start = span.Start + start, Length = length });
            }
            throw new NotSupportedException("unsupported span member");
        }

        private static ConstValue LoadSpanItem(InitialSpanItem item, ILOpCode op)
        {
            if (item.View.Written is { } written && !written[item.Index])
                throw new NotSupportedException("read of uninitialized stack storage");
            var load = op switch
            {
                ILOpCode.Ldind_i1 => ILOpCode.Ldelem_i1,
                ILOpCode.Ldind_u1 => ILOpCode.Ldelem_u1,
                ILOpCode.Ldind_i2 => ILOpCode.Ldelem_i2,
                ILOpCode.Ldind_u2 => ILOpCode.Ldelem_u2,
                ILOpCode.Ldind_i4 or ILOpCode.Ldind_u4 => ILOpCode.Ldelem_i4,
                ILOpCode.Ldind_i8 => ILOpCode.Ldelem_i8,
                _ => throw new NotSupportedException("unsupported span element load"),
            };
            return LoadElement(load, ConstValue.Reference(item.View.Data), ConstValue.I4(item.Index));
        }

        private static void StoreSpanItem(Module module, InitialSpanItem item, Instruction op, ConstValue value)
        {
            if (item.View.ReadOnly)
                throw new NotSupportedException("cannot write through a readonly span");
            var store = op.OpCode switch
            {
                ILOpCode.Stind_i1 => ILOpCode.Stelem_i1,
                ILOpCode.Stind_i2 => ILOpCode.Stelem_i2,
                ILOpCode.Stind_i4 => ILOpCode.Stelem_i4,
                ILOpCode.Stind_i8 => ILOpCode.Stelem_i8,
                _ => throw new NotSupportedException("unsupported span element store"),
            };
            StoreElement(module, op with { OpCode = store }, ConstValue.Reference(item.View.Data), ConstValue.I4(item.Index), value);
            if (item.View.Written is { } written) written[item.Index] = true;
        }
    }
}
