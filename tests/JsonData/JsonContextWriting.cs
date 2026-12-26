using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

internal static class JsonContextWriting
{
    internal static void Check(Scene scene)
    {
        var settings = new Settings
        {
            Entries = new(StringComparer.Ordinal)
            {
                ["K+1"] = new Entry { Label = "雪", Ratio = 0.125f },
                ["*"] = new Entry { Label = null, Ratio = 0.95f }
            }
        };
        string json = JsonSerializer.Serialize(settings, Pretty.Default.Settings);
        Console.WriteLine(json);
        Console.WriteLine(JsonSerializer.Deserialize(json, Pretty.Default.Settings)!.Entries["*"].Ratio);
        Console.WriteLine(JsonSerializer.Serialize(scene, Context.Default.Scene));
        Console.WriteLine(JsonSerializer.Serialize(scene, new Context().Scene));
        var custom = new Context(new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(JsonSerializer.Serialize(scene, custom.Scene));
        Console.WriteLine(JsonSerializer.Serialize((Mode)17, Context.Default.Mode));
        Console.WriteLine(JsonSerializer.Serialize(new[] { Access.None, Access.Read | Access.Write,
            Access.Read | Access.Write | Access.Execute, (Access)(-1) }, Named.Default.AccessArray));
        var timing = new Timing(null, null, 0, -0.0, null);
        Console.WriteLine(JsonSerializer.Serialize(timing, Sparse.Default.Timing));
        Console.WriteLine(JsonSerializer.Serialize(new Timing([1, 2], 0, 4, 0.125, false), Sparse.Default.Timing));
        Console.WriteLine(JsonSerializer.Serialize(timing));
        var omit = new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Zero = 0L, Sign = -0.0f, Empty = "", Missing = (int?)null, Present = (int?)0,
            Mode.None, Items = new string?[] { null, "last" }, Count = 3, Off = false
        }, omit));
        Console.WriteLine(JsonSerializer.Serialize(new Counted(), omit));
        try { JsonSerializer.Serialize(scene, (JsonTypeInfo<Scene>)null!); }
        catch (ArgumentNullException) { Console.WriteLine("missing metadata"); }
    }
}

internal sealed class Settings
{
    public int Version { get; set; } = 1;
    public Dictionary<string, Entry> Entries { get; set; } = new();
}

internal sealed class Entry
{
    public string? Label { get; set; }
    public float Ratio { get; set; }
}

[JsonSerializable(typeof(Settings))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal sealed partial class Pretty : JsonSerializerContext;

[Flags]
internal enum Access : sbyte { None = 0, Read = 1, Write = 2, ReadWrite = 3, Execute = 4 }

[JsonSerializable(typeof(Access[]))]
[JsonSourceGenerationOptions(UseStringEnumConverter = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
internal sealed partial class Named : JsonSerializerContext;

internal sealed record Timing(int[]? Frames, int? Limit,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Start,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Delay,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? Enabled)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Note { get; init; }
}

[JsonSerializable(typeof(Timing))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
internal sealed partial class Sparse : JsonSerializerContext;

internal sealed class Counted
{
    private int count;
    public int Number => ++count;
    public int Calls => count;
}
