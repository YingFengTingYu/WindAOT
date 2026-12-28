using System.Reflection.Metadata;
using Token = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Some CoreLib builds have already folded the endian branch out of
    // CharUnicodeInfo. Its RVA byte spans still store little-endian words.
    // Adapt only the typed load, preserving the byte view of every table.
    private bool TryEmitUnicodeTableRead(List<Instruction> code, int i)
    {
        if (i < 4 || code[i].OpCode is not (ILOpCode.Ldind_i2 or ILOpCode.Ldind_u2 or ILOpCode.Call)
            || !_method.IsStatic || _method.DeclaringClass.Module != _module || _method.Signature.Header.RawValue != 0
            || _method.Signature.GenericParameterCount != 0
            || _method.Signature.ParameterTypes is not [{ Kind: TypeKind.Primitive, Primitive: var input }]
            || _method.Signature.ReturnType is not { Kind: TypeKind.Primitive, Primitive: var result }
            || !ILDecoder.IsStoreLocal(code[i - 4].OpCode)
            || ILDecoder.LocalIndex(code[i - 4]) != ILDecoder.LocalIndex(code[i - 1])
            || code[i - 1].OpCode is not (ILOpCode.Ldloc or ILOpCode.Ldloc_s
                or ILOpCode.Ldloc_0 or ILOpCode.Ldloc_1 or ILOpCode.Ldloc_2 or ILOpCode.Ldloc_3)
            || code[i - 3].OpCode != ILOpCode.Ldsfld
            || Token.EntityHandle(code[i - 3].Token) is not { Kind: HandleKind.FieldDefinition } field)
            return false;

        var flag = _reader.GetFieldDefinition((FieldDefinitionHandle)field);
        if ((flag.Attributes & System.Reflection.FieldAttributes.Static) == 0
            || !_reader.StringComparer.Equals(flag.Name, "IsLittleEndian")
            || !IsOwner(flag.GetDeclaringType(), "System", "BitConverter"))
            return false;

        // An intact conditional must keep running its own byte swap.
        var guard = code[i - 2];
        bool discarded = guard.OpCode == ILOpCode.Pop;
        string storage;
        if (_method.Name is "ToUpper" or "ToLower" && input == result
            && guard.OpCode is ILOpCode.Brtrue or ILOpCode.Brtrue_s && guard.Operand == guard.NextOffset)
        {
            if (input == PrimitiveTypeCode.Char && code[i].OpCode == ILOpCode.Ldind_i2)
                storage = "int16_t";
            else if (input == PrimitiveTypeCode.UInt32 && code[i].OpCode == ILOpCode.Ldind_u2)
                storage = "uint16_t";
            else return false;
        }
        else if (discarded && input == PrimitiveTypeCode.UInt32 && code[i].OpCode == ILOpCode.Call
            && Token.EntityHandle(code[i].Token) is { Kind: HandleKind.MethodSpecification } specHandle)
        {
            var spec = _reader.GetMethodSpecification((MethodSpecificationHandle)specHandle);
            if (spec.Method.Kind != HandleKind.MethodDefinition) return false;
            var target = _reader.GetMethodDefinition((MethodDefinitionHandle)spec.Method);
            if (!_reader.StringComparer.Equals(target.Name, "ReadUnaligned")
                || !IsOwner(target.GetDeclaringType(), "System.Runtime.CompilerServices", "Unsafe")
                || spec.DecodeSignature(_c.SigProvider, _method.Context) is not
                    [{ Kind: TypeKind.Primitive, Primitive: var element }])
                return false;

            if (_method.Name is "GetCategoryCasingTableOffsetNoBoundsChecks" or "GetNumericGraphemeTableOffsetNoBoundsChecks"
                && result == PrimitiveTypeCode.UIntPtr && element == PrimitiveTypeCode.UInt16)
                storage = "uint16_t";
            else if (_method.Name == "GetNumericValueNoBoundsCheck"
                && result == PrimitiveTypeCode.Double && element == PrimitiveTypeCode.Double)
                storage = "double";
            else return false;
        }
        else return false;

        var src = Pop();
        var value = NewTemp(storage);
        Emit($"dn2cpp_copy_ordered(&{value}, (const void*)({src.Expr}), 1, sizeof({value}));");
        if (storage == "double")
            Push(StackKind.R8, "double", value);
        else
            Push(StackKind.I4, "int32_t", $"(int32_t){value}");
        return true;

        bool IsOwner(TypeDefinitionHandle owner, string ns, string name)
        {
            var t = _reader.GetTypeDefinition(owner);
            return t.GetDeclaringType().IsNil && _reader.StringComparer.Equals(t.Namespace, ns)
                && _reader.StringComparer.Equals(t.Name, name);
        }
    }
}
