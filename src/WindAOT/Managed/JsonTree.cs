using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WindAOT.Managed;

// Shared by the DOM API and the statically generated object readers. A null
// reference means a missing property. A JSON null has its own kind.
internal class JsonTree(JsonValueKind kind, string? text)
{
    internal readonly JsonValueKind Kind = kind;
    internal bool DocumentDisposed;
    internal readonly string? Text = text;
    internal string? Name;
    internal JsonTree? Parent;
    internal string? Source;
    internal int Start;
    internal int Length;
    internal readonly List<JsonTree>? Children = kind is JsonValueKind.Object or JsonValueKind.Array ? new() : null;
    internal bool IsNull => Kind == JsonValueKind.Null;
    internal int Count => Children?.Count ?? 0;
    internal JsonTree At(int index) => Children![index];
    internal void Expect(JsonValueKind expected)
    {
        if (Kind != expected) throw new JsonException("Incorrect JSON value kind.");
    }
    private int FindIndex(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        Expect(JsonValueKind.Object);
        bool ignoreCase = this is JsonMap map && map.IgnoreCase;
        for (int i = Count - 1; i >= 0; --i)
        {
            string? key = At(i).Name;
            if (key == name || (ignoreCase && string.Equals(key, name, StringComparison.OrdinalIgnoreCase))) return i;
        }
        return -1;
    }
    internal JsonTree? Find(string name)
    {
        int index = FindIndex(name);
        return index < 0 ? null : At(index);
    }
    public JsonTree? this[string name]
    {
        get
        {
            var value = Find(name);
            return value == null || value.IsNull ? null : value;
        }
        set
        {
            int index = FindIndex(name);
            var previous = index < 0 ? null : At(index);
            var child = value ?? new JsonScalar(JsonValueKind.Null, null);
            if (child == previous) return;
            if (child.Parent != null) throw new InvalidOperationException("The node already has a parent.");
            for (JsonTree? ancestor = this; ancestor != null; ancestor = ancestor.Parent)
                if (ancestor == child) throw new InvalidOperationException("JSON cycle.");
            child.Name = previous?.Name ?? name;
            if (previous != null)
            {
                Children![index] = child;
                previous.Parent = null;
                previous.Name = null;
            }
            else Children!.Add(child);
            child.Parent = this;
        }
    }

    public void WriteTo(TreeWriter writer, JsonSerializerOptions? options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteNode(this);
    }

    internal string? String()
    {
        if (IsNull) return null;
        Expect(JsonValueKind.String);
        return Text;
    }
    internal bool Boolean()
    {
        if (Kind != JsonValueKind.True) Expect(JsonValueKind.False);
        return Kind == JsonValueKind.True;
    }
    internal int Integer() => Kind == JsonValueKind.Number && int.TryParse(Text, out int n) ? n : throw Invalid();
    internal uint Unsigned() => Kind == JsonValueKind.Number && uint.TryParse(Text, out uint n) ? n : throw Invalid();
    internal long Long() => Kind == JsonValueKind.Number && long.TryParse(Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n : throw Invalid();
    internal byte Byte() => Kind == JsonValueKind.Number && byte.TryParse(Text.AsSpan(), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte n) ? n : throw Invalid();
    internal float Single() => Kind == JsonValueKind.Number && float.TryParse(Text.AsSpan(), NumberStyles.Float, CultureInfo.InvariantCulture, out float n) ? n : throw Invalid();
    internal double Double() => Kind == JsonValueKind.Number && double.TryParse(Text.AsSpan(), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : throw Invalid();
    internal static JsonException Invalid() => new JsonException("Invalid JSON value.");

    public static JsonTree? Parse(ReadOnlySpan<byte> source, JsonNodeOptions? nodes, JsonDocumentOptions options)
    {
        var value = new JsonInput(JsonInput.Utf8(source), options).Read();
        return value.IsNull ? null : value;
    }
}

internal sealed class JsonMap(JsonNodeOptions? options) : JsonTree(JsonValueKind.Object, null), IEnumerable<KeyValuePair<string, JsonTree?>>
{
    private readonly bool ignoreCase = options?.PropertyNameCaseInsensitive ?? false;
    public IEnumerator<KeyValuePair<string, JsonTree?>> GetEnumerator()
    {
        foreach (var element in Children!)
            yield return new KeyValuePair<string, JsonTree?>(element.Name!, element.IsNull ? null : element);
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    internal bool IgnoreCase => ignoreCase;
}

internal sealed class JsonList() : JsonTree(JsonValueKind.Array, null), IEnumerable<JsonTree?>
{
    public IEnumerator<JsonTree?> GetEnumerator()
    {
        foreach (var element in Children!) yield return element.IsNull ? null : element;
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class JsonScalar(JsonValueKind kind, string? text) : JsonTree(kind, text)
{
    public static JsonScalar? Create(string? value, JsonNodeOptions? options)
        => value == null ? null : new(JsonValueKind.String, value);
    public static JsonScalar Create(bool value, JsonNodeOptions? options)
        => new(value ? JsonValueKind.True : JsonValueKind.False, value ? "true" : "false");
    public static JsonScalar Create(int value, JsonNodeOptions? options)
        => new(JsonValueKind.Number, value.ToString(CultureInfo.InvariantCulture));
    public bool TryGetValue<T>(out T value)
    {
        if (typeof(T) == typeof(string) && Kind == JsonValueKind.String) { value = (T)(object)Text!; return true; }
        if (typeof(T) == typeof(bool) && Kind is JsonValueKind.True or JsonValueKind.False) { value = (T)(object)Boolean(); return true; }
        if (typeof(T) == typeof(int) && Kind == JsonValueKind.Number && int.TryParse(Text, out int i)) { value = (T)(object)i; return true; }
        value = default!;
        return false;
    }
}

internal sealed class TreeDocument(JsonTree tree) : IDisposable
{
    public TreeElement RootElement { get; } = new(tree);
    public static TreeDocument Parse(ReadOnlyMemory<byte> source, JsonDocumentOptions options) => new(new JsonInput(JsonInput.Utf8(source.Span), options).Read());
    public static TreeDocument Parse(Stream source, JsonDocumentOptions options) => new(new JsonInput(Files.ReadTextFrom(source), options).Read());
    public static TreeDocument Parse(string source, JsonDocumentOptions options) => new(new JsonInput(source, options).Read());
    public void Dispose()
    {
        var root = RootElement.Node;
        root.DocumentDisposed = true;
        root.Children?.Clear();
    }
}

internal readonly partial struct TreeElement(JsonTree node)
{
    internal readonly JsonTree Node = node;
    public JsonValueKind ValueKind => Node == null ? JsonValueKind.Undefined : Node.Kind;
    public int GetArrayLength() { Node.Expect(JsonValueKind.Array); return Node.Count; }
    public TreeElement this[int index] => new(Node.At(index));
    public string? GetString() => Node.String();
    public string GetRawText() => Node.Source != null ? Node.Source.Substring(Node.Start, Node.Length) : throw new InvalidOperationException();
    public override string ToString() => ValueKind switch
    {
        JsonValueKind.True => "True",
        JsonValueKind.False => "False",
        JsonValueKind.String => Node.Text!,
        JsonValueKind.Null => "",
        _ => GetRawText()
    };
    public int GetInt32() => Node.Integer();
    public byte GetByte() => Node.Byte();
    public bool GetBoolean() => Node.Boolean();
    public float GetSingle() => Node.Single();
    public double GetDouble() => Node.Double();
    public bool TryGetSingle(out float value) => float.TryParse(Node.Text.AsSpan(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    public bool TryGetProperty(string name, out TreeElement element)
    {
        var value = Node.Find(name);
        element = value == null ? default : new TreeElement(value);
        return value != null;
    }
    public TreeElement GetProperty(string name) => TryGetProperty(name, out var element) ? element : throw new KeyNotFoundException();
    public TreeItems EnumerateArray() { Node.Expect(JsonValueKind.Array); return new(Node); }
    public TreeProperties EnumerateObject() { Node.Expect(JsonValueKind.Object); return new(Node); }
}
internal readonly struct TreeProperty(JsonTree node)
{
    public string Name => node.Name!;
    public TreeElement Value => new(node);
}
internal struct TreeItems(JsonTree node) : IEnumerable<TreeElement>, IEnumerator<TreeElement>
{
    private int index = -1;
    public readonly TreeElement Current => new(node.At(index));
    readonly object IEnumerator.Current => Current;
    public bool MoveNext() => ++index < node.Count;
    public void Dispose() => index = node.Count;
    public void Reset() => index = -1;
    public readonly TreeItems GetEnumerator() => new(node);
    readonly IEnumerator<TreeElement> IEnumerable<TreeElement>.GetEnumerator() => GetEnumerator();
    readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
internal struct TreeProperties(JsonTree node) : IEnumerable<TreeProperty>, IEnumerator<TreeProperty>
{
    private int index = -1;
    public readonly TreeProperty Current => new(node.At(index));
    readonly object IEnumerator.Current => Current;
    public bool MoveNext() => ++index < node.Count;
    public void Dispose() => index = node.Count;
    public void Reset() => index = -1;
    public readonly TreeProperties GetEnumerator() => new(node);
    readonly IEnumerator<TreeProperty> IEnumerable<TreeProperty>.GetEnumerator() => GetEnumerator();
    readonly IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
