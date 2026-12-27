using System.Reflection.Metadata;
using ILCompiler;
using Internal.IL;

namespace Dn2Cpp;

internal enum TypeIdentityCall
{
    None,
    GetTypeFromHandle,
    OpEquality,
    OpInequality,
    IsValueType,
    IsEnum,
    ObjectGetType,
}

// This describes a candidate, never an instruction to remove. A first
// producer reached from the middle of the sequence, a merge, or a local
// with another store must be considered by the caller before folding.
internal readonly record struct TypeBranch(
    int Start, int FirstToken, int SecondToken, TypeIdentityCall Operation, bool HasSpill)
{
    internal static bool TryRead(List<Instruction> code, int branch, MethodBodyBlock body,
        Func<int, TypeIdentityCall> classify, ref byte[]? bytes, out TypeBranch result)
    {
        result = default;
        int call = branch - 1;
        while (call >= 1 && ILDecoder.IsStoreLocal(code[call - 1].OpCode)
            && code[call].OpCode is (ILOpCode.Ldloc or ILOpCode.Ldloc_s or >= ILOpCode.Ldloc_0 and <= ILOpCode.Ldloc_3))
        {
            if (ILDecoder.LocalIndex(code[call - 1]) != ILDecoder.LocalIndex(code[call]))
                return false;
            call -= 2;
        }
        if (call < 2 || code[call].OpCode is not (ILOpCode.Call or ILOpCode.Callvirt)
            || code[call - 1].OpCode != ILOpCode.Call || code[call - 2].OpCode != ILOpCode.Ldtoken)
            return false;

        // SubstitutedILProvider.TryExpandTypeIs. The scanner decides the
        // result later, with exact class/method arguments in scope.
        bool spill = call != branch - 1;
        var op = classify(code[call].Token);
        if (op is TypeIdentityCall.IsValueType or TypeIdentityCall.IsEnum)
        {
            if (classify(code[call - 1].Token) != TypeIdentityCall.GetTypeFromHandle)
                return false;
            result = new(call - 2, code[call - 2].Token, 0, op, spill);
            return true;
        }
        if (call < 4 || op is not (TypeIdentityCall.OpEquality or TypeIdentityCall.OpInequality)
            || code[call - 4].OpCode != ILOpCode.Ldtoken)
            return false;

        // ILC recognizes more shapes, including comparisons to runtime
        // values. Only the two-token case has a context-local proof here.
        var analyzer = new TypeEqualityPatternAnalyzer();
        var reader = new ILReader(bytes ??= body.GetILBytes()!);
        for (int i = call - 4; i <= branch; ++i)
        {
            if (analyzer.IsTypeEqualityBranch) return false;
            reader.Seek(code[i].Offset);
            var opcode = reader.ReadILOpcode();
            analyzer.Advance(opcode, reader, classify);
        }
        if (!analyzer.IsTypeEqualityBranch || !analyzer.IsTwoTokens)
            return false;
        result = new(call - 4, analyzer.Token1, analyzer.Token2, analyzer.IsInequality
            ? TypeIdentityCall.OpInequality : TypeIdentityCall.OpEquality, spill);
        return true;
    }
}
