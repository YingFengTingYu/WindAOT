using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

const string sequence = "[3,1,2,1]";
const string mapping = """{"b":2,"a":1}""";
RoundTrip<int[]>(sequence);
RoundTrip<List<int>>(sequence);
RoundTrip<IList<int>>(sequence);
RoundTrip<ICollection<int>>(sequence);
RoundTrip<IReadOnlyList<int>>(sequence);
RoundTrip<IReadOnlyCollection<int>>(sequence);
RoundTrip<IEnumerable<int>>(sequence);
RoundTrip<ISet<int>>(sequence);
RoundTrip<IReadOnlySet<int>>(sequence);
RoundTrip<HashSet<int>>(sequence);
RoundTrip<SortedSet<int>>(sequence);
RoundTrip<Stack<int>>(sequence);
RoundTrip<Queue<int>>(sequence);
RoundTrip<LinkedList<int>>(sequence);
RoundTrip<Collection<int>>(sequence);
RoundTrip<Memory<int>>(sequence);
RoundTrip<ReadOnlyMemory<int>>(sequence);
RoundTrip<Memory<byte>>("\"AQMG\"");
RoundTrip<ReadOnlyMemory<byte>>("\"AQMG\"");
RoundTrip<Dictionary<string, int>>(mapping);
RoundTrip<IDictionary<string, int>>(mapping);
RoundTrip<IReadOnlyDictionary<string, int>>(mapping);
RoundTrip<SortedDictionary<string, int>>(mapping);
RoundTrip<SortedList<string, int>>(mapping);
RoundTrip<ConcurrentStack<int>>(sequence);
RoundTrip<ConcurrentQueue<int>>(sequence);
RoundTrip<ConcurrentDictionary<int, int>>("""{"7":42}""");
RoundTrip<Dictionary<string, List<Item?>>>("""{"x":[{"Value":7},null]}""");
RoundTrip<KeyValuePair<string, int>>("""{"Key":"a","Value":7}""");
RoundTrip<Tuple<int, string>>("""{"Item1":1,"Item2":"a"}""");
RoundTrip<Derived>("""{"Count":1,"Name":"a"}""");
RoundTrip<Included>("""{"Data":{"Value":1}}""");
RoundTrip<Marked>("""{"Value":17}""");
RoundTrip<MarkedValue>("""{"Value":18}""");
RoundTrip<Extended>("""{"X":1,"Other":4}""");
RoundTrip<Many>("""{"A":1,"B":2,"C":3,"D":4,"E":5}""");
RoundTrip<Matrix>("""{"Values":[[1,2],null]}""");

// This type never occurs as a generic argument to JsonSerializer.
Console.WriteLine(JsonSerializer.Serialize(new RuntimeOnly(5), typeof(RuntimeOnly)));
Console.WriteLine(((RuntimeOnly)JsonSerializer.Deserialize("""{"Number":1}""", typeof(RuntimeOnly))!).Number);

static void RoundTrip<T>(string text) =>
    Console.WriteLine(JsonSerializer.Serialize(JsonSerializer.Deserialize<T>(text)!));

sealed record Item(int Value);
sealed record RuntimeOnly(int Number);
class Base { public string? Name { get; set; } }
sealed class Derived : Base { public int Count { get; set; } }
sealed class Included { [JsonInclude] public Item? Data = null; }
sealed class Marked
{
    public Marked() => Value = -1;
    [JsonConstructor] public Marked(int value) => Value = value;
    public int Value { get; }
}
readonly struct MarkedValue
{
    [JsonConstructor] public MarkedValue(int value) => Value = value;
    public int Value { get; }
}
sealed class Extended
{
    public int X { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }
}
sealed record Many(int A, int B, int C, int D, int E);
sealed record Matrix(int[]?[] Values);
