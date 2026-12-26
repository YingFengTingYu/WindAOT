using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool DesktopStrings(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName;
        string r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        string W(int i = 0) => p[i].MetadataType switch
        {
            MetadataType.Char => $"Text(1, wchar_t({X(i)}))",
            MetadataType.Object => $"wide(object_text({X(i)}))",
            MetadataType.String => $"wide({X(i)})",
            MetadataType.Array => $"wide({X(i)})",
            _ when Meta.Span(p[i]) => $"wide_span(addr({X(i)}))",
            _ => throw new Diagnostic($"Expected text input, got {p[i]}.")
        };
        if (owner == "System.Object" && name == "ToString" && self.HasValue) return Return($"object_text({r})");
        if (owner == "System.Enum")
        {
            if (name == "HasFlag") return Return($"has_flag({r}, {X()})");
            if (name == "Parse" && p[0].FullName == "System.Type" && p[1].MetadataType == MetadataType.String)
            {
                c.EnumParseBoxing = true;
                return Return($"enum_parse_boxed({X()}, {X(1)}, {(a.Length == 3 ? X(2) : "false")})");
            }
            if (env.MethodArgs.Length == 1)
            {
                var t = env.MethodArgs[0];
                if (name == "IsDefined" && p.Length == 1)
                    return Return($"enum_defined({c.EnumLabel(t)}, uint64_t({As(a[0], t)}))");
                if (name == "GetValues") return Return($"enum_values<{c.Storage(t)}>({c.EnumLabel(t)}, {c.Describe(result).Name})");
                if (name == "Parse" && p[0].MetadataType == MetadataType.String)
                {
                    if (!t.Definition().IsEnum)
                    {
                        Guard($"!{X()}", "ArgumentNullException");
                        Guard("true", "ArgumentException");
                        stack.Add(Temp(result));
                        return true;
                    }
                    return Return(c.ReadValue(t, $"enum_value<{c.Storage(t)}>({c.EnumLabel(t)}, {X()}, {(a.Length == 2 ? X(1) : "false")})"));
                }
                if (name == "TryParse" && p[0].MetadataType == MetadataType.String)
                    return Return($"enum_try<{c.Storage(t)}>({c.EnumLabel(t)}, {X()}, {(a.Length == 3 ? X(1) : "false")}, {Pointer(a[^1])})");
            }
        }
        if (owner == "System.String" || owner == "System.SR" && name == "Format")
        {
            switch (name)
            {
                case "GetHashCode" when self.HasValue && (p.Length == 0 ||
                    p.Length == 1 && p[0].FullName == "System.StringComparison"):
                    if (p.Length > 0) Guard($"{X()} > 5u", "ArgumentException");
                    return Return($"key_text_hash({r}, {(p.Length == 0 ? "false" : $"({X()} & 1u) != 0")})");
                case "GetHashCode" when !self.HasValue && p.Length is 1 or 2 && Meta.Span(p[0]) &&
                    (p.Length == 1 || p[1].FullName == "System.StringComparison"):
                    if (p.Length == 2) Guard($"{X(1)} > 5u", "ArgumentException");
                    return Return($"span_text_hash(addr({X()}), {(p.Length == 1 ? "false" : $"({X(1)} & 1u) != 0")})");
                case "GetPinnableReference": return Return($"data({r})");
                case "IsNullOrWhiteSpace": return Return($"is_blank({X()})");
                case "CreateFromChar" when p.Length == 1: return Return($"char_string(uint16_t({X()}))");
                case "CreateFromChar" when p.Length == 2: return Return($"from_wide({W()} + {W(1)})");
                case "Create" when p.Length == 2 && p[1].IsByReference: return Return($"load<Ref>({Pointer(a[1])})");
                case "Create" when p.Length == 3 && p[2].Name == "SpanAction`2":
                    var s = Temp(Core.String, $"new_string({X()})");
                    Check();
                    var spanType = new Binding(p[2]).Bind(p[2].Definition().Methods.Single(m => m.Name == "Invoke").Parameters[0].ParameterType);
                    var dest = Temp(spanType);
                    Line($"init_span(addr({dest.Name}), data({s.Name}), {X()});");
                    NotNull(a[2]);
                    Line($"{c.InvokeFor(p[2])}({X(2)}, {dest.Name}, {As(a[1], p[1])});");
                    Check();
                    stack.Add(s);
                    return true;
                case ".ctor" when create && p.Length > 0 && p[0] is PointerType pointer && pointer.ElementType.MetadataType == MetadataType.Char:
                    return Return(p.Length == 1 ? $"from_wide(reinterpret_cast<const wchar_t*>({X()}))" :
                        $"from_wide(reinterpret_cast<const wchar_t*>({X()}) + {X(1)}, {X(2)})");
                case ".ctor" when create && p.Length > 0 && p[0].IsArray:
                    return Return(p.Length == 1 ? $"from_wide({W()})" : $"from_wide(wide_part({X()}, {X(1)}, {X(2)}))");
                case ".ctor" when create && p.Length == 1 && Meta.Span(p[0]): return Return($"from_wide({W()})");
                case "Equals" when p.Length > 0 && p[^1].FullName == "System.StringComparison":
                    return Return($"compare_text({(self.HasValue ? r : X())}, {X(a.Length - 2)}, ({X(a.Length - 1)} & 1u) != 0) == 0");
                case "Compare" when p.Length == 6: return Return($"compare_part({X()}, {X(1)}, {X(2)}, {X(3)}, {X(4)}, {X(5)})");
                case "Contains": case "StartsWith": case "EndsWith": case "IndexOf": case "LastIndexOf":
                    int mode = name switch { "LastIndexOf" => 1, "StartsWith" => 2, "EndsWith" => 3, "Contains" => 4, _ => 0 };
                    if (p[0].MetadataType == MetadataType.String) Guard($"!{X()}", "ArgumentNullException");
                    string start = p.Length >= 2 && p[1].MetadataType == MetadataType.Int32 ? X(1) : "0u";
                    string length = p.Length >= 3 && p[2].MetadataType == MetadataType.Int32 ? X(2) : "UINT32_MAX";
                    string comparison = p[^1].FullName == "System.StringComparison" ? X(p.Length - 1) : "4u";
                    return Return($"text_index(wide({r}), {W()}, {start}, {length}, {comparison}, {mode})");
                case "Trim": case "TrimStart": case "TrimEnd":
                    string chars = p.Length == 0 ? "Text()" : W();
                    return Return($"from_wide(trim_wide(wide({r}), {chars}, {(name == "Trim" ? 3 : name == "TrimStart" ? 1 : 2)}))");
                case "ToUpperInvariant": case "ToLowerInvariant":
                    return Return($"from_wide(map_case(wide({r}), {(name == "ToLowerInvariant" ? "true" : "false")}))");
                case "Replace":
                    return Return($"replaced({r}, {W()}, {W(1)}, {(p.Length == 3 ? $"({X(2)} & 1u) != 0" : "false")})");
                case "Split" when p[0].MetadataType == MetadataType.Char || p[0] is ArrayType { ElementType.MetadataType: MetadataType.Char }:
                    string limit = p.Length == 3 ? X(1) : "INT32_MAX";
                    return Return($"split_text({r}, {W()}, {limit}, {X(a.Length - 1)}, {c.Describe(result).Name})");
                case "PadRight":
                    Guard($"signed_bits({X()}) < 0", "ArgumentOutOfRangeException");
                    return Return($"padded({r}, 0u - {X()})");
                case "Insert":
                    Guard($"{X()} > {r}->length", "ArgumentOutOfRangeException");
                    return Return($"from_wide(wide({r}).insert({X()}, {W(1)}))");
                case "Remove":
                    Guard($"{X()} > {r}->length || {X(1)} > {r}->length - {X()}", "ArgumentOutOfRangeException");
                    return Return($"from_wide(wide({r}).erase({X()}, {X(1)}))");
                case "Concat" when Meta.Span(p[0]) && p.Length >= 2:
                    return Return($"from_wide({string.Join(" + ", Enumerable.Range(0, a.Length).Select(W))})");
                case "Join" when p.Length == 2 && Meta.Span(p[1]):
                    return Return($"join_strings({W()}, span_ptr(addr({X(1)})), 0u, span_length(addr({X(1)})), span_length(addr({X(1)})))");
                case "Join" when p[1].IsArray:
                case "Concat" when p.Length == 1 && p[0].IsArray:
                    int arrayIndex = name == "Join" ? 1 : 0;
                    string array = X(arrayIndex);
                    Guard($"!{array}", "ArgumentNullException");
                    return Return($"join_strings({(arrayIndex == 1 ? W() : "Text()")}, data({array}), {(p.Length == 4 ? X(2) : "0u")}, {(p.Length == 4 ? X(3) : array + "->length")}, {array}->length)");
                case "Join" when p.Length == 2 && p[1] is GenericInstanceType:
                case "Concat" when p.Length == 1 && p[0] is GenericInstanceType:
                    var element = ((GenericInstanceType)p[^1]).GenericArguments[0];
                    var join = c.SupportMethod("TextSequences`1", [element], "Join");
                    string sep = name == "Concat" ? "nullptr" : p[0].MetadataType == MetadataType.Char ? Temp(Core.String, $"char_string({X()})").Name : X();
                    Check();
                    return Return($"{join.Name}({sep}, {X(a.Length - 1)})");
                case "Format" when p.Length is >= 2 and <= 5 && p[^1].MetadataType == MetadataType.Object:
                    int format = p[0].FullName == "System.IFormatProvider" ? 1 : 0;
                    if (p[format].MetadataType != MetadataType.String ||
                        p.Skip(format + 1).Any(t => t.MetadataType != MetadataType.Object)) return false;
                    Guard($"!{X(format)}", "ArgumentNullException");
                    string args = string.Join(", ", a.Skip(format + 1).Select(v => v.Name));
                    return Return($"format_objects({X(format)}, reinterpret_cast<const byte*>(std::initializer_list<Ref>{{{args}}}.begin()), {p.Length - format - 1}u)");
                case "Format" when p[^1].IsArray:
                    string pack = X(a.Length - 1);
                    Guard($"!{pack} || !{X(a.Length - 2)}", "ArgumentNullException");
                    return Return($"format_objects({X(a.Length - 2)}, data({pack}), {pack}->length)");
                case "Format" when Meta.Span(p[^1]):
                    Guard($"!{X(a.Length - 2)}", "ArgumentNullException");
                    string items = $"addr({X(a.Length - 1)})";
                    return Return($"format_objects({X(a.Length - 2)}, span_ptr({items}), span_length({items}))");
            }
        }
        if (owner == "System.Text.StringBuilder")
        {
            switch (name)
            {
                case ".ctor" when create && p.Length <= 1: return Return($"builder_new({c.Describe(env.Owner).Name}, {(a.Length == 1 ? X() : "16u")})");
                case "get_Length": return Return($"builder_text({r})->length");
                case "Clear": return Return($"builder_clear({r})");
                case "Append" when p.Length == 1: return Return($"builder_append({r}, {W()})");
                case "Append" when p.Length == 3: return Return($"builder_append({r}, wide_part({X()}, {X(1)}, {X(2)}))");
                case "AppendLine": return Return($"builder_append({r}, {(p.Length > 0 ? W() + " + " : "")}L\"\\r\\n\")");
                case "Equals" when Meta.Span(p[0]): return Return($"wide(builder_text({r})) == {W()}");
                case "ToString": return Return($"builder_text({r})");
            }
        }
        if (owner is "System.Text.Encoding" or "System.Text.UTF8Encoding" or "System.Text.UnicodeEncoding" or "System.Text.UTF32Encoding")
        {
            if (name == ".ctor" && create && owner != "System.Text.Encoding")
            {
                bool utf8 = owner == "System.Text.UTF8Encoding";
                string code = utf8 ? "65001u" : owner == "System.Text.UnicodeEncoding" ? "1200u" : "12000u";
                if (!utf8 && p.Length > 0) code += $" + ({X()} ? 1u : 0u)";
                int bom = utf8 ? 0 : 1;
                if (p.Length > bom) code += $" | ({X(bom)} ? 0u : 0x10000u)";
                else if (utf8) code += " | 0x10000u";
                if (p.Length > bom + 1) code += $" | ({X(bom + 1)} ? 0x80000000u : 0u)";
                return Return($"allocate({c.Describe(env.Owner).Name}, 0, {code})");
            }
            string Decoder(string method) => c.SupportMethod("TextDecoder", [], method).Name;
            switch (name)
            {
                case "GetMaxCharCount": return Return($"{Decoder("MaxCharCount")}({r}->length, {X()})");
                case "GetDecoder": return Return($"{Decoder("Create")}({r})");
                case "GetPreamble": return Return($"{Decoder("PreambleBytes")}({r}->length)");
                case "get_Preamble": return Return($"{Decoder("Preamble")}({r}->length)");
                case "get_CodePage": return Return($"({r}->length & 65535u)");
                case "get_Unicode": return Return(c.Shared(result, "1200"));
                case "get_BigEndianUnicode": return Return(c.Shared(result, "1201"));
                case "get_UTF32": return Return(c.Shared(result, "12000"));
                case "get_Default": return Return(c.Shared(result, "65001u | 0x10000u"));
                case "get_ASCII": return Return(c.Shared(result, "20127"));
                case "get_UTF8": return Return(c.Shared(result, "65001"));
                case "GetBytes" when p.Length == 2 && Meta.Span(p[0]) && Meta.Span(p[1]):
                    var arrayType = new ArrayType(Core.Byte);
                    var source = Temp(Core.String, $"from_wide({W()})");
                    Check();
                    var bytes = Temp(arrayType, $"encode_string({source.Name}, {r}->length, {c.Describe(arrayType).Name})");
                    Check();
                    Guard($"{bytes.Name}->length > span_length(addr({X(1)}))", "ArgumentException");
                    Line($"if ({bytes.Name}->length) std::memcpy(span_ptr(addr({X(1)})), data({bytes.Name}), {bytes.Name}->length);");
                    return Return($"{bytes.Name}->length");
                case "GetBytes" when p.Length == 1: return Return($"encode_string({X()}, {r}->length, {c.Describe(result).Name})");
                case "GetString" when Meta.Span(p[0]): return Return($"decode_string(span_ptr(addr({X()})), span_length(addr({X()})), {r}->length)");
                case "GetString" when p[0].IsArray:
                    Guard($"!{X()}", "ArgumentNullException");
                    if (p.Length == 3) Guard($"{X(1)} > {X()}->length || {X(2)} > {X()}->length - {X(1)}", "ArgumentOutOfRangeException");
                    return Return($"decode_string(data({X()}) + {(p.Length == 3 ? X(1) : "0")}, {(p.Length == 3 ? X(2) : X() + "->length")}, {r}->length)");
            }
        }
        if (owner == "System.Convert")
        {
            if (name == "FromBase64String") return Return($"unbase64({X()}, {c.Describe(result).Name})");
            if (name == "FromHexString") return Return($"unhex({X()}, {c.Describe(result).Name})");
            if (name is "ToHexString" or "ToHexStringLower" && p.Length == 1 && p[0].IsArray)
            {
                Guard($"!{X()}", "ArgumentNullException");
                return Return($"hex_text(data({X()}), {X()}->length, {(name == "ToHexStringLower" ? "true" : "false")})");
            }
            if (name is "ToHexString" or "ToHexStringLower" && Meta.Span(p[0]))
                return Return($"hex_text(span_ptr(addr({X()})), span_length(addr({X()})), {(name == "ToHexStringLower" ? "true" : "false")})");
            if (name == "ToInt32" && p.Length == 2 && p[0].MetadataType == MetadataType.String)
                return Return($"parse_integer<uint32_t>({W()}, {X(1)} == 16u ? 512u : {X(1)} == 2u ? 1024u : 7u, true)");
        }
        return false;
    }
}
