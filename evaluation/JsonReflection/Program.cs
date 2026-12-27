using System.Text.Json;
using System.Text.Json.Serialization;

var numbers = JsonSerializer.Deserialize<int[]>("[3,4,5]"u8)!;
Console.WriteLine(numbers[1]);
var simple = new { Value = "q" };
Console.WriteLine(JsonSerializer.Serialize(simple));
var nested = new { Alpha = 9, Title = "demo", Items = numbers, Name = simple, Extra = (string?)null };
Console.WriteLine(JsonSerializer.Serialize(nested));
var item = new Record("sample", 42);
Console.WriteLine(JsonSerializer.Serialize(item));
Console.WriteLine(JsonSerializer.Deserialize<Record>("{\"name\":\"two\",\"Count\":3}"));
Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, Record> { ["demo"] = item }));
Console.WriteLine(JsonSerializer.Serialize<object>(new object[] { simple, new List<int?> { null, -10 }, Flag.Ok }));
Console.WriteLine(JsonSerializer.Serialize(new[] { Access.None, Access.ReadWrite, (Access)7, (Access)(-1) },
    Names.Default.AccessArray));
Console.WriteLine(JsonSerializer.Serialize((Plain)7, Names.Default.Plain));
Console.WriteLine((HighBit.Sign | HighBit.Low).ToString());

internal sealed record Record([property: JsonPropertyName("name")] string Name, int Count);
internal enum Flag { Ok = 11 }
[Flags] internal enum Access : sbyte { None = 0, Read = 1, Write = 2, ReadWrite = 3, Execute = 4 }
internal enum Plain : sbyte { ReadWrite = 3, Execute = 4 }
[Flags] internal enum HighBit { Low = 1, Sign = int.MinValue }

[JsonSerializable(typeof(Access[]))]
[JsonSerializable(typeof(Plain))]
[JsonSourceGenerationOptions(UseStringEnumConverter = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
internal sealed partial class Names : JsonSerializerContext;
