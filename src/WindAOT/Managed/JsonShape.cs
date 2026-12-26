using System.Text.Json;

namespace WindAOT.Managed;

internal static class JsonShape
{
    public static void ExpectArray(JsonTree node) => node.Expect(JsonValueKind.Array);
    public static void ExpectMap(JsonTree node) => node.Expect(JsonValueKind.Object);
    public static string Name(JsonTree node) => node.Name!;
    public static JsonTree? Member(JsonTree node, string original, string camel, int flags) =>
        node.Find((flags & 1) != 0 ? camel : original);
    public static void Validate(JsonTree node, string original, string camel, int flags)
    {
        ExpectMap(node);
        var allowed = (flags & 1) != 0 ? camel : original;
        for (int i = 0; i < node.Count; ++i)
        {
            string name = node.At(i).Name!;
            if (name.Contains('\u001f') || !allowed.Contains("\u001f" + name + "\u001f", StringComparison.Ordinal))
                throw new JsonException("Unmapped JSON member.");
        }
    }
    public static T EnumValue<T>(JsonTree node, int flags) where T : struct, Enum
    {
        if (node.Kind == JsonValueKind.Number || ((flags & 2) != 0 && node.Kind == JsonValueKind.String))
            if (Enum.TryParse<T>(node.Text, true, out var value)) return value;
        throw JsonTree.Invalid();
    }
}
