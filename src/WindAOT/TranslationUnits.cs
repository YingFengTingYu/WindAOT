using System.Text;
using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    private bool split;

    // The primary translation unit owns the heap, TLS, handles and other mutable
    // state. A method unit sees only declarations of the same objects. Do not
    // give a header-level runtime variable internal linkage in a split program.
    private const string LocalLinkage = """
        #define WA_API static
        #define WA_STATE static
        #define WA_INIT(...) = __VA_ARGS__
        """;

    private const string SharedLinkage = """
        #define WA_API
        #if defined(WA_PRIMARY)
        #define WA_STATE
        #define WA_INIT(...) = __VA_ARGS__
        #else
        #define WA_PART 1
        #define WA_STATE extern
        #define WA_INIT(...)
        #endif
        """;

    private void Includes(StringBuilder sb)
    {
        sb.AppendLine("#include \"wind_rt.hpp\"");
        if (imports.Count > 0) sb.AppendLine("#include \"windaot_imports.h\"");
    }

    private Dictionary<string, string> MethodUnits(MethodPlan? main)
    {
        var units = new Dictionary<string, string>();
        int size = UnitSize ?? 1000;
        split = Windows && main != null && size > 0 && bodies.Count > size;
        if (!split) return units;
        foreach (var group in bodies.Chunk(size))
        {
            var sb = new StringBuilder();
            sb.AppendLine("#include \"program.hpp\"");
            sb.AppendLine("namespace wa {");
            foreach (string body in group) sb.AppendLine(body);
            sb.AppendLine("} // namespace wa");
            units.Add($"unit_{units.Count:D6}.cpp", sb.ToString());
        }
        return units;
    }

    private string SharedDeclarations()
    {
        var sb = new StringBuilder();
        sb.AppendLine("#pragma once");
        Includes(sb);
        sb.AppendLine("namespace wa {");
        WriteTypes(sb);
        WriteLeaves(sb);
        sb.AppendLine("""
            size_t array_stride(uint32_t);
            bool is_array(uint32_t);
            bool array_accepts(uint32_t, uint32_t);
            extern Ref type_objects[];
            extern Ref assembly_objects[];
            uint32_t assembly_id(uint32_t);
            Ref object_text(Ref obj, Ref format = nullptr);
            Ref format_objects(Ref, const byte*, uint32_t);
            extern const EmbeddedData embedded_resources[];
            """);
        if (MemberLookup)
        {
            sb.AppendLine("Ref lookup_member(uint32_t, Ref, uint32_t, bool);");
            sb.AppendLine("Ref invoke_member(Ref, Ref, Ref);");
        }
        if (ArrayBoxing) sb.AppendLine("Ref array_box(Ref, uint32_t);");
        if (ArrayElementTypes) sb.AppendLine("uint32_t array_element_type(uint32_t);");
        if (FieldsUsed)
        {
            sb.AppendLine("Ref find_instance_field(uint32_t, Ref, uint32_t, uint32_t);");
            sb.AppendLine("Ref field_value(Ref, Ref);");
            sb.AppendLine("void write_field(Ref, Ref, Ref);");
        }
        if (Colors) sb.AppendLine("void lookup_color(Ref, byte*, byte*, byte*);");
        if (EnumParseBoxing) sb.AppendLine("Ref enum_parse_boxed(Ref, Ref, bool);");
        foreach (var e in layouts.Values.Where(l => !l.Type.IsArray && l.Type.MetadataType == MetadataType.ValueType &&
                     l.Type.Definition().IsEnum))
            sb.AppendLine($"extern const EnumInfo enum_{e.Name};");
        foreach (var item in literals)
        {
            sb.AppendLine($"extern Ref str{item.Value};");
            sb.AppendLine($"extern const uint16_t chars{item.Value}[{Math.Max(1, item.Key.Length)}];");
        }
        foreach (var value in rva.Values) sb.AppendLine($"extern byte {value.Name}[{value.Bytes.Length}];");
        foreach (var g in globals.Values) sb.AppendLine($"extern {Storage(g.Type)} {g.Name};");
        foreach (var m in methods.Values) sb.AppendLine(Prototype(m) + ";");
        foreach (var op in valueBodies) sb.AppendLine(op.Prototype + ";");
        foreach (var site in virtuals.Values.Concat(invokes.Values)) sb.AppendLine(DispatchPrototype(site) + ";");
        foreach (var init in initializers.Values) sb.AppendLine($"void {init.Name}();");
        foreach (var contract in contracts.Values) sb.AppendLine($"extern const GUID {contract.Symbol};");
        foreach (var cb in callbacks.Values) sb.AppendLine($"extern CallbackSlot {cb.Name}_slots[64];");
        sb.AppendLine("} // namespace wa");
        return sb.ToString();
    }
}
