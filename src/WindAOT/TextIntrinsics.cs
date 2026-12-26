using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private string? Text(TypeReference type, string expr, string spec)
    {
        switch (type.MetadataType)
        {
            case MetadataType.String: return expr;
            case MetadataType.Char: return $"char_string({expr})";
            case MetadataType.Boolean: return $"text_from_utf8({expr} ? \"True\" : \"False\")";
            case MetadataType.Single: case MetadataType.Double: return $"decimal_string({expr}, {spec})";
        }
        if (c.Category(type) is Kind.I4 or Kind.I8 or Kind.Native && !type.IsPointer && !type.Definition().IsEnum)
            return $"integer_string<{c.Storage(type)}>({expr}, {(Signed(type) ? "true" : "false")}, {spec})";
        return c.Windows ? DesktopTextValue(type, expr, spec) : null;
    }

    private bool Interpolation(string name, TypeReference result, TypeReference[] p, Value[] a, string self)
    {
        switch (name)
        {
            case ".ctor" when p.Length == 2 || c.Windows && p.Length == 3 && p[2].FullName == "System.IFormatProvider":
                Line($"store<Ref>({self}, {c.Literal("")});");
                Check();
                return true;
            case "AppendLiteral":
            case "AppendFormatted":
                if (p.Length == 0 || p.Length > 3) return false;
                string spec = "nullptr";
                string? width = null;
                for (int i = 1; i < p.Length; ++i)
                {
                    if (p[i].MetadataType == MetadataType.String) spec = a[i].Name;
                    else if (p[i].MetadataType == MetadataType.Int32) width = a[i].Name;
                    else return false;
                }
                var text = Text(p[0], a[0].Name, spec);
                if (text == null) return false;
                var piece = Temp(Core.String, text);
                Check();
                if (width != null)
                {
                    piece = Temp(Core.String, $"padded({piece.Name}, {width})");
                    Check();
                }
                Line($"store<Ref>({self}, concat(load<Ref>({self}), {piece.Name}));");
                Check();
                return true;
            case "ToStringAndClear":
            case "ToString":
                Push(result, $"load<Ref>({self})");
                if (name == "ToStringAndClear") Line($"store<Ref>({self}, nullptr);");
                return true;
            default: return false;
        }
    }
}
