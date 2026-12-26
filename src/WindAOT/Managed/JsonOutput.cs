using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WindAOT.Managed;

internal enum JsonDefaultKind { Null, Zero, Struct }

// One buffer per call. The compiler binds each Write<T> to a typed writer.
// Only an object slot needs a switch on the runtime type.
internal sealed partial class JsonOutput(int flags) : JsonText
{
    private int depth;
    private bool first;
    private readonly bool camelCase = (flags & 1) != 0;
    private readonly bool stringEnums = (flags & 2) != 0;
    private readonly bool indented = (flags & 4) != 0;
    private readonly JsonIgnoreCondition defaultIgnore = (JsonIgnoreCondition)(flags >> 4);

    internal static string Serialize<T>(T value, int flags)
    {
        var output = new JsonOutput(flags);
        if ((flags & 8) != 0 || output.defaultIgnore is not (JsonIgnoreCondition.Never or
            JsonIgnoreCondition.WhenWritingDefault or JsonIgnoreCondition.WhenWritingNull))
            throw new NotSupportedException("Unsupported JSON serialization options.");
        output.Write(value);
        return Encoding.ASCII.GetString(output.buffer.GetBuffer(), 0, checked((int)output.buffer.Length));
    }

    internal void Write<T>(T value) => throw new NotSupportedException("Missing typed JSON writer.");
    internal void Null() => Ascii("null");
    internal void Boolean(bool value) => Ascii(value ? "true" : "false");
    internal void Character(char value) => Quoted(value.ToString());
    internal void String(string? value)
    {
        if (value == null) Null();
        else Quoted(value);
    }
    internal void Int32(int value) => Int64(value);
    internal void UInt32(uint value) => UInt64(value);
    internal void Int64(long value)
    {
        if (value < 0) Put('-');
        UInt64((ulong)(value < 0 ? unchecked(-value) : value));
    }
    internal void UInt64(ulong value) => Digits(value, 0, 21);
    internal bool TryEnumName<T>(T value) where T : struct, Enum
    {
        if (!stringEnums) return false;
        string name = value.ToString();
        // The default string converter writes unnamed values as JSON numbers.
        if (name.Length == 0 || name[0] == '-' || char.IsAsciiDigit(name[0])) return false;
        Quoted(name);
        return true;
    }
    internal void Optional<T>(T? value) where T : struct
    {
        if (value.HasValue) Write(value.GetValueOrDefault());
        else Null();
    }

    private void Indent()
    {
        if (!indented) return;
        Ascii(Environment.NewLine);
        for (int i = 0; i < depth; ++i) Ascii("  ");
    }
    private void Begin(char opening)
    {
        if (depth >= 64) throw new JsonException("JSON nesting is too deep.");
        ++depth;
        Put(opening);
        first = true;
    }
    private void Item()
    {
        if (!first) Put(',');
        Indent();
        first = false;
    }
    private void End(char closing)
    {
        --depth;
        if (!first) Indent();
        Put(closing);
        // A closed container is itself an item of its enclosing container.
        first = false;
    }
    internal void BeginObject(int conflicts = 0)
    {
        if ((conflicts & (camelCase ? 2 : 1)) != 0) throw new InvalidOperationException("Duplicate JSON property names.");
        Begin('{');
    }
    internal void EndObject() => End('}');
    internal void EmptyObject(object? value)
    {
        if (value == null) { Null(); return; }
        BeginObject();
        EndObject();
    }
    internal void Unsupported(object value) =>
        throw new NotSupportedException("Unsupported JSON runtime type " + value.GetType().Name);
    internal bool Omit(int condition, bool isDefault, JsonDefaultKind kind)
    {
        var rule = condition < 0 ? defaultIgnore : (JsonIgnoreCondition)condition;
        if (rule == JsonIgnoreCondition.WhenWritingDefault && kind == JsonDefaultKind.Struct)
            throw new NotSupportedException("Default comparison for a custom JSON value type is unavailable.");
        return isDefault && (rule == JsonIgnoreCondition.WhenWritingDefault ||
            rule == JsonIgnoreCondition.WhenWritingNull && kind == JsonDefaultKind.Null);
    }
    internal void Name(string original, string camel)
    {
        Item();
        Quoted(camelCase ? camel : original);
        Put(':');
        if (indented) Put(' ');
    }
    internal void Vector<T>(T[]? values)
    {
        if (values == null) { Null(); return; }
        Begin('[');
        foreach (T item in values) { Item(); Write(item); }
        End(']');
    }
    internal void Sequence<T>(List<T>? values)
    {
        if (values == null) { Null(); return; }
        Begin('[');
        foreach (T item in values) { Item(); Write(item); }
        End(']');
    }
    internal void ReadOnlyList<T>(IReadOnlyList<T>? values)
    {
        if (values == null) { Null(); return; }
        Begin('[');
        foreach (T item in values) { Item(); Write(item); }
        End(']');
    }
    internal void Map<T>(Dictionary<string, T>? values)
    {
        if (values == null) { Null(); return; }
        BeginObject();
        foreach (var pair in values)
        {
            Name(pair.Key, pair.Key);
            Write(pair.Value);
        }
        EndObject();
    }
    internal void Bytes(byte[]? values)
    {
        if (values == null) { Null(); return; }
        const string digits = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        Put('"');
        for (int i = 0; i < values.Length;)
        {
            int count = values.Length - i;
            int block = values[i++] << 16;
            if (count > 1) block |= values[i++] << 8;
            if (count > 2) block |= values[i++];
            Put(digits[block >> 18]);
            Put(digits[(block >> 12) & 63]);
            Put(count > 1 ? digits[(block >> 6) & 63] : '=');
            Put(count > 2 ? digits[block & 63] : '=');
        }
        Put('"');
    }
}
