using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

// Read only notifications explicitly enabled by the diagnostic build. The
// observer runs outside the game. Profiles recorded on exit remain unchanged.
internal sealed class LiveProfile
{
    private const string Prefix = "[WindAOT-live] ";
    private readonly Dictionary<int, int> index = [];
    private readonly Dictionary<string, int> slots = new(StringComparer.Ordinal);
    private readonly int[] counts;
    internal bool Supported => index.Count > 0;

    internal LiveProfile(string manifest, params string[] methods)
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var info = json.RootElement;
        counts = new int[methods.Length];
        if (!info.TryGetProperty("liveProfile", out var live) || !live.GetBoolean()) return;
        int id = 0;
        foreach (var row in info.GetProperty("methods").EnumerateArray())
        {
            string name = row.GetProperty("method").GetString()!;
            for (int slot = 0; slot < methods.Length; slot++)
            {
                if (!name.Contains(methods[slot] + "(", StringComparison.Ordinal)) continue;
                slots[methods[slot]] = slot;
                index.Add(id, slot);
            }
            id++;
        }
        foreach (var method in methods)
            if (!slots.ContainsKey(method)) throw new InvalidDataException("Missing watch method: " + method);
    }

    internal void Enable(ProcessStartInfo start)
    {
        start.Environment["WINDAOT_PROFILE"] = "1";
        start.Environment["WINDAOT_WATCH"] = string.Join(',', index.Keys);
    }

    internal int Count(string name) => Volatile.Read(ref counts[slots[name]]);

    internal async Task<string> ReadAsync(StreamReader stderr)
    {
        var log = new StringBuilder();
        while (await stderr.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(Prefix, StringComparison.Ordinal) &&
                int.TryParse(line.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id) &&
                index.TryGetValue(id, out int slot))
                Interlocked.Increment(ref counts[slot]);
            else
                log.AppendLine(line);
        }
        return log.ToString();
    }
}
