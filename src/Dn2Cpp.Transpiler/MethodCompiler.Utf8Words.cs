using System.Reflection.Metadata;
using Token = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // In a little-endian implementation CoreLib the linker may discard the
    // opposite branches of the packed UTF-8 loops. Detect the discarded
    // BitConverter test immediately before a little-endian-only mask. An
    // intact conditional must still observe the target's actual byte order.
    private bool HasFoldedUtf8Words(List<Instruction> code)
    {
        if (_module.AssemblyName != "System.Private.CoreLib" || !_method.IsStatic
            || _method.DeclaringClass.Module != _module)
            return false;

        bool Owner(string ns, string name) =>
            BinaryIntegerEndianContract.IsNamedType(_reader, _method.DeclaringClass.Handle, ns, name);
        if (_method.Name == "GetPointerToFirstInvalidChar" && Owner("System.Text.Unicode", "Utf16Utility"))
        {
            // A no-op endian branch precedes the UTF-16 surrogate pair test.
            for (int i = 2; i < code.Count; ++i)
                if (code[i].OpCode == ILOpCode.Ldc_i4 && code[i].Operand == unchecked((int)0xdc00d800)
                    && code[i - 1].OpCode is ILOpCode.Brtrue_s or ILOpCode.Brtrue
                    && code[i - 1].Operand == code[i].Offset && IsCoreLibLittleEndianFlag(code[i - 2]))
                    return true;
            return false;
        }
        if (_method.Name == "GetIndexOfFirstNonAsciiByte_Vector" && Owner("System.Text", "Ascii"))
        {
            // The pre-folded UInt16 tail jumps straight to the same trailing
            // zero counter as the UInt32 loop. Both expect first byte in low bits.
            for (int i = 2; i + 2 < code.Count; ++i)
                if (code[i].OpCode == ILOpCode.Ldarg_0 && code[i + 1].OpCode == ILOpCode.Ldc_i4_2
                    && code[i + 2].OpCode == ILOpCode.Add && IsCoreLibLittleEndianFlag(code[i - 2])
                    && code[i - 1].OpCode is ILOpCode.Brtrue_s or ILOpCode.Brtrue
                    && code[i - 1].Operand > code[i].Offset)
                    return true;
            return false;
        }
        if (_method.Name is not ("TranscodeToUtf16" or "GetPointerToFirstInvalidByte")
            || !Owner("System.Text.Unicode", "Utf8Utility"))
            return false;
        for (int i = 3; i < code.Count; i++)
        {
            if (code[i].OpCode != ILOpCode.Call || code[i - 2].OpCode != ILOpCode.Pop
                || !IsCoreLibLittleEndianFlag(code[i - 3])
                || Token.EntityHandle(code[i].Token) is not { Kind: HandleKind.MethodDefinition } handle)
                continue;
            var mask = _reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            if (mask.GetDeclaringType() == _method.DeclaringClass.Handle
                && _reader.StringComparer.Equals(mask.Name, "UInt32BeginsWithValidUtf8TwoByteSequenceLittleEndian"))
                return true;
        }
        return false;
    }

    private bool IsCoreLibLittleEndianFlag(Instruction instruction)
    {
        if (instruction.OpCode != ILOpCode.Ldsfld
            || Token.EntityHandle(instruction.Token) is not { Kind: HandleKind.FieldDefinition } handle)
            return false;
        var field = _reader.GetFieldDefinition((FieldDefinitionHandle)handle);
        return _reader.StringComparer.Equals(field.Name, "IsLittleEndian")
            && BinaryIntegerEndianContract.IsNamedType(_reader, field.GetDeclaringType(), "System", "BitConverter");
    }

    // Keep the CoreLib validation, fallback, span limits and status codes.
    // Only its packed input words are little-endian. Each UTF-16 code unit
    // is stored in native byte order, including both halves of a surrogate.
    private bool TryEmitFoldedUtf8Word(Instruction instruction)
    {
        if (IsCoreLibLittleEndianFlag(instruction))
        {
            Push(StackKind.I4, "int32_t", "1");
            return true;
        }
        if (instruction.OpCode == ILOpCode.Ldind_u4 && _method.Name == "GetPointerToFirstInvalidByte")
        {
            TranslateWithPendingReferenceBarriers(instruction);
            AdjustWord(PrimitiveTypeCode.UInt32);
            return true;
        }
        if (instruction.OpCode != ILOpCode.Call)
            return false;

        var handle = Token.EntityHandle(instruction.Token);
        if (handle.Kind == HandleKind.MethodDefinition && _method.Name == "TranscodeToUtf16")
        {
            var widen = _reader.GetMethodDefinition((MethodDefinitionHandle)handle);
            if (!_reader.StringComparer.Equals(widen.Name, "WidenFourAsciiBytesToUtf16AndWriteToBuffer")
                || !BinaryIntegerEndianContract.IsNamedType(_reader, widen.GetDeclaringType(), "System.Text", "Ascii"))
                return false;
            // Vector128.AsByte consumes native lane order. Its scalar fallback
            // instead extracts successive bytes from the low end of the word.
            AdjustWord(PrimitiveTypeCode.UInt32, vectorOnly: true);
            TranslateWithPendingReferenceBarriers(instruction);
            return true;
        }
        if (handle.Kind != HandleKind.MethodSpecification)
            return false;
        var spec = _reader.GetMethodSpecification((MethodSpecificationHandle)handle);
        if (spec.Method.Kind != HandleKind.MethodDefinition)
            return false;
        var method = _reader.GetMethodDefinition((MethodDefinitionHandle)spec.Method);
        if (!BinaryIntegerEndianContract.IsNamedType(_reader, method.GetDeclaringType(),
                "System.Runtime.CompilerServices", "Unsafe")
            || spec.DecodeSignature(_c.SigProvider, _method.Context) is not
                [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.UInt16 or PrimitiveTypeCode.UInt32 or PrimitiveTypeCode.UInt64 } word])
            return false;
        if (_reader.StringComparer.Equals(method.Name, "ReadUnaligned")
            && (word.Primitive == PrimitiveTypeCode.UInt32
                || word.Primitive == PrimitiveTypeCode.UInt16 && _method.Name == "GetIndexOfFirstNonAsciiByte_Vector"
                || word.Primitive == PrimitiveTypeCode.UInt64 && _method.Name == "GetPointerToFirstInvalidByte"))
        {
            TranslateWithPendingReferenceBarriers(instruction);
            AdjustWord(word.Primitive, utf16: _method.Name == "GetPointerToFirstInvalidChar");
            return true;
        }
        if (_method.Name == "TranscodeToUtf16" && word.Primitive == PrimitiveTypeCode.UInt32
            && _reader.StringComparer.Equals(method.Name, "WriteUnaligned"))
        {
            AdjustWord(PrimitiveTypeCode.UInt32, utf16: true);
            TranslateWithPendingReferenceBarriers(instruction);
            return true;
        }
        return false;

        // Preserve the ordinary unaligned access and the BCL widening call.
        // Adapt only the value at the boundary. Compilers fold this away on LE.
        void AdjustWord(PrimitiveTypeCode primitive, bool utf16 = false, bool vectorOnly = false)
        {
            string type = primitive == PrimitiveTypeCode.UInt64 ? "uint64_t"
                : primitive == PrimitiveTypeCode.UInt16 ? "uint16_t" : "uint32_t";
            var value = NewTemp(type);
            Emit($"{value} = ({type})({Top.Expr});");
            if (utf16 && primitive == PrimitiveTypeCode.UInt32)
                Emit($"if (DN2CPP_BIG_ENDIAN) {value} = ({value} << 16) | ({value} >> 16);");
            else
            {
                string gate = vectorOnly ? " && DN2CPP_SIMD_HW_ACCEL" : "";
                Emit($"if (DN2CPP_BIG_ENDIAN{gate}) {{ const {type} original = {value}; " +
                    $"dn2cpp_copy_ordered(&{value}, &original, 1, sizeof({value})); }}");
            }
            Top = Top with { Expr = value };
        }
    }
}
