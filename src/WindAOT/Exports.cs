using System.Text;
using Mono.Cecil;

namespace WindAOT;

internal sealed partial class Compiler
{
    private sealed record Export(string Symbol, MethodPlan Method);
    private readonly List<Export> exports = [];

    private void AddExport(string selector)
    {
        var parts = selector.Split('=', 2);
        var candidates = Module.GetTypes().SelectMany(t => t.Methods)
            .Where(m => m.IsPublic && m.IsStatic && !m.IsConstructor && m.DeclaringType.FullName + "::" + m.Name == parts[0])
            .ToList();
        if (candidates.Count != 1)
            throw new Diagnostic($"Expected one public static method for export '{parts[0]}', found {candidates.Count}.");
        var def = candidates[0];
        string suffix = parts.Length == 2 ? parts[1] : def.Name;
        if (suffix.Length == 0 || suffix.StartsWith('_') || suffix != Meta.Identifier(suffix) || suffix.Contains("__"))
            throw new Diagnostic($"Invalid export name '{suffix}'. Use ASCII letters, numbers and underscores.");
        string symbol = "windaot_" + suffix;
        if (exports.Any(e => e.Symbol == symbol) || suffix is "reset" or "last_error")
            throw new Diagnostic($"Duplicate or reserved export name '{suffix}'.");
        var method = Request(def, new Binding(def.DeclaringType));
        _ = ExportType(method.Result, true);
        foreach (var param in method.Arguments) _ = ExportType(param, false);
        exports.Add(new Export(symbol, method));
    }

    private string ExportType(TypeReference t, bool result)
    {
        if (!result && t is ByReferenceType byref) return ExportType(byref.ElementType, true) + "*";
        if (!result && t.IsPointer) return "void*";
        return Underlying(t).MetadataType switch
        {
            MetadataType.Void when result => "void",
            MetadataType.Boolean or MetadataType.Byte => "uint8_t",
            MetadataType.SByte => "int8_t",
            MetadataType.Int16 => "int16_t",
            MetadataType.UInt16 or MetadataType.Char => "uint16_t",
            MetadataType.Int32 => "int32_t",
            MetadataType.UInt32 => "uint32_t",
            MetadataType.Int64 => "int64_t",
            MetadataType.UInt64 => "uint64_t",
            MetadataType.IntPtr => "intptr_t",
            MetadataType.UIntPtr => "uintptr_t",
            MetadataType.Single => "float",
            MetadataType.Double => "double",
            _ => throw new Diagnostic($"Unsupported native export type '{t}'. Use scalar arguments or references to scalars.")
        };
    }

    private string ExportDeclaration(Export e)
    {
        var signature = e.Method.Arguments.Select((t, i) => ExportType(t, false) + " a" + i).ToList();
        if (Category(e.Method.Result) != Kind.Void)
            signature.Add(ExportType(e.Method.Result, true) + "* result");
        return $"int {e.Symbol}({(signature.Count == 0 ? "void" : string.Join(", ", signature))})";
    }

    private string ExportsHeader()
    {
        var sb = new StringBuilder();
        sb.AppendLine("""
            #pragma once
            #include <stdint.h>
            #ifdef __cplusplus
            extern "C" {
            #endif
            /* Single-threaded. Returns 0 on success, 1 on managed failure, 2 on ABI/argument errors.
               Output remains unchanged on failure. Ref/out arguments may already have been modified. */
            const char* windaot_last_error(void);
            void windaot_reset(void);
            """);
        foreach (var export in exports) sb.AppendLine(ExportDeclaration(export) + ";");
        sb.AppendLine("#ifdef __cplusplus\n}\n#endif");
        return sb.ToString();
    }

    private string ExportArgument(TypeReference type, int i) => type switch
    {
        ByReferenceType => $"reinterpret_cast<wa::byte*>(a{i})",
        PointerType => $"reinterpret_cast<uintptr_t>(a{i})",
        _ => $"static_cast<{Storage(type)}>(a{i})"
    };

    private void WriteExports(StringBuilder sb)
    {
        sb.AppendLine("static const char* last_error = nullptr;");
        sb.AppendLine("static void reset() {");
        sb.AppendLine("    error = nullptr; last_error = nullptr;");
        foreach (int n in literals.Values) sb.AppendLine($"    str{n} = nullptr;");
        foreach (var g in globals.Values) sb.AppendLine($"    {g.Name} = {{}};");
        foreach (var init in initializers.Values)
            sb.AppendLine($"    {init.Name}_failure = nullptr; {init.Name}_state = 0;");
        sb.AppendLine("    sweep();\n}");
        sb.AppendLine("} // namespace wa");
        sb.AppendLine("#include \"windaot.h\"");
        sb.AppendLine("extern \"C\" const char* windaot_last_error(void) { return wa::last_error; }");
        sb.AppendLine("extern \"C\" void windaot_reset(void) { wa::reset(); }");
        foreach (var export in exports)
        {
            var method = export.Method;
            bool hasResult = Category(method.Result) != Kind.Void;
            sb.AppendLine("extern \"C\" " + ExportDeclaration(export) + " {");
            sb.AppendLine("    wa::last_error = nullptr; wa::error = nullptr;");
            sb.AppendLine("    if (!wa::check_target()) { wa::last_error = \"target byte order mismatch\"; return 2; }");
            if (hasResult)
                sb.AppendLine("    if (!result) { wa::last_error = \"null result pointer\"; return 2; }");
            for (int i = 0; i < method.Arguments.Length; i++)
                if (method.Arguments[i].IsByReference)
                    sb.AppendLine($"    if (!a{i}) {{ wa::last_error = \"null byref argument\"; return 2; }}");
            var args = string.Join(", ", method.Arguments.Select(ExportArgument));
            sb.AppendLine($"    {(hasResult ? "const auto value = " : "")}wa::{method.Name}({args});");
            sb.AppendLine("    if (wa::error) { wa::last_error = wa::type_name(wa::error->type); return 1; }");
            if (hasResult)
            {
                var output = ExportType(method.Result, true);
                string convert = output.StartsWith("int", StringComparison.Ordinal)
                    ? $"wa::signed_bits(static_cast<{Storage(method.Result)}>(value))" : $"static_cast<{output}>(value)";
                sb.AppendLine($"    *result = {convert};");
            }
            sb.AppendLine("    return 0;\n}");
        }
    }
}
