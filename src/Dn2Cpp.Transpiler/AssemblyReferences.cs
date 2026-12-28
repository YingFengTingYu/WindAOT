using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // Retain the original AssemblyRef rows in declaration order, independently
    // of which targets were actually loaded or survived trimming. A reference
    // can bind to a different version from the one recorded by the caller.
    private void EmitAssemblyReferences(CppOutput output)
    {
        var names = new List<string>();
        var ranges = new List<(string Assembly, int Start, int Count)>();
        foreach (var module in _c.Modules)
        {
            if (module.AssemblyName.Length == 0) continue;
            using var input = File.OpenRead(_c.OriginalAssemblyPaths[module.Index]);
            using var pe = new PEReader(input, PEStreamOptions.PrefetchMetadata);
            var reader = pe.GetMetadataReader();
            if (reader.GetString(reader.GetAssemblyDefinition().Name) != module.AssemblyName)
                throw new InvalidDataException($"Assembly identity changed while emitting {module.AssemblyName}");
            int start = names.Count;
            foreach (var handle in reader.AssemblyReferences)
                names.Add(reader.GetAssemblyReference(handle).GetAssemblyName().FullName);
            ranges.Add((module.AssemblyName, start, names.Count - start));
        }
        const string signature = "const char* const* dn2cpp_image_assembly_references(const char* owner, int32_t* count)";
        output.Header.AppendLine(signature + ";");
        var text = output.Data;
        text.AppendLine(signature + " {");
        text.AppendLine("    static const char* const names[] = {");
        foreach (string name in names)
            text.AppendLine($"        {CppUtf8Literal(name).Replace("?", "\\?")},");
        text.AppendLine("        nullptr };");
        text.AppendLine("    struct Range { const char* name; int32_t start; int32_t count; };");
        text.AppendLine("    static const Range ranges[] = {");
        foreach (var entry in ranges)
            text.AppendLine($"        {{ {CppUtf8Literal(entry.Assembly).Replace("?", "\\?")}, {entry.Start}, {entry.Count} }},");
        text.AppendLine("    };");
        text.AppendLine("    for (const auto& range : ranges) {");
        text.AppendLine("        if (!dn2cpp_assembly_equals(owner, range.name)) continue;");
        text.AppendLine("        *count = range.count;");
        text.AppendLine("        return names + range.start;");
        text.AppendLine("    }");
        text.AppendLine("    dn2cpp_throw_platform_not_supported(\"Assembly reference metadata is unavailable.\");");
        text.AppendLine("}");
    }
}

internal sealed partial class MethodCompiler
{
    private bool EmitAssemblyReferenceList(TypeDesc resultType)
    {
        if (Comp.ReachManagedMethod("System.Reflection.AssemblyName", ".ctor",
                ps => ps is [{ IsString: true }], allocates: true) is not { } ctor)
            return false;
        Comp.NoteAssemblyReferenceUse();
        var assembly = Pop();
        var type = ctor.DeclaringClass;
        string count = NewTemp("int32_t");
        string names = NewTemp("const char* const*");
        string array = NewTemp("Dn2CppArrayRef*");
        string index = NewTemp("int32_t");
        string display = NewTemp("Dn2CppString*");
        string instance = NewTemp(type.CppStructName + "*");
        Emit($"{names} = dn2cpp_image_assembly_references({AssemblyNameOf(assembly)}, &{count});");
        Emit($"{array} = dn2cpp_newarr_ref({count});");
        Emit($"for ({index} = 0; {index} < {count}; ++{index}) {{");
        Emit($"    {display} = dn2cpp_string_from_utf8({names}[{index}], (int32_t)std::strlen({names}[{index}]));");
        Emit($"    {instance} = ({type.CppStructName}*)dn2cpp_alloc(sizeof({type.CppStructName}));");
        Emit($"    ((Dn2CppObject*){instance})->type = &{type.CppTypeInfoName};");
        Emit($"    {DirectCall(ctor, new List<string> { instance, display })};");
        Emit($"    dn2cpp_gc_store_ref(&{array}->data[{index}], (Dn2CppObject*){instance});");
        Emit("}");
        PushReflectionMemberArray(array, resultType);
        return true;
    }
}
