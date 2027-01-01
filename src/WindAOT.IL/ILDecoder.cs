using System.Collections.Immutable;
using System.Reflection.Metadata;
using Internal.IL;

namespace Dn2Cpp;

internal readonly struct Instruction
{
    public required int Offset { get; init; }
    public required int NextOffset { get; init; }
    public required ILOpCode OpCode { get; init; }
    public long Operand { get; init; }       // numeric operands / branch target offset
    public double FloatOperand { get; init; }
    public int Token { get; init; }
    public int[]? SwitchTargets { get; init; }
}

internal static class ILDecoder
{
    public static List<Instruction> Decode(ImmutableArray<byte> il) =>
        DecodeCore(il, throwOnError: true)!;

    public static List<Instruction>? TryDecode(ImmutableArray<byte> il) =>
        DecodeCore(il, throwOnError: false);

    // ILC uses 0x100 + byte for extended opcodes. Metadata uses the actual
    // two bytes with 0xfe in the high byte. Branch targets are absolute offsets.
    private static ILOpCode MetadataOpcode(ILOpcode op) =>
        (ILOpCode)((int)op < 0x100 ? (int)op : 0xfe00 | (byte)op);

    private static List<Instruction>? DecodeCore(ImmutableArray<byte> il, bool throwOnError)
    {
        // A token or branch and its surrounding single-byte operations
        // average just over two bytes per instruction. Bound the initial
        // allocation even for a huge switch or malformed method body.
        int capacity = il.IsDefaultOrEmpty ? 0 : Math.Min(512, il.Length / 2 + 1);
        var result = new List<Instruction>(capacity);
        var reader = new ILReader(il.AsSpan());
        while (reader.HasNext)
        {
            int offset = reader.Offset;
            if (il[offset] == 0xfe && reader.Size - offset < 2)
                return Truncated(offset, throwOnError);
            var opcode = reader.ReadILOpcode();
            var op = MetadataOpcode(opcode);
            // A valid IL encoding can still lack a C++ lowering.
            if (!opcode.IsValid() || opcode is ILOpcode.break_ or ILOpcode.jmp or ILOpcode.cpobj
                or ILOpcode.arglist or ILOpcode.no)
            {
                if (!throwOnError) return null;
                throw new NotSupportedException($"Unsupported IL opcode: {op} (0x{(int)op:X})");
            }

            int width = opcode == ILOpcode.switch_ ? 4 : opcode.GetSize() - (reader.Offset - offset);
            if (reader.Size - reader.Offset < width)
                return Truncated(offset, throwOnError);
            long operand = 0;
            double floating = 0;
            int token = 0;
            int[]? targets = null;
            if (opcode == ILOpcode.switch_)
            {
                uint count = reader.ReadILUInt32();
                // Validate before allocation or multiplying the untrusted count.
                if (count > (reader.Size - reader.Offset) / 4)
                    return Truncated(offset, throwOnError);
                int end = reader.Offset + 4 * (int)count;
                targets = new int[count];
                for (int i = 0; i < targets.Length; i++)
                    targets[i] = unchecked(end + (int)reader.ReadILUInt32());
            }
            else if (opcode.IsBranch())
                operand = reader.ReadBranchDestination(opcode);
            else if (width != 0)
            {
                switch (opcode)
                {
                    case ILOpcode.ldc_i4_s: operand = unchecked((sbyte)reader.ReadILByte()); break;
                    case ILOpcode.ldc_i4: operand = unchecked((int)reader.ReadILUInt32()); break;
                    case ILOpcode.ldc_i8: operand = unchecked((long)reader.ReadILUInt64()); break;
                    case ILOpcode.ldc_r4: floating = reader.ReadILFloat(); break;
                    case ILOpcode.ldc_r8: floating = reader.ReadILDouble(); break;
                    // Remaining operands are unsigned local/argument indices,
                    // an alignment prefix, or a four-byte metadata token.
                    default:
                        if (width == 1) operand = reader.ReadILByte();
                        else if (width == 2) operand = reader.ReadILUInt16();
                        else if (width == 4) token = reader.ReadILToken();
                        else throw new InvalidOperationException($"Unexpected IL operand size: {width}");
                        break;
                }
            }

            result.Add(new Instruction
            {
                Offset = offset,
                NextOffset = reader.Offset,
                OpCode = op,
                Operand = operand,
                FloatOperand = floating,
                Token = token,
                SwitchTargets = targets,
            });
        }
        return result;
    }

    private static List<Instruction>? Truncated(int offset, bool throwOnError)
    {
        if (throwOnError) throw new BadImageFormatException($"Truncated IL operand at IL_{offset:X4}.");
        return null;
    }

    internal static int? Int32Constant(Instruction insn) => insn.OpCode switch
    {
        >= ILOpCode.Ldc_i4_m1 and <= ILOpCode.Ldc_i4_8 => (int)insn.OpCode - (int)ILOpCode.Ldc_i4_0,
        ILOpCode.Ldc_i4_s or ILOpCode.Ldc_i4 => (int)insn.Operand,
        _ => null,
    };

    public static bool IsStoreLocal(ILOpCode op) => op is ILOpCode.Stloc_0 or ILOpCode.Stloc_1 or ILOpCode.Stloc_2
        or ILOpCode.Stloc_3 or ILOpCode.Stloc_s or ILOpCode.Stloc;

    public static int? LocalIndex(Instruction insn) => insn.OpCode switch
    {
        ILOpCode.Ldloc_0 or ILOpCode.Stloc_0 => 0,
        ILOpCode.Ldloc_1 or ILOpCode.Stloc_1 => 1,
        ILOpCode.Ldloc_2 or ILOpCode.Stloc_2 => 2,
        ILOpCode.Ldloc_3 or ILOpCode.Stloc_3 => 3,
        ILOpCode.Ldloc_s or ILOpCode.Ldloc or ILOpCode.Stloc_s or ILOpCode.Stloc or ILOpCode.Ldloca_s
            or ILOpCode.Ldloca => (int)insn.Operand,
        _ => null,
    };

    // Branch operands are absolute IL byte offsets. Both interpreters dispatch by instruction index.
    internal static Dictionary<int, int> IndexByOffset(List<Instruction> insns)
    {
        var index = new Dictionary<int, int>(insns.Count);
        for (int i = 0; i < insns.Count; i++)
            index[insns[i].Offset] = i;
        return index;
    }

    internal static ILOpCode CanonicalBranch(ILOpCode op) => op switch
    {
        ILOpCode.Br_s => ILOpCode.Br,
        ILOpCode.Brtrue_s => ILOpCode.Brtrue,
        ILOpCode.Brfalse_s => ILOpCode.Brfalse,
        ILOpCode.Beq_s => ILOpCode.Beq,
        ILOpCode.Bge_s => ILOpCode.Bge,
        ILOpCode.Bgt_s => ILOpCode.Bgt,
        ILOpCode.Ble_s => ILOpCode.Ble,
        ILOpCode.Blt_s => ILOpCode.Blt,
        ILOpCode.Bne_un_s => ILOpCode.Bne_un,
        ILOpCode.Bge_un_s => ILOpCode.Bge_un,
        ILOpCode.Bgt_un_s => ILOpCode.Bgt_un,
        ILOpCode.Ble_un_s => ILOpCode.Ble_un,
        ILOpCode.Blt_un_s => ILOpCode.Blt_un,
        _ => op,
    };

    public static bool IsBranch(ILOpCode op) => ((ILOpcode)op).IsBranch();

    public static bool IsUnconditionalTransfer(ILOpCode op) =>
        ((ILOpcode)op).IsUnconditionalBranch() || op is ILOpCode.Ret or ILOpCode.Throw or ILOpCode.Rethrow;
}
