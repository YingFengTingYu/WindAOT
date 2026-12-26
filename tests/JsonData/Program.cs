using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

var data = Encoding.UTF8.GetBytes("""{"id":7,"sprites":[{"name":"X\n\u0041","x":3.5},{"name":"B","x":0,"opacity":0.25}],"mode":"Fast","config":{"flag":true,"metrics":{"abc":39}},"labels":["a","b"]}""");
var model = JsonSerializer.Deserialize(data, Context.Default.Scene)!;
Console.WriteLine(model.Id);
Console.WriteLine(model.Sprites[0].Name);
Console.WriteLine(model.Sprites[0].Opacity);
Console.WriteLine(model.Sprites[1].Opacity);
Console.WriteLine(model.Mode == Mode.Fast);
Console.WriteLine(model.Config.Flag == true);
Console.WriteLine(model.Config.Metrics["abc"]);
Console.WriteLine(model.Labels[1]);
JsonComparison.Check();
using var doc = JsonDocument.Parse(data);
var root = doc.RootElement;
foreach (var field in root.EnumerateObject()) Console.WriteLine(field.Name);
Console.WriteLine(root.GetProperty("id").GetInt32());
Console.WriteLine(root.GetProperty("sprites").EnumerateArray().Count());
Console.WriteLine(root.GetProperty("sprites").GetRawText());
var copied = JsonSerializer.Deserialize<int[]>("[0, -1, 42]"u8, (JsonSerializerOptions?)null)!;
Console.WriteLine(copied[1] + copied[2]);
var values = JsonNode.Parse(data)!;
Console.WriteLine(values["config"]!["flag"] is JsonValue value && value.TryGetValue<bool>(out var ok) && ok);
try { JsonSerializer.Deserialize("""{"abc":1}""", Context.Default.Config); }
catch (JsonException) { Console.WriteLine("rejected"); }
try { JsonDocument.Parse("[1,]"); }
catch (JsonException) { Console.WriteLine("invalid"); }

static void Save(JsonNode values, JsonWriterOptions options = default)
{
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream, options))
    {
        values.WriteTo(writer);
        writer.Flush();
    }
    byte[] result = stream.ToArray();
    uint checksum = 0;
    foreach (byte next in result) checksum = unchecked(checksum * 31 + next);
    Console.WriteLine(result.Length);
    Console.WriteLine(checksum);
    Console.WriteLine(Encoding.UTF8.GetString(result));
}
try { _ = new JsonWriterOptions { IndentSize = 128 }; }
catch (ArgumentOutOfRangeException) { Console.WriteLine("bad indent size"); }
try { _ = new JsonWriterOptions { IndentCharacter = '|' }; }
catch (ArgumentOutOfRangeException) { Console.WriteLine("bad indent character"); }
var settings = JsonNode.Parse("""{"first":[null,1.25e2,{},{"key":"\u2603"}],"second":2}"""u8)!;
settings["second"] = JsonValue.Create(int.MinValue);
settings["开关"] = JsonValue.Create(true);
settings["off"] = JsonValue.Create(false);
settings["null"] = JsonValue.Create((string?)null);
settings["quote\"&\\"] = JsonValue.Create("中文😃\t\n\r\b\f\\'\"+<>%/\0\u007f\uD800");
var ascii = new char[128];
for (int i = 0; i < ascii.Length; ++i) ascii[i] = (char)i;
settings["ascii"] = JsonValue.Create(new string(ascii));
Save(settings);
var other = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
other["key"] = settings["second"] is JsonValue number && number.TryGetValue<int>(out int count) ? JsonValue.Create(count) : null;
other["KEY"] = JsonValue.Create(39);
other["name"] = JsonValue.Create("雪");
Save(other, new JsonWriterOptions { Indented = true, IndentCharacter = '\t', IndentSize = 1 });
var child = other["key"];
// A failed assignment can mutate a .NET JsonObject before it throws.
// Do not reuse that object for the subsequent serialization check.
var invalid = new JsonObject();
try { invalid["duplicate"] = child; }
catch (InvalidOperationException) { Console.WriteLine("duplicate parent"); }
other["key"] = null;
settings["moved"] = child;
var cyclic = new JsonObject();
try { cyclic["cycle"] = cyclic; }
catch (InvalidOperationException) { Console.WriteLine("cycle"); }
using (var target = new MemoryStream())
{
    using (var writer = new Utf8JsonWriter(target)) settings.WriteTo(writer);
    var saved = JsonNode.Parse(target.ToArray())!;
    Console.WriteLine(saved["moved"] is JsonValue moved && moved.TryGetValue<int>(out var v) ? v : -1);
}

JsonWriting.Check();
JsonContextWriting.Check(model);
JsonDates.Check();

internal sealed record Scene(int Id, Sprite[] Sprites, Mode Mode, Config Config, List<string> Labels);
internal readonly record struct Sprite(string Name, float X, float Opacity = 1);
internal enum Mode { None, Fast }
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed class Config
{
    public bool? Flag { get; set; }
    public Dictionary<string, int> Metrics { get; set; } = new();
}
[JsonSerializable(typeof(Scene))]
[JsonSerializable(typeof(Config))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
internal sealed partial class Context : JsonSerializerContext;
