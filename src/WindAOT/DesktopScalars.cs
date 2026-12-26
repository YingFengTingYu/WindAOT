using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool DesktopScalars(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self)
    {
        var type = env.Owner;
        string owner = type.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        string Input() => p[0].MetadataType == MetadataType.String ? $"wide({X()})" : $"wide_span(addr({X()}))";
        bool Return(string expr)
        {
            Push(result, expr);
            Check();
            return true;
        }
        if (owner == "System.Array" && name == "CreateInstanceFromArrayType" && p.Length == 2)
            return Return($"new_array({X()}->length, {X(1)}, array_stride({X()}->length))");
        if (owner == "System.Buffer" && name == "Memmove" && env.MethodArgs.Length == 1)
        {
            Line($"if ({X(2)}) std::memmove({Pointer(a[0])}, {Pointer(a[1])}, {X(2)} * {c.SizeOf(env.MethodArgs[0])}u);");
            return true;
        }
        if (owner == "System.Double" && name == "ConvertToIntegerNative" && result.MetadataType == MetadataType.Int32)
            return Return($"({X()} >= -2147483648.0 && {X()} < 2147483648.0 ? uint32_t(int32_t({X()})) : 0x80000000u)");
        if (owner == "System.Number" && name == "ParseBigInteger" && p.Length == 3)
            return Return($"{c.SupportMethod("IntegerText", [], "Parse").Name}({X()}, {X(1)}, {X(2)})");
        if (owner == "System.Globalization.CultureInfo")
        {
            if (name == "get_InvariantCulture") return Return(c.Shared(type, "LOCALE_INVARIANT"));
            if (name == "get_CurrentUICulture") return Return(c.Shared(type, "GetUserDefaultUILanguage()"));
            if (name == "get_CurrentCulture")
                return Return($"local_roots.culture ? local_roots.culture : {c.Shared(type, "GetUserDefaultLCID()")}");
            if (name == "set_CurrentCulture")
            {
                Guard($"!{X()}", "ArgumentNullException");
                return Return($"local_roots.culture = {X()}");
            }
            if (name == "GetCultureInfo") return Return($"culture_for({c.Describe(type).Name}, {X()})");
            if (name == "get_Name") return Return($"culture_name({r}->length)");
            if (name == "get_NumberFormat") return Return($"allocate({c.Describe(result).Name}, 0, {r}->length)");
        }
        if (owner == "System.Globalization.NumberFormatInfo")
        {
            if (name == "get_CurrentInfo" || name == "GetInstance")
            {
                string provider = p.Length == 0 ? "local_roots.culture" : X();
                return Return($"allocate({c.Describe(type).Name}, 0, {provider} ? {provider}->length : GetUserDefaultLCID())");
            }
            if (name == "get_InvariantInfo") return Return(c.Shared(type, "LOCALE_INVARIANT"));
            if (name == "ReadOnly") { NotNull(a[0]); return Return(X()); }
        }
        if (owner == "System.Globalization.GlobalizationMode" && name == "get_Invariant") return Return("0u");
        if (owner == "System.Globalization.CharUnicodeInfo" && name == "GetUnicodeCategory" && p.Length == 1)
        {
            Guard($"{X()} > 0x10ffffu", "ArgumentOutOfRangeException");
            return Return($"unicode_kind({X()})");
        }
        if (owner == "System.Char" && p.Length > 0)
        {
            switch (name)
            {
                case "IsAsciiDigit": return Return($"digit_ascii({X()})");
                case "IsAsciiHexDigit": return Return($"hex_digit({X()}) >= 0");
                case "IsAsciiLetter": return Return($"letter_ascii({X()})");
                case "IsAsciiLetterOrDigit": return Return($"letter_ascii({X()}) || digit_ascii({X()})");
                case "IsControl": return Return($"{X()} < 32u || ({X()} - 127u < 33u)");
                case "IsHighSurrogate": return Return($"{X()} - 0xd800u < 1024u");
                case "IsLowSurrogate": return Return($"{X()} - 0xdc00u < 1024u");
                case "IsSurrogate": return Return($"{X()} - 0xd800u < 2048u");
                case "IsLower": return Return($"unicode_kind({X()}) == 1u");
                case "IsWhiteSpace" when p.Length == 2:
                    NotNull(a[0]);
                    Guard($"{X(1)} >= {X()}->length", "ArgumentOutOfRangeException");
                    return Return($"is_space(char_at({X()}, {X(1)}))");
                case "IsWhiteSpace": return Return($"is_space({X()})");
                case "ToUpperInvariant": return Return($"folded(uint16_t({X()}))");
                case "ConvertToUtf32" when p.Length == 2:
                    Guard($"{X()} - 0xd800u >= 1024u || {X(1)} - 0xdc00u >= 1024u", "ArgumentOutOfRangeException");
                    return Return($"0x10000u + (({X()} - 0xd800u) << 10) + {X(1)} - 0xdc00u");
                case "ConvertFromUtf32": return Return($"codepoint_string({X()})");
            }
        }
        if (owner is "System.Int32" or "System.UInt32" or "System.Int64" or "System.UInt64" or "System.Byte" or
            "System.SByte" or "System.UInt16" or "System.Int16" or "System.Double" or "System.Single")
        {
            string store = c.Storage(type);
            string value = c.ReadValue(type, $"load<{store}>({r})");
            if (name == "CompareTo" && p[0].FullName == owner) return Return(c.ValueOp("order", type, value, X()));
            if (name == "Lerp") return Return($"({X()} * (1 - {X(2)}) + {X(1)} * {X(2)})");
            if (name == "ToString" && p.Length > 0 && p[^1].FullName == "System.IFormatProvider")
                return Return(Text(type, value, p.Length == 2 ? X() : "nullptr")!);
            if (name is "TryParse" or "Parse" && (Meta.Span(p[0]) || p[0].MetadataType == MetadataType.String))
            {
                bool real = owner is "System.Single" or "System.Double";
                string style = p.Length > 1 && p[1].FullName == "System.Globalization.NumberStyles" ? X(1) : real ? "231u" : "7u";
                string signed = Signed(type) ? "true" : "false";
                if (name == "TryParse")
                    return Return(real ? $"try_real<{store}>({Input()}, {style}, {Pointer(a[^1])})" :
                        $"try_integer<{store}>({Input()}, {style}, {signed}, {Pointer(a[^1])}, false)");
                if (p[0].MetadataType == MetadataType.String) Guard($"!{X()}", "ArgumentNullException");
                if (!real) return Return($"parse_integer<{store}>({Input()}, {style}, {signed})");
            }
        }
        return false;
    }
}
