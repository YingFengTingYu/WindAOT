using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool ProcessorIntrinsic(string name, Binding binding, TypeReference result, TypeReference[] p, Value[] a)
    {
        string owner = binding.Owner.FullName;
        if (owner is "System.Int128" or "System.UInt128")
            return WideIntrinsic(owner, name, result, p, a);
        string X(int i = 0) => a[i].Name;
        bool Return(string expr) { Push(result, expr); return true; }
        bool Constant(bool truth)
        {
            stack.Add(Temp(Core.Boolean, truth ? "1u" : "0u") with { KnownTruth = truth });
            return true;
        }
        if (owner == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "ObjectHasComponentSize")
            return Return($"{X()} && ({X()}->type == string_type || is_array({X()}->type))");
        if (owner == "System.AppContext" && name == "TryGetSwitch")
        {
            // Standalone programs have no CLR runtimeconfig switches.
            Line($"store<uint8_t>({Pointer(a[1])}, 0u);");
            return Constant(false);
        }
        if (binding.Owner.GetElementType().FullName == "System.Numerics.Vector`1" && name == "get_IsSupported")
            return Constant(false);
        if (owner == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "IsReferenceOrContainsReferences")
            return Constant(!PlainData(binding.MethodArgs[0]));
        if (owner == "System.SR" && name.StartsWith("get_", StringComparison.Ordinal) && result.MetadataType == MetadataType.String)
        {
            Push(result, c.Literal(name[4..]));
            Check();
            return true;
        }
        if (owner.StartsWith("System.Runtime.Intrinsics.", StringComparison.Ordinal))
        {
            if (name is "get_IsSupported" or "get_IsHardwareAccelerated") return Constant(false);
            if (name is "Prefetch0" or "Prefetch1" or "Prefetch2" or "PrefetchNonTemporal") return true;
        }
        if (owner == "System.Numerics.Vector" && name == "get_IsHardwareAccelerated") return Constant(false);
        if (owner == "System.OperatingSystem" && c.Windows && p.Length == 0)
        {
            if (name == "IsWindows") return Constant(true);
            if (name is "IsBrowser" or "IsIOS" or "IsAndroid" or "IsLinux" or "IsMacOS") return Constant(false);
        }
        if (owner == "System.Numerics.BitOperations" || name == "IsPow2" && p.Length == 1 && IsNumber(c.Category(p[0])))
        {
            string x = X();
            switch (name)
            {
                case "IsPow2": return Return($"({(Signed(p[0]) ? $"signed_bits({x}) > 0" : x + " != 0")} && !({x} & ({x} - 1u)))");
                case "RotateLeft": return Return($"rotate({x}, {X(1)})");
                case "RotateRight": return Return($"rotate({x}, 0u - {X(1)})");
                case "Log2": return Return($"{x} ? uint32_t(sizeof({x}) * 8 - 1) - leading_zeroes({x}) : 0u");
                case "PopCount": return Return($"popcount({x})");
                case "LeadingZeroCount": return Return($"leading_zeroes({x})");
                case "TrailingZeroCount": return Return($"trailing_zeroes({x})");
                case "RoundUpToPowerOf2": return Return($"power_of_two({x})");
            }
        }
        if (owner is not ("System.Math" or "System.MathF")) return false;
        switch (name)
        {
            case "BigMul" when p.Length == 2 && p[0].MetadataType == MetadataType.Int32:
                return Return($"uint64_t(signed_bits({X()})) * uint64_t(signed_bits({X(1)}))");
            case "BigMul" when p.Length == 2 && p[0].MetadataType == MetadataType.UInt32:
                return Return($"uint64_t({X()}) * uint64_t({X(1)})");
            case "BigMul" when p.Length == 2 && result.FullName is "System.Int128" or "System.UInt128":
                var product = Temp(result);
                var words = c.Describe(result).Fields;
                var low = $"addr({product.Name}) + {words["_lower"].Offset}";
                var high = $"addr({product.Name}) + {words["_upper"].Offset}";
                Line($"store<uint64_t>({high}, big_mul({X()}, {X(1)}, {low}, {(Signed(p[0]) ? "true" : "false")}));");
                stack.Add(product);
                return true;
            case "BigMul" when p.Length == 3:
                NotNull(a[2]);
                return Return($"big_mul({X()}, {X(1)}, {Pointer(a[2])}, {(Signed(p[0]) ? "true" : "false")})");
            case "DivRem" when p.Length == 3:
                var q = Temp(result, $"divide({X()}, {X(1)}, false, false)");
                Check();
                NotNull(a[2]);
                Line($"store<{c.Storage(result)}>({Pointer(a[2])}, {X()} - {q.Name} * {X(1)});");
                stack.Add(q);
                return true;
            case "Sign" when Signed(p[0]): return Return($"signed_bits({X()}) < 0 ? -1 : {X()} != 0");
            case "Log" when p.Length == 2: return Return($"std::log({X()}) / std::log({X(1)})");
            case "IEEERemainder": return Return($"std::remainder({X()}, {X(1)})");
            case "BitDecrement":
            case "BitIncrement":
                return Return($"std::nextafter({X()}, {(name == "BitDecrement" ? "-" : "")}std::numeric_limits<{c.Storage(result)}>::infinity())");
            case "Round" when p.Length == 2 && p[1].FullName == "System.MidpointRounding":
                Push(result, $"round_mode({X()}, {X(1)})");
                Check();
                return true;
            case "ThrowNegateTwosCompOverflow": Guard("true", "OverflowException"); return true;
            case "SinCos":
                var tuple = Temp(result);
                var fields = c.Describe(result).Fields;
                Line($"store<{c.Storage(p[0])}>(addr({tuple.Name}) + {fields["Item1"].Offset}, std::sin({X()}));");
                Line($"store<{c.Storage(p[0])}>(addr({tuple.Name}) + {fields["Item2"].Offset}, std::cos({X()}));");
                stack.Add(tuple);
                return true;
        }
        return false;
    }
}
