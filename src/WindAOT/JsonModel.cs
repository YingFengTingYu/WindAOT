using Mono.Cecil;
using System.Text.Json;

namespace WindAOT;

internal static class JsonModel
{
    internal static CustomAttribute? Attribute(ICustomAttributeProvider item, string name) =>
        item.CustomAttributes.FirstOrDefault(a => a.AttributeType.FullName == "System.Text.Json.Serialization." + name + "Attribute");

    internal static (string Original, string Camel) Names(PropertyDefinition p)
    {
        if (Attribute(p, "JsonPropertyName")?.ConstructorArguments[0].Value is string explicitName)
            return (explicitName, explicitName);
        return (p.Name, JsonNamingPolicy.CamelCase.ConvertName(p.Name));
    }
}
