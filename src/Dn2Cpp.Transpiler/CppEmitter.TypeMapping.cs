namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    private void EmitTypeMappings(CppOutput output)
    {
        if (!_c.HasTypeMapRequests) return;
        string Identity(TypeDesc type)
        {
            if (type.Kind == TypeKind.Class && type.Class is { } cls)
                return CoreIntrinsics.RuntimeTypeInfoSymbol(cls) ?? TypeInfoRef(cls, "type map");
            if (type.Kind == TypeKind.SZArray && ArrayTypeInfoDeclared(type.Element!, "type map"))
                return MethodCompiler.PreciseArrayTypeInfoExprOf(type.Element!);
            if (type.Kind == TypeKind.MDArray)
            {
                string symbol = "ti_md_" + Compilation.ArrayElemMangle(type);
                if (TypeInfoSymbolDefined(symbol)) return "&" + symbol;
            }
            if (type.Kind == TypeKind.Primitive && MethodCompiler.TypeInfoExprOf(type) is { } primitive)
                return primitive;
            throw new NotSupportedException("No exact type map identity for " + type);
        }

        foreach (bool external in new[] { true, false })
        {
            var rows = _c.ActiveTypeMappings.Where(row => (row.Name is not null) == external).ToArray();
            string name = external ? "dn2cpp_typemap_external" : "dn2cpp_typemap_proxy";
            string key = external ? "Dn2CppString*" : "Dn2CppType*";
            string signature = $"Dn2CppType* {name}(Dn2CppType* group, {key} key)";
            output.Header.AppendLine(signature + ";");
            var sb = output.BeginDataBlock();
            sb.AppendLine(signature + " {");
            if (rows.Length != 0)
            {
                string keyType = external ? "int32_t" : "const Dn2CppTypeInfo*";
                sb.AppendLine($"    static const struct {{ const Dn2CppTypeInfo* group; {keyType} key; const Dn2CppTypeInfo* target; }} rows[] = {{");
                foreach (var row in rows)
                {
                    string source = external ? _literals.GetOrAddIndex(row.Name!).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : Identity(row.Condition!);
                    sb.AppendLine($"        {{ {Identity(row.Group)}, {source}, {Identity(row.Target)} }},");
                }
                sb.AppendLine("    };");
                sb.AppendLine("    const auto* g = dn2cpp_type_require(group);");
                if (!external) sb.AppendLine("    const auto* k = dn2cpp_type_require(key);");
                sb.AppendLine("    for (const auto& row : rows)");
                string equal = external ? $"dn2cpp_string_equals(key, {LiteralPool.StringTableSymbol}[row.key])"
                    : "row.key == k";
                sb.AppendLine($"        if (row.group == g && {equal}) return dn2cpp_get_type_from_handle(row.target);");
            }
            else sb.AppendLine("    (void)group; (void)key;");
            sb.AppendLine("    return nullptr;");
            sb.AppendLine("}");
        }
    }
}
