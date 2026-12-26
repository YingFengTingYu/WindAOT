using System.Text.Json;
using System.Text.Json.Serialization;

internal static class JsonDates
{
    internal static void Check()
    {
        var instant = new DateTimeOffset(2024, 2, 29, 23, 59, 58, 123, 456, TimeSpan.Zero).AddTicks(7);
        var sample = new ResidencySample("phase+2", instant, 0.0625, 14, 12, 15, 3,
            new[] { "Page1", "Page2" }, new List<string> { "Page2", "雪" },
            5_000_000_000, -524288, 0, "Normal", ulong.MaxValue, null, 2048, 0, 4, 1);
        Console.WriteLine(JsonSerializer.Serialize(sample));
        Console.WriteLine(JsonSerializer.Serialize(sample with
        {
            Utc = instant.ToOffset(TimeSpan.FromMinutes(345)), ResidentAtlasBytesDelta = null,
            AtlasPages = Array.Empty<string>(), ResidentAtlasPages = Array.AsReadOnly(new[] { "a", "b" })
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Console.WriteLine(JsonSerializer.Serialize<IReadOnlyList<string>?>(null));
        Console.WriteLine(JsonSerializer.Serialize<IReadOnlyList<int?>>(new List<int?> { null, -2, 0 }));
        Console.WriteLine(JsonSerializer.Serialize<IReadOnlyList<byte>>(new byte[] { 0, 1, 255 }));
        Console.WriteLine(JsonSerializer.Serialize<IReadOnlyList<IReadOnlyList<string>>>(
            new IReadOnlyList<string>[] { new[] { "nested" }, Array.Empty<string>() }));

        var east = TimeSpan.FromHours(14);
        var west = TimeSpan.FromHours(-14);
        DateTimeOffset?[] values =
        [
            null, DateTimeOffset.MinValue, DateTimeOffset.MaxValue, DateTimeOffset.UnixEpoch,
            new DateTimeOffset(0, west), new DateTimeOffset(DateTimeOffset.MaxValue.Ticks, east),
            DateTimeOffset.MinValue.ToOffset(east), DateTimeOffset.MaxValue.ToOffset(west),
            new DateTimeOffset(2000, 2, 29, 0, 0, 0, TimeSpan.FromMinutes(-1)).AddTicks(1),
            new DateTimeOffset(1900, 3, 1, 1, 2, 3, 120, TimeSpan.FromMinutes(-210)),
            new DateTimeOffset(2100, 12, 31, 23, 59, 59, 0, 10, TimeSpan.FromMinutes(1)),
            instant, instant.ToOffset(TimeSpan.FromMinutes(-330))
        ];
        Console.WriteLine(JsonSerializer.Serialize<IReadOnlyList<DateTimeOffset?>>(values));
        Console.WriteLine(JsonSerializer.Serialize(new object?[] { instant, values[0], values[1] }));
        Console.WriteLine(JsonSerializer.Serialize(new { Stamp = values[6]!.Value, Zero = values[1] },
            new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault }));
        string current = JsonSerializer.Serialize(DateTimeOffset.UtcNow);
        Console.WriteLine(current.Length >= 27 && current.EndsWith("+00:00\"", StringComparison.Ordinal));

        try { _ = new DateTimeOffset(0, TimeSpan.FromMinutes(1)); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("before year 1"); }
        try { _ = new DateTimeOffset(DateTimeOffset.MaxValue.Ticks, TimeSpan.FromMinutes(-1)); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("after year 9999"); }
        try { _ = new DateTimeOffset(instant.Ticks, TimeSpan.FromMinutes(841)); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("offset too large"); }
        try { _ = new DateTimeOffset(instant.Ticks, TimeSpan.FromTicks(1)); }
        catch (ArgumentException) { Console.WriteLine("offset precision"); }
        try { _ = new DateTimeOffset(1900, 2, 29, 0, 0, 0, TimeSpan.Zero); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("not a leap year"); }
        try { _ = new DateTimeOffset(2024, 2, 29, 0, 0, 0, 1000, TimeSpan.Zero); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("invalid millisecond"); }
        try { _ = new DateTimeOffset(2000, 1, 1, 0, 0, 0, 0, -1, TimeSpan.Zero); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("invalid microsecond"); }
    }

    private sealed record ResidencySample(string Stage, DateTimeOffset Utc, double ElapsedSeconds, int SpriteLeases,
        int WindImageEntries, int WindImageLeases, int WindAtlasLeases, IReadOnlyList<string> AtlasPages,
        IReadOnlyList<string> ResidentAtlasPages, long ResidentAtlasBytes, long? ResidentAtlasBytesDelta,
        int PreloadLeases, string MemoryPressure, ulong? DxgiLocalBytes, ulong? DxgiNonLocalBytes,
        long CpuOwnedSpriteBytes, long CpuCachedAtlasBytes,
        int RetiredSpriteLeasesSincePreviousSample, int RetiredAtlasPagesSincePreviousSample);
}
