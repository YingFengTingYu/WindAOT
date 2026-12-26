using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private static bool Floating(Kind kind) => kind is Kind.F4 or Kind.F8;
    private bool Numeric(Instruction i)
    {
        Code op = i.OpCode.Code;
        switch (op)
        {
            case Code.Neg:
            case Code.Not:
                var v = Pop();
                Push(v.Type, (op == Code.Not ? "~" : "-") + v.Name);
                break;
            case Code.Add:
            case Code.Sub:
            case Code.Mul:
            case Code.Div:
            case Code.Div_Un:
            case Code.Rem:
            case Code.Rem_Un:
            case Code.Shl:
            case Code.Shr:
            case Code.Shr_Un:
            case Code.And:
            case Code.Or:
            case Code.Xor:
            case Code.Add_Ovf:
            case Code.Add_Ovf_Un:
            case Code.Sub_Ovf:
            case Code.Sub_Ovf_Un:
            case Code.Mul_Ovf:
            case Code.Mul_Ovf_Un:
                Binary(op); break;
            case Code.Ceq:
            case Code.Clt:
            case Code.Clt_Un:
            case Code.Cgt:
            case Code.Cgt_Un:
                Push(Core.Int32, Comparison(op)); break;
            case Code.Beq:
            case Code.Beq_S:
            case Code.Bne_Un:
            case Code.Bne_Un_S:
            case Code.Blt:
            case Code.Blt_S:
            case Code.Blt_Un:
            case Code.Blt_Un_S:
            case Code.Ble:
            case Code.Ble_S:
            case Code.Ble_Un:
            case Code.Ble_Un_S:
            case Code.Bgt:
            case Code.Bgt_S:
            case Code.Bgt_Un:
            case Code.Bgt_Un_S:
            case Code.Bge:
            case Code.Bge_S:
            case Code.Bge_Un:
            case Code.Bge_Un_S:
                Condition(Comparison(op), (Instruction)i.Operand); break;
            case Code.Ckfinite:
                throw new Diagnostic("ckfinite requires ArithmeticException support.");
            default:
                if (!i.OpCode.Name.StartsWith("conv.", StringComparison.Ordinal)) return false;
                ConvertNumber(i.OpCode.Name);
                break;
        }
        return true;
    }

    private string Widen(Value v, TypeReference target, bool unsigned = false)
    {
        if (c.Category(v.Type) == Kind.Address) return $"reinterpret_cast<uintptr_t>({v.Name})";
        if (c.Category(v.Type) == Kind.Reference) return $"reinterpret_cast<uintptr_t>({v.Name})";
        if (c.Cpp(v.Type) == c.Cpp(target)) return v.Name;
        string source = unsigned || Floating(c.Category(v.Type)) ? v.Name : $"signed_bits({v.Name})";
        return $"static_cast<{c.Cpp(target)}>({source})";
    }

    private TypeReference Common(Value a, Value b)
    {
        var x = c.Category(a.Type);
        var y = c.Category(b.Type);
        if (x is Kind.Address or Kind.Reference || y is Kind.Address or Kind.Reference) return Core.IntPtr;
        if (x == Kind.F8 || y == Kind.F8) return Core.Double;
        if (x == Kind.F4 || y == Kind.F4) return Core.Single;
        if (x == Kind.Native || y == Kind.Native) return Core.IntPtr;
        if (x == Kind.I8 || y == Kind.I8) return Core.Int64;
        return Core.Int32;
    }

    private void Binary(Code op)
    {
        var right = Pop();
        var left = Pop();
        if (op is Code.Shl or Code.Shr or Code.Shr_Un)
        {
            if (op == Code.Shr) Push(left.Type, $"arithmetic_shift({left.Name}, unsigned({right.Name}))");
            else
            {
                var mask = c.Category(left.Type) == Kind.I4 ? 31 : c.SizeOf(left.Type) * 8 - 1;
                Push(left.Type, $"{left.Name} {(op == Code.Shl ? "<<" : ">>")} ({right.Name} & {mask}u)");
            }
            return;
        }
        var t = Common(left, right);
        bool uns = op is Code.Add_Ovf_Un or Code.Sub_Ovf_Un or Code.Mul_Ovf_Un or Code.Div_Un or Code.Rem_Un;
        string x = Widen(left, t, uns), y = Widen(right, t, uns);
        if (op is Code.Add_Ovf or Code.Add_Ovf_Un or Code.Sub_Ovf or Code.Sub_Ovf_Un or Code.Mul_Ovf or Code.Mul_Ovf_Un)
        {
            string operation = op is Code.Add_Ovf or Code.Add_Ovf_Un ? "add" :
                op is Code.Sub_Ovf or Code.Sub_Ovf_Un ? "sub" : "mul";
            Push(t, $"checked_{operation}({x}, {y}, {(uns ? "true" : "false")})");
            Check();
        }
        else if (op is Code.Div or Code.Div_Un or Code.Rem or Code.Rem_Un)
        {
            bool rem = op is Code.Rem or Code.Rem_Un;
            if (Floating(c.Category(t)))
                Push(t, rem ? $"std::fmod({x}, {y})" : $"{x} / {y}");
            else
            {
                Push(t, $"divide({x}, {y}, {(uns ? "true" : "false")}, {(rem ? "true" : "false")})");
                Check();
            }
        }
        else
        {
            string symbol = op switch
            {
                Code.Add => "+",
                Code.Sub => "-",
                Code.Mul => "*",
                Code.Xor => "^",
                Code.And => "&",
                Code.Or => "|",
                _ => throw new Diagnostic($"Invalid binary operation {op}.")
            };
            string expr = $"{x} {symbol} {y}";
            bool la = c.Category(left.Type) == Kind.Address;
            bool ra = c.Category(right.Type) == Kind.Address;
            if ((la ^ ra) && op is Code.Add or Code.Sub)
                Push(la ? left.Type : right.Type, $"reinterpret_cast<byte*>({expr})");
            else Push(t, expr);
        }
    }

    private string Comparison(Code op)
    {
        var b = Pop();
        var a = Pop();
        var t = Common(a, b);
        string name = op.ToString().Replace("_S", "");
        bool uns = name.EndsWith("_Un", StringComparison.Ordinal);
        string cmp = name.Replace("_Un", "") switch
        {
            "Ceq" or "Beq" => "==",
            "Bne" => "!=",
            "Clt" or "Blt" => "<",
            "Bgt" or "Cgt" => ">",
            "Bge" => ">=",
            "Ble" => "<=",
            _ => throw new Diagnostic($"Unsupported comparison {op}.")
        };
        string x = Widen(a, t, uns), y = Widen(b, t, uns);
        if (Floating(c.Category(t)))
        {
            if (uns && cmp != "!=") return $"std::isunordered({x}, {y}) || {x} {cmp} {y}";
        }
        else if (!uns && cmp is not "==" and not "!=")
        {
            x = $"signed_bits({x})";
            y = $"signed_bits({y})";
        }
        return $"{x} {cmp} {y}";
    }

    private void ConvertNumber(string op)
    {
        var v = Pop();
        bool checkedValue = op.Contains(".ovf.");
        bool unsignedSource = op.EndsWith(".un", StringComparison.Ordinal);
        var dest = op.Replace("conv.", "").Replace("ovf.", "").Replace(".un", "");
        var target = dest switch
        {
            "i1" => Core.SByte,
            "u1" => Core.Byte,
            "i2" => Core.Int16,
            "u2" => Core.UInt16,
            "i4" => Core.Int32,
            "u4" => Core.UInt32,
            "i8" => Core.Int64,
            "u8" => Core.UInt64,
            "i" => Core.IntPtr,
            "u" => Core.UIntPtr,
            "r4" => Core.Single,
            "r8" or "r" => Core.Double,
            _ => throw new Diagnostic($"Unsupported numeric conversion {op}.")
        };
        bool unsignedDest = dest.StartsWith('u');
        Kind src = c.Category(v.Type);
        if (src == Kind.Address || src == Kind.Reference)
        {
            if (dest is not ("i" or "u")) throw new Diagnostic("Unsupported pointer conversion.");
            Push(target, $"reinterpret_cast<uintptr_t>({v.Name})");
            return;
        }
        if (!IsNumber(src)) throw new Diagnostic($"Invalid conversion from '{v.Type}'.");
        if (Floating(c.Category(target)))
        {
            Push(target, Widen(v, target, unsignedSource));
            return;
        }
        string storage = c.Storage(target);
        if (Floating(src))
        {
            string fp = $"float_to_int<{storage}>({v.Name}, {(unsignedDest ? "true" : "false")}, {(checkedValue ? "true" : "false")})";
            // Unchecked narrow conversions first truncate to a full evaluation-stack integer.
            if (!checkedValue && c.SizeOf(target) < 4) fp = $"float_to_int<uint32_t>({v.Name}, false, false)";
            Push(target, c.ReadValue(target, fp));
            if (checkedValue) Check();
            return;
        }
        if (checkedValue)
        {
            int bits = c.SizeOf(target) * 8;
            ulong max = unsignedDest ? bits == 64 ? ulong.MaxValue : (1UL << bits) - 1 : (1UL << (bits - 1)) - 1;
            if (unsignedSource)
            {
                if (max < ulong.MaxValue) Guard($"uint64_t({v.Name}) > {max}ull", "OverflowException");
            }
            else
            {
                string signed = $"int64_t(signed_bits({v.Name}))";
                if (unsignedDest) Guard($"{signed} < 0 || uint64_t({v.Name}) > {max}ull", "OverflowException");
                else if (bits != 64) Guard($"{signed} < -{max + 1}ll || {signed} > {max}ll", "OverflowException");
            }
        }
        bool extendUnsigned = unsignedSource || !checkedValue && unsignedDest;
        string expr = extendUnsigned ? v.Name : $"signed_bits({v.Name})";
        Push(target, c.ReadValue(target, $"static_cast<{storage}>({expr})"));
    }
}
