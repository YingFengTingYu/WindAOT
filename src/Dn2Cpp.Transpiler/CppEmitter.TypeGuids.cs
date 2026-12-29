using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // Read the same named attribute and one fixed string as NativeAOT's
    // NativeFormatRuntimeNamedTypeInfo. Opaque and framework TypeDefs may
    // have no reflection member rows. Don't root their members or attributes.
    private static string? TypeGuidAttribute(Module module, TypeDefinitionHandle handle)
    {
        var reader = module.Reader;
        foreach (var id in reader.GetTypeDefinition(handle).GetCustomAttributes())
        {
            var attr = reader.GetCustomAttribute(id);
            if (Compilation.AttributeTypeName(reader, attr) != "System.Runtime.InteropServices.GuidAttribute")
                continue;
            var signature = reader.GetBlobReader(attr.Constructor.Kind == HandleKind.MethodDefinition
                ? reader.GetMethodDefinition((MethodDefinitionHandle)attr.Constructor).Signature
                : reader.GetMemberReference((MemberReferenceHandle)attr.Constructor).Signature);
            if (signature.RemainingBytes != 4 || signature.ReadByte() != 0x20 || signature.ReadByte() != 1
                || signature.ReadByte() != (byte)SignatureTypeCode.Void || signature.ReadByte() != (byte)SignatureTypeCode.String)
                continue;
            var value = reader.GetBlobReader(attr.Value);
            if (value.RemainingBytes >= 3 && value.ReadUInt16() == 1 && value.ReadSerializedString() is string text)
                return text;
        }
        return null;
    }

    // Keep only explicit entries, keyed by the declaring TypeDef handle.
    // No extra fields in Dn2CppTypeInfo. The managed cache calls this only
    // on a miss and reads the original string from the normal literal pool.
    private void EmitTypeGuidAttributes(CppOutput output)
    {
        if (!_literals.ReadsTypeGuidAttribute)
            return;

        var values = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var type in _c.Classes)
            if (type.Context.TypeArgs.Length == 0 && !type.Handle.IsNil
                && TypeInfoSymbolDefined(type.CppTypeInfoName)
                && TypeGuidAttribute(type.Module, type.Handle) is { } value)
                values[TypeInfoRef(type, "Type.GUID")] = value;
        foreach (var (key, symbol) in _genericDefSyms)
            if (_c.OpenGenericDefHandleByName(key) is { } definition
                && TypeGuidAttribute(definition.Module, definition.Handle) is { } value)
                values["&" + symbol] = value;

        const string signature = "Dn2CppString* dn2cpp_type_guid_attribute(const Dn2CppTypeInfo* type)";
        output.Header.AppendLine(signature + ";");
        var sb = output.BeginDataBlock();
        sb.AppendLine(signature + " {");
        if (values.Count != 0)
        {
            sb.AppendLine("    static const struct { const Dn2CppTypeInfo* type; int32_t literal; } rows[] = {");
            foreach (var (type, text) in values)
                sb.AppendLine($"        {{ {type}, {_literals.GetOrAddIndex(text)} }},");
            sb.AppendLine("    };");
            sb.AppendLine("    for (const auto& row : rows)");
            sb.AppendLine($"        if (row.type == type) return {LiteralPool.StringTableSymbol}[row.literal];");
        }
        else
            sb.AppendLine("    (void)type;");
        sb.AppendLine("    return nullptr;");
        sb.AppendLine("}");
    }
}
