using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private static bool Signed(TypeReference type) => type.MetadataType is
        MetadataType.SByte or MetadataType.Int16 or MetadataType.Int32 or MetadataType.Int64 or MetadataType.IntPtr;

    private bool MathIntrinsic(string owner, string name, TypeReference result, TypeReference[] p, Value[] a)
    {
        bool Return(string expression) { Push(result, expression); return true; }
        string Arg(int i) => Signed(p[i]) ? $"signed_bits({a[i].Name})" : a[i].Name;
        string All() => string.Join(", ", a.Select(v => v.Name));

        if (owner is "System.Single" or "System.Double")
        {
            if (p.Length == 1)
            {
                switch (name)
                {
                    case "IsFinite": return Return($"std::isfinite({Arg(0)})");
                    case "IsNaN": return Return($"std::isnan({Arg(0)})");
                    case "IsInfinity": return Return($"std::isinf({Arg(0)})");
                    case "IsPositiveInfinity": return Return($"std::isinf({Arg(0)}) && {Arg(0)} > 0");
                    case "IsNegativeInfinity": return Return($"std::isinf({Arg(0)}) && {Arg(0)} < 0");
                    case "IsNegative": return Return($"std::signbit({Arg(0)})");
                    case "IsPositive": return Return($"!std::signbit({Arg(0)})");
                }
            }
        }
        if (owner is not ("System.Math" or "System.MathF" or "System.Single" or "System.Double" or
            "System.Int32" or "System.UInt32" or "System.Int64" or "System.UInt64")) return false;
        if (p.Length == 0 || !p.All(t => IsNumber(c.Category(t)))) return false;
        bool fp = Floating(c.Category(p[0]));
        if (name == "Clamp" && p.Length == 3)
        {
            Guard($"{Arg(1)} > {Arg(2)}", "ArgumentException");
            return Return($"{Arg(0)} < {Arg(1)} ? {a[1].Name} : {Arg(0)} > {Arg(2)} ? {a[2].Name} : {a[0].Name}");
        }
        if (name is "Min" or "Max" && p.Length == 2)
        {
            string symbol = name == "Min" ? "<" : ">";
            if (fp)
            {
                string x = Arg(0), y = Arg(1);
                string equal = name == "Min" ? $"std::signbit({x})" : $"!std::signbit({x})";
                return Return($"std::isnan({x}) || ({x} == {y} ? {equal} : {x} {symbol} {y}) ? {x} : {y}");
            }
            return Return($"{Arg(0)} {symbol} {Arg(1)} ? {a[0].Name} : {a[1].Name}");
        }
        if (name == "Abs" && p.Length == 1 && Signed(p[0]))
        {
            int bits = c.SizeOf(p[0]) * 8;
            Guard($"{Arg(0)} == std::numeric_limits<int{bits}_t>::min()", "OverflowException");
            return Return($"{Arg(0)} < 0 ? -{a[0].Name} : {a[0].Name}");
        }
        if (!fp) return false;
        string? builtin = (name, p.Length) switch
        {
            ("Abs", 1) => "fabs",
            ("Sin", 1) => "sin",
            ("Cos", 1) => "cos",
            ("Tan", 1) => "tan",
            ("IEEERemainder", 2) => "remainder",
            ("Atan", 1) => "atan",
            ("Asin", 1) => "asin",
            ("Acos", 1) => "acos",
            ("Atan2", 2) => "atan2",
            ("Sqrt", 1) => "sqrt",
            ("Cbrt", 1) => "cbrt",
            ("Pow", 2) => "pow",
            ("Exp", 1) => "exp",
            ("Log", 1) => "log",
            ("Log2", 1) => "log2",
            ("Log10", 1) => "log10",
            ("Floor", 1) => "floor",
            ("Ceiling", 1) => "ceil",
            ("Truncate", 1) => "trunc",
            ("Round", 1) => "nearbyint",
            ("CopySign", 2) => "copysign",
            ("FusedMultiplyAdd", 3) => "fma",
            ("Hypot", 2) => "hypot",
            _ => null
        };
        return builtin != null && Return($"std::{builtin}({All()})");
    }
}
