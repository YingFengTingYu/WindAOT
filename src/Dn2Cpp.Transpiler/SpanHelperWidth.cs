using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// The 64-bit CoreLib image has folded sizeof(nuint) to ldc.i4 8. The
// corresponding unaligned loads still use the target's actual word size.
internal static class SpanHelperWidth
{
    internal static Dictionary<int, int>? NarrowResults(MethodInfo method, List<Instruction> code)
    {
        if (method.Name is "IndexOfAnyInRange" or "IndexOfAnyExceptInRange"
            or "LastIndexOfAnyInRange" or "LastIndexOfAnyExceptInRange")
            return NativeRangeGuard(method, code);

        if (method.Name is not ("SequenceCompareTo" or "SequenceEqual")
            || !method.IsStatic || method.Signature.Header.RawValue != 0
            || method.Module.AssemblyName != "System.Private.CoreLib"
            || !BinaryIntegerEndianContract.IsNamedType(method.Module.Reader, method.DeclaringClass.Handle, "System", "SpanHelpers"))
            return null;

        bool equal = method.Name == "SequenceEqual";
        bool chars = method.SigShape == "(Char&,Int32,Char&,Int32):Int32";
        if (equal ? method.SigShape != "(Byte&,Byte&,UIntPtr):Boolean"
                  : !chars && method.SigShape != "(Byte&,Int32,Byte&,Int32):Int32")
            return null;

        // Recognize the complete set of word guards, tail offsets and increments
        // together. Leave fixed-size integer loads and vector counts untouched.
        var widths = new List<int>();
        int wordLoads = 0;
        for (int i = 0; i < code.Count; ++i)
        {
            if (code[i].OpCode == ILOpCode.Call && WordLoad(method.Module.Reader, code[i], chars))
                ++wordLoads;
            if (code[i].OpCode == ILOpCode.Ldc_i4 && code[i].Operand == 8)
                widths.Add(i);
        }
        if (wordLoads != (equal ? 8 : 2) || widths.Count != (equal ? 4 : 3))
            return null;

        bool At(int n, ILOpCode operation)
        {
            int i = widths[n];
            if (chars)
            {
                if (i + 4 >= code.Count || code[i + 1].OpCode != ILOpCode.Ldc_i4_2 || code[i + 2].OpCode != ILOpCode.Div)
                    return false;
                i += 2;
            }
            return i + 2 < code.Count && code[i + 1].OpCode == ILOpCode.Conv_i
                && ILDecoder.CanonicalBranch(code[i + 2].OpCode) == operation;
        }

        var results = new Dictionary<int, int>();
        if (equal)
        {
            if (!At(0, ILOpCode.Bge_un) || !At(1, ILOpCode.Sub) || !At(2, ILOpCode.Sub) || !At(3, ILOpCode.Add))
                return null;
            // The short SIMD tail checks just two native words. On a 32-bit
            // target those cannot cover 9..15 bytes. Use CoreLib's scalar loop.
            int flag = widths[1] - 3;
            if (flag < 0 || code[flag].OpCode != ILOpCode.Call
                || !Calls(method.Module.Reader, SRME.EntityHandle(code[flag].Token), "System.Runtime.Intrinsics", "Vector128", "get_IsHardwareAccelerated")
                || ILDecoder.CanonicalBranch(code[flag + 1].OpCode) != ILOpCode.Brfalse
                || code[flag + 2].OpCode != ILOpCode.Ldarg_2
                || code[flag + 1].Operand != code[widths[2] - 4].Offset)
                return null;
            results.Add(code[flag].Offset, 0);
        }
        else if (!At(0, chars ? ILOpCode.Blt_un : ILOpCode.Ble_un)
            || !At(1, chars ? ILOpCode.Add : ILOpCode.Sub) || !At(2, ILOpCode.Add))
            return null;
        foreach (int index in widths)
            results.Add(code[index].Offset, 4);
        return results;
    }

    // In the 64-bit CoreLib, the UInt32 arm has lost its IntPtr/UIntPtr tests:
    // it jumps over that arm on 8 != 4. Retarget this comparison only when the
    // missing type test would succeed. Rewriting it for all T would route e.g.
    // long and arbitrary IComparable<T> instances through BitCast<T, uint>.
    private static Dictionary<int, int>? NativeRangeGuard(MethodInfo method, List<Instruction> code)
    {
        if (!method.IsStatic || method.Module.AssemblyName != "System.Private.CoreLib"
            || method.Context.MethodArgs is not [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr }]
            || method.Signature.ParameterTypes.Length != 3
            || method.Signature.ReturnType.Primitive != PrimitiveTypeCode.Int32
            || !BinaryIntegerEndianContract.IsNamedType(method.Module.Reader, method.DeclaringClass.Handle, "System", "MemoryExtensions"))
            return null;

        bool IsTest(Instruction insn, string name) =>
            insn.OpCode == ILOpCode.Isinst && SRME.EntityHandle(insn.Token).Kind == HandleKind.TypeDefinition
            && BinaryIntegerEndianContract.IsNamedType(method.Module.Reader,
                (TypeDefinitionHandle)SRME.EntityHandle(insn.Token), "System", name);

        for (int i = 2; i + 3 < code.Count; i++)
        {
            if (code[i].OpCode != ILOpCode.Ldc_i4 || code[i].Operand != 8
                || code[i + 1].OpCode != ILOpCode.Ldc_i4_4
                || ILDecoder.CanonicalBranch(code[i + 2].OpCode) != ILOpCode.Bne_un
                || !IsTest(code[i - 2], "UInt32")
                || ILDecoder.CanonicalBranch(code[i - 1].OpCode) != ILOpCode.Brtrue
                || code[i - 1].Operand != code[i + 3].Offset)
                continue;

            // Confirm the skipped block ends at the Int64/UInt64 dispatch.
            int next = code.FindIndex(i + 3, x => x.Offset == code[i + 2].Operand);
            if (next > i + 3 && next + 6 < code.Count && code[next - 1].OpCode == ILOpCode.Ret
                && IsTest(code[next + 2], "Int64") && IsTest(code[next + 6], "UInt64"))
                return new() { [code[i].Offset] = 4 };
        }
        return null;
    }

    private static bool WordLoad(MetadataReader reader, Instruction insn, bool chars)
    {
        var callee = SRME.EntityHandle(insn.Token);
        if (!chars)
            return Calls(reader, callee, "System", "SpanHelpers", "LoadNUInt");
        if (callee.Kind != HandleKind.MethodSpecification) return false;
        var spec = reader.GetMethodSpecification((MethodSpecificationHandle)callee);
        var sig = reader.GetBlobReader(spec.Signature);
        return sig.RemainingBytes == 3 && sig.ReadByte() == 0x0a && sig.ReadByte() == 1
            && sig.ReadByte() == (byte)SignatureTypeCode.UIntPtr
            && Calls(reader, spec.Method, "System.Runtime.CompilerServices", "Unsafe", "ReadUnaligned");
    }

    private static bool Calls(MetadataReader reader, EntityHandle callee, string ns, string owner, string name)
    {
        if (callee.Kind != HandleKind.MethodDefinition) return false;
        var def = reader.GetMethodDefinition((MethodDefinitionHandle)callee);
        return reader.StringComparer.Equals(def.Name, name)
            && BinaryIntegerEndianContract.IsNamedType(reader, def.GetDeclaringType(), ns, owner);
    }
}
