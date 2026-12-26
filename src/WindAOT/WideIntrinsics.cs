using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    // Only exact, unchecked integral signatures are handled here. Checked
    // conversions and operators, floating-point operations and formatting
    // continue to use the framework's managed method bodies.
    private bool WideIntrinsic(string owner, string name, TypeReference result, TypeReference[] p, Value[] a)
    {
        static bool Wide(string type) => type is "System.Int128" or "System.UInt128";
        static bool Word(TypeReference t) => t.MetadataType is MetadataType.Int32 or MetadataType.UInt32
            or MetadataType.Int64 or MetadataType.UInt64;
        string Words(int i) => $"wide_words({a[i].Name})";
        bool Return(string expr)
        {
            Push(result, $"wide_value<{c.Cpp(result)}>({expr})");
            return true;
        }

        if (p.Length == 1 && name is "op_Implicit" or "op_Explicit")
        {
            if (Wide(p[0].FullName) && Wide(result.FullName))
                return Return(Words(0));
            if (p[0].FullName == owner && Word(result))
            {
                Push(result, $"{c.Cpp(result)}({Words(0)}.lo)");
                return true;
            }
            if (result.FullName == owner && Word(p[0]))
            {
                string bits = As(a[0], p[0]);
                return Signed(p[0])
                    ? Return($"wide_signed(uint64_t(signed_bits({bits})))")
                    : Return($"WideWords{{uint64_t({bits}), 0}}");
            }
        }
        if (p.Length == 0 || p[0].FullName != owner || result.FullName != owner) return false;
        if (p.Length == 1 && name == "op_UnaryNegation") return Return($"wide_neg({Words(0)})");
        if (p.Length != 2) return false;
        string sign = owner == "System.Int128" ? "true" : "false";
        if (p[1].MetadataType == MetadataType.Int32)
        {
            return name switch
            {
                "op_LeftShift" => Return($"wide_shl({Words(0)}, {a[1].Name})"),
                "op_RightShift" => Return($"wide_shr({Words(0)}, {a[1].Name}, {sign})"),
                "op_UnsignedRightShift" => Return($"wide_shr({Words(0)}, {a[1].Name}, false)"),
                _ => false
            };
        }
        if (p[1].FullName != owner) return false;
        switch (name)
        {
            case "op_Addition": return Return($"wide_add({Words(0)}, {Words(1)})");
            case "op_Subtraction": return Return($"wide_sub({Words(0)}, {Words(1)})");
            case "op_Multiply": return Return($"wide_mul({Words(0)}, {Words(1)})");
            case "op_Division":
            case "op_Modulus":
                Return($"wide_div({Words(0)}, {Words(1)}, {sign}, {(name == "op_Modulus" ? "true" : "false")})");
                Check();
                return true;
            default: return false;
        }
    }
}
