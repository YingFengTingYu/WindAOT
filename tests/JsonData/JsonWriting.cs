using System.Text.Json;
using System.Text.Json.Serialization;

internal static class JsonWriting
{
    internal static void Check()
    {
        double?[] point = [1.25, null, -0.0, 1e-5, double.Epsilon, double.MaxValue];
        List<double?[]> positions = [point, [], [double.MinValue, 1.0 / 3]];
        List<object?[]> rows = [[12, "α+&\"", positions, false, null], []];
        var sample = new
        {
            ID = uint.MaxValue,
            label = "雪😃\t\n\r\b\f\\'\"+<>\u0060%/\0\u007f\uD800",
            axes = new object?[][] { [point, (double?)2.25, (double?)null], [] },
            rows,
            result = new Result(37, -2, "done", null)
        };
        Console.WriteLine(JsonSerializer.Serialize(sample));
        Console.WriteLine(JsonSerializer.Serialize(sample.result));
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
        Console.WriteLine(options.IsReadOnly);
        Console.WriteLine(JsonSerializer.Serialize(new Envelope(sample, new Result(5, 6, "ok", Mode.Fast)), options));
        Console.WriteLine(options.IsReadOnly);
        try { options.WriteIndented = false; }
        catch (InvalidOperationException) { Console.WriteLine("frozen"); }
        var compact = new JsonSerializerOptions(options) { WriteIndented = false };
        Console.WriteLine(!compact.IsReadOnly && !compact.WriteIndented && compact.PropertyNamingPolicy == JsonNamingPolicy.CamelCase &&
            compact.DefaultIgnoreCondition == JsonIgnoreCondition.Never);
        Console.WriteLine(JsonSerializer.Serialize(new Dictionary<string, Result> { ["URL+"] = sample.result }, compact));
        var input = new JsonSerializerOptions();
        Console.WriteLine(JsonSerializer.Deserialize<int>("128", input));
        Console.WriteLine(input.IsReadOnly);
        Console.WriteLine(JsonSerializer.Serialize<Envelope?>(null));
        Console.WriteLine(JsonSerializer.Serialize<object?>(null));
        Console.WriteLine(JsonSerializer.Serialize(new object[] { long.MinValue, ulong.MaxValue, short.MinValue,
            ushort.MaxValue, byte.MaxValue, sbyte.MinValue, '#', Mode.Fast, true, "", new object() }));
        // These types are reached only via object, including a boxed value type.
        Console.WriteLine(JsonSerializer.Serialize<object>(new object[] { new { Extra = "x" }, new Box<int>(2),
            new byte[] { 251, 255, 255, 7 }, new List<int?> { null, 0, 42 }, new[] { -1, 2, 3 },
            new Dictionary<string, bool?> { ["MixedCase"] = true, ["n"] = null } }));
        Console.WriteLine(JsonSerializer.Serialize(new Collisions(), JsonSerializerOptions.Default));
        try { JsonSerializer.Serialize(new Collisions(), compact); }
        catch (InvalidOperationException) { Console.WriteLine("duplicate name"); }
        try { JsonSerializer.Serialize(new Failing()); }
        catch (InvalidOperationException error) { Console.WriteLine(error.Message); }
        try { JsonSerializer.Serialize(new object[] { (nint)42 }); }
        catch (NotSupportedException) { Console.WriteLine("unsupported boxed type"); }
        object[] cycle = new object[1];
        cycle[0] = cycle;
        try { JsonSerializer.Serialize(cycle); }
        catch (JsonException) { Console.WriteLine("too deep"); }
        Numbers();
    }

    private static void Numbers()
    {
        Console.WriteLine(JsonSerializer.Serialize(new float[] { 0, -0.0f, float.Epsilon, float.MaxValue,
            1.23456789f, 0.0001f, 0.00001f, 123456792f, 1e9f }));
        Console.WriteLine(JsonSerializer.Serialize(new double[] { 1e16, 1e17, 1e23, -1e-10, Math.PI,
            Math.BitIncrement(1.0), Math.BitDecrement(1.0), Math.BitDecrement(double.MaxValue) }));
        try { JsonSerializer.Serialize(new object[] { double.NaN }); }
        catch (ArgumentException) { Console.WriteLine("invalid number"); }
        try { JsonSerializer.Serialize(float.NegativeInfinity); }
        catch (ArgumentException) { Console.WriteLine("infinite"); }

        // Cover every finite binary exponent. Hash the complete strings so
        // decimal digits, exponent spelling, separators and signs all matter.
        ulong state = 1;
        var doubles = new double[2047];
        for (int i = 0; i < doubles.Length; ++i)
        {
            state = unchecked(state * 6364136223846793005UL + 1);
            doubles[i] = BitConverter.UInt64BitsToDouble((ulong)i << 52 | (state & 0x800fffffffffffffUL));
        }
        var singles = new float[255];
        for (int i = 0; i < singles.Length; ++i)
            singles[i] = BitConverter.UInt32BitsToSingle((uint)i << 23 | ((uint)i * 1234567 & 0x807fffffU));
        Digest(JsonSerializer.Serialize(doubles));
        Digest(JsonSerializer.Serialize(singles));
    }

    private static void Digest(string text)
    {
        uint sum = 0;
        foreach (char ch in text) sum = unchecked(sum * 31 + ch);
        Console.WriteLine(text.Length);
        Console.WriteLine(sum);
    }

    private readonly record struct Result(uint Seed, int Score, [property: JsonPropertyName("Alias+")] string Name, Mode? Mode);
    private readonly record struct Box<T>(T Value);
    private sealed record Envelope(object Value, Result Result)
    {
        [JsonPropertyOrder(-1)] public int First => Result.Score;
        [JsonIgnore] public int Skipped => throw new Exception();
    }
    private sealed class Collisions
    {
        public int URL => 1;
        public int Url => 2;
    }
    private sealed class Failing
    {
        public int Value => throw new InvalidOperationException("getter failed");
    }
}
