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
internal enum Access : sbyte { None = 0, Read = 1, Write = 2, Execute = 4 }

[JsonSerializable(typeof(Access[]))]
[JsonSourceGenerationOptions(UseStringEnumConverter = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
internal sealed partial class Named : JsonSerializerContext;
