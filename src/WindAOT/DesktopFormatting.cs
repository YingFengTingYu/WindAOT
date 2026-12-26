using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal static string WideLiteral(string value) =>
        "L\"" + string.Concat(value.Select(c => "\\x" + ((int)c).ToString("x4"))) + "\"";

    internal string EnumLabel(TypeReference t) => "enum_" + Describe(t).Name;
    internal bool EnumParseBoxing { get; set; }

    private void WriteDesktopFormatting(StringBuilder sb)
    {
        var enums = layouts.Values.Where(l => !l.Type.IsArray && l.Type.MetadataType == MetadataType.ValueType &&
            l.Type.Definition().IsEnum).ToArray();
        foreach (var e in enums)
        {
            var def = e.Type.Definition();
            ulong mask = e.Size == 8 ? ulong.MaxValue : (1UL << (e.Size * 8)) - 1;
            var entries = def.Fields.Where(f => f.IsLiteral && f.HasConstant).Select(f =>
                (Name: f.Name, Value: (f.Constant is ulong v ? v : unchecked((ulong)Convert.ToInt64(f.Constant))) & mask))
                .OrderBy(x => x.Value).ToArray();
            bool flags = def.CustomAttributes.Any(a => a.AttributeType.FullName == "System.FlagsAttribute");
            bool signed = Underlying(e.Type).MetadataType is MetadataType.SByte or MetadataType.Int16 or MetadataType.Int32 or MetadataType.Int64;
            sb.AppendLine($"static const EnumEntry entries_{e.Name}[] = {{");
            foreach (var entry in entries) sb.AppendLine($"    {{{entry.Value}ull, {WideLiteral(entry.Name)}}},");
            if (entries.Length == 0) sb.AppendLine("    {0, L\"\"}");
            sb.AppendLine("};");
            sb.AppendLine($"WA_API const EnumInfo enum_{e.Name} = {{entries_{e.Name}, {entries.Length}u, {e.Size}u, {(signed ? 1 : 0)}, {(flags ? 1 : 0)}}};");
        }
        if (EnumParseBoxing)
        {
            sb.AppendLine("""
                WA_API Ref enum_parse_boxed(Ref type, Ref text, bool ignore) {
                    if (!type || !text) { raise(E_ArgumentNullException); return nullptr; }
                    switch (type->length) {
                """);
            foreach (var e in enums)
                sb.AppendLine($"        case {e.Name}: return enum_box<{Storage(e.Type)}>({e.Name}, enum_{e.Name}, text, ignore);");
            sb.AppendLine("        default: raise(E_ArgumentException); return nullptr;\n    }\n}");
        }
        sb.AppendLine("WA_API Ref object_text(Ref obj, Ref format" + (split ? "" : " = nullptr") +
            ") { if (!obj) return nullptr; switch (obj->type) {");
        foreach (var l in layouts.Values.Where(x => !x.Type.IsArray))
        {
            string? expr = l.Type.FullName switch
            {
                "System.String" => "obj",
                "System.Text.StringBuilder" => "builder_text(obj)",
                "System.Uri" => "uri_text(obj)",
                "System.Type" => "text_from_utf8(type_name(obj->length))",
                "System.Char" => "char_string(load<uint16_t>(data(obj)))",
                "System.Boolean" => "text_from_utf8(data(obj)[0] ? \"True\" : \"False\")",
                "System.IntPtr" or "System.Int64" or "System.Int32" or "System.Int16" or "System.SByte" =>
                    $"integer_string(load<{Storage(l.Type)}>(data(obj)), true, format)",
                "System.UIntPtr" or "System.UInt64" or "System.UInt32" or "System.UInt16" or "System.Byte" =>
                    $"integer_string(load<{Storage(l.Type)}>(data(obj)), false, format)",
                "System.Single" or "System.Double" => $"decimal_string(load<{Storage(l.Type)}>(data(obj)), format)",
                _ when enums.Contains(l) => $"enum_text(enum_{l.Name}, load<{Storage(l.Type)}>(data(obj)), format)",
                _ when IsException(l.Type) => "load<Ref>(data(obj)) ? load<Ref>(data(obj)) : text_from_utf8(type_name(obj->type))",
                _ => null
            };
            if (expr != null) sb.AppendLine($"    case {l.Name}: return {expr};");
        }
        sb.AppendLine("    default: return text_from_utf8(type_name(obj->type)); } }");
        sb.AppendLine("""
            WA_API Ref format_objects(Ref format, const byte* args, uint32_t count) {
                Text s = wide(format), output;
                Ref spec = nullptr;
                Root slots[] = {{&spec, false}};
                Frame frame(slots);
                for (size_t i = 0; i < s.size(); ++i) {
                    if ((s[i] == '{' || s[i] == '}') && i + 1 < s.size() && s[i+1] == s[i]) { output += s[i++]; continue; }
                    if (s[i] != '{') { output += s[i]; continue; }
                    size_t end = s.find('}', i+1);
                    if (end == Text::npos) { raise(E_FormatException); return nullptr; }
                    Text key = s.substr(i+1, end-i-1);
                    size_t colon = key.find(':'), comma = key.find(',');
                    if (key.empty() || !digit_ascii(key[0])) { raise(E_FormatException); return nullptr; }
                    uint32_t index = uint32_t(std::wcstoul(key.c_str(), nullptr, 10));
                    if (index >= count) { raise(E_FormatException); return nullptr; }
                    spec = colon == Text::npos ? nullptr : from_wide(key.substr(colon + 1));
                    if (error) return nullptr;
                    Ref item = load<Ref>(args + size_t(index) * sizeof(Ref));
                    Text value = wide(object_text(item, spec));
                    if (error) return nullptr;
                    int align = comma < colon ? int(std::wcstol(key.c_str() + comma + 1, nullptr, 10)) : 0;
                    if (align > 1000000 || align < -1000000) { raise(E_FormatException); return nullptr; }
                    if (size_t(std::abs(align)) > value.size())
                        value.insert(align > 0 ? 0 : value.size(), size_t(std::abs(align)) - value.size(), L' ');
                    output += value;
                    i = end;
                }
                return from_wide(output);
            }
            """);
    }
}

internal sealed partial class MethodEmitter
{
    private string? DesktopTextValue(TypeReference t, string value, string spec)
    {
        if (Meta.Span(t) && ((GenericInstanceType)t).GenericArguments[0].MetadataType == MetadataType.Char)
            return $"from_wide(wide_span(addr({value})))";
        if (t.FullName == "System.UInt128" && spec == "nullptr")
            return $"{c.SupportMethod("SupportFormatting", [], "WideUnsigned").Name}({value})";
        if (t.FullName == "System.Text.Json.JsonElement")
            return $"{c.SupportMethod("TreeElement", [], "ToString").Name}(addr({value}))";
        if (t is GenericInstanceType tuple && tuple.ElementType.FullName.StartsWith("System.ValueTuple`", StringComparison.Ordinal) &&
            tuple.GenericArguments.Count <= 7)
        {
            var fields = c.Describe(t).Fields;
            var text = Temp(Core.String, c.Literal("("));
            Check();
            for (int i = 0; i < tuple.GenericArguments.Count; ++i)
            {
                var field = fields["Item" + (i + 1)];
                var item = Temp(field.Type, c.ReadValue(field.Type,
                    $"load<{c.Storage(field.Type)}>(addr({value}) + {field.Offset})"));
                var format = Text(field.Type, item.Name, "nullptr");
                if (format == null) return null;
                var part = Temp(Core.String, format);
                Check();
                if (i != 0)
                {
                    var comma = Temp(Core.String, c.Literal(", "));
                    Check();
                    Line($"{text.Name} = concat({text.Name}, {comma.Name});");
                    Check();
                }
                Line($"{text.Name} = concat({text.Name}, {part.Name});");
                Check();
            }
            var end = Temp(Core.String, c.Literal(")"));
            Check();
            return $"concat({text.Name}, {end.Name})";
        }
        if (t.FullName == "System.Guid") return $"guid_string(addr({value}), {spec})";
        if (c.Category(t) == Kind.Reference) return $"object_text({value}, {spec})";
        if (t.Definition().IsEnum) return $"enum_text({c.EnumLabel(t)}, {value}, {spec})";
        if (t is GenericInstanceType g && g.ElementType.FullName == "System.Nullable`1")
        {
            var item = g.GenericArguments[0];
            var offset = c.Describe(t).Fields["value"].Offset;
            var local = Temp(item, c.ReadValue(item, $"load<{c.Storage(item)}>(addr({value}) + {offset})"));
            var text = Text(item, local.Name, spec);
            if (text != null) return $"(load<byte>(addr({value})) ? {text} : new_string(0))";
        }
        if ((!t.Framework() || c.FrameworkIL(t)) && t.Definition().Methods.FirstOrDefault(m => !m.IsStatic && m.Name == "ToString" && m.Parameters.Count == 0) is { } def)
            return $"{c.Request(def, new Binding(t)).Name}(addr({value}))";
        return null;
    }
}
