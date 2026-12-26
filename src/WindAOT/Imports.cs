using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly SortedDictionary<string, string> imports = new(StringComparer.Ordinal);

    // Only statically linked C symbols are accepted. Dynamic library loading and the
    // CLR marshaller are intentionally absent on the target.
    internal string Import(MethodDefinition method)
    {
        var info = method.PInvokeInfo;
        if (info == null || info.Module.Name != "__Internal" || !info.IsCallConvCdecl ||
            info.SupportsLastError || !method.IsStatic || method.HasGenericParameters)
            throw new Diagnostic($"Only static cdecl __Internal imports without SetLastError are supported: '{method.FullName}'.");
        string symbol = info.EntryPoint;
        if (string.IsNullOrEmpty(symbol) || !char.IsAsciiLetter(symbol[0]) || symbol != Meta.Identifier(symbol) ||
            symbol.Contains("__") || symbol.StartsWith("windaot_", StringComparison.Ordinal))
            throw new Diagnostic($"Unsupported imported C symbol '{symbol}'.");
        if (method.MethodReturnType.HasMarshalInfo || method.Parameters.Any(p => p.HasMarshalInfo))
            throw new Diagnostic($"Explicit marshaling is not supported: '{method.FullName}'.");
        string NativeType(TypeReference t, bool result)
        {
            if (t.MetadataType is MetadataType.Boolean or MetadataType.Char || t.IsByReference)
                throw new Diagnostic($"Use an explicit integer or pointer for imported parameter '{t}'.");
            return ExportType(t, result);
        }
        string args = method.HasParameters ? string.Join(", ", method.Parameters.Select(p => NativeType(p.ParameterType, false))) : "void";
        string declaration = $"{NativeType(method.ReturnType, true)} {symbol}({args});";
        if (imports.TryGetValue(symbol, out var old) && old != declaration)
            throw new Diagnostic($"Conflicting prototypes for native import '{symbol}'.");
        imports[symbol] = declaration;
        return symbol;
    }

    private string ImportHeader()
    {
        var sb = new StringBuilder();
        sb.AppendLine("""
            #pragma once
            #include <stdint.h>
            #ifdef __cplusplus
            extern "C" {
            #endif
            /* Provide these symbols when linking the application. */
            """);
        foreach (var declaration in imports.Values) sb.AppendLine(declaration);
        sb.AppendLine("#ifdef __cplusplus\n}\n#endif");
        return sb.ToString();
    }
}

internal sealed partial class MethodEmitter
{
    private void ImportCall(MethodDefinition method, Value[] args)
    {
        string symbol = c.Import(method);
        Init(method.DeclaringType);
        var arguments = args.Select((value, i) =>
        {
            var type = method.Parameters[i].ParameterType;
            var expr = As(value, type);
            if (type.IsPointer) return $"reinterpret_cast<void*>({expr})";
            return Signed(c.Underlying(type)) ? $"signed_bits({expr})" : expr;
        });
        string call = $"::{symbol}({string.Join(", ", arguments)})";
        Push(method.ReturnType, c.ReadValue(method.ReturnType, call));
    }
}
