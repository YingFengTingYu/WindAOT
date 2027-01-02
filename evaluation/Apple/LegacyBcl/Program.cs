using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

// Keep independent results and a restart breadcrumb in the app container.
internal static partial class Program
{
    private static int passed, skipped;
    private static readonly List<string> failures = new();
    private static string? logFile;

    private static void OpenLog()
    {
        if (!OperatingSystem.IsIOS()) return;
        try
        {
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            Check(Path.IsPathFullyQualified(folder), "documents path");
            string path = Path.Combine(folder, "LegacyBcl.log");
            if (File.Exists(path))
            {
                string[] previous = File.ReadAllLines(path);
                if (previous.Length > 0)
                    Console.WriteLine("Previous run ended at " + previous[^1]);
            }
            File.WriteAllText(path, string.Empty);
            logFile = path;
        }
        catch (Exception error) { Console.WriteLine("Log unavailable " + error.GetType().Name); }
    }

    private static void Report(string line)
    {
        Console.WriteLine(line);
        if (logFile == null) return;
        try { File.AppendAllText(logFile, line + "\n"); }
        catch (Exception error)
        {
            logFile = null;
            Console.WriteLine("Log interrupted " + error.GetType().Name);
        }
    }

    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }

    private static void Unsupported(Action action, string operation)
    {
        try { action(); }
        catch (PlatformNotSupportedException) { return; }
        throw new InvalidOperationException(operation + " should be unavailable");
    }

    private static void Run(string name, Action test, Func<bool>? available = null)
    {
        Report("RUN " + name);
        try
        {
            if (available != null && !available())
            {
                Skip(name, "unavailable");
                return;
            }
            test();
            ++passed;
            Report("OK " + name);
        }
        catch (Exception error)
        {
            failures.Add(name);
            Report($"FAIL {name} {error.GetType().Name} {error.Message}");
        }
    }

    private static void Skip(string name, string reason)
    {
        ++skipped;
        Report($"SKIP {name} ({reason})");
    }

    private static void Numbers()
    {
        Check(BitConverter.IsLittleEndian && IntPtr.Size == NFloat.Size, "Darwin data model");
        byte[] bytes = Convert.FromHexString("0102FEFF");
        Check(BitConverter.ToUInt32(bytes) == 0xfffe0201, "little endian");
        var value = new UInt128(0x12345678, 0x87654321);
        Check(UInt128.Parse(value.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) == value,
            "UInt128 conversion");
        Check(Guid.NewGuid() != Guid.Empty, "GUID");
    }

    private static void Time()
    {
        DateTime now = DateTime.UtcNow;
        Check(now.Kind == DateTimeKind.Utc && now > DateTime.UnixEpoch, "wall clock");
        Check(DateTime.ParseExact(now.ToString("O", CultureInfo.InvariantCulture), "O",
            CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) == now, "invariant timestamp");
        long start = Stopwatch.GetTimestamp();
        Thread.Sleep(20);
        Check(Stopwatch.GetElapsedTime(start).Ticks > 0, "monotonic clock");
    }

    private static void RandomBytes()
    {
        RandomNumberGenerator.Fill(Span<byte>.Empty);
        Span<byte> buffer = stackalloc byte[34];
        buffer.Fill(0x5a);
        RandomNumberGenerator.Fill(buffer[1..^1]);
        Check(buffer[0] == 0x5a && buffer[^1] == 0x5a && buffer[1..^1].ContainsAnyExcept((byte)0x5a),
            "random fill bounds");
        Check(!RandomNumberGenerator.GetBytes(32).AsSpan().SequenceEqual(buffer[1..^1]), "independent samples");
        Check(RandomNumberGenerator.GetInt32(-123, 456) is >= -123 and < 456, "random integer bounds");
    }

    private static void Collections()
    {
        string[] words = ["apple", "BCL", "apple", "风"];
        var counts = words.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        Check(counts.Count == 3 && counts["apple"] == 2 && counts["风"] == 1, "LINQ");
        using var doc = JsonDocument.Parse("""{"value":[42,"风",true]}""");
        var array = doc.RootElement.GetProperty("value");
        Check(array[0].GetInt32() == 42 && array[1].GetString() == "风" && array[2].GetBoolean(), "JSON");
    }

    private static void Compression()
    {
        byte[] bytes = new byte[16385];
        for (int i = 0; i < bytes.Length; ++i) bytes[i] = unchecked((byte)(i * 31 + 7));
        using var data = new MemoryStream();
        using (var zip = new GZipStream(data, CompressionLevel.Fastest, true)) zip.Write(bytes);
        data.Position = 0;
        using var unzip = new GZipStream(data, CompressionMode.Decompress);
        byte[] result = new byte[bytes.Length];
        unzip.ReadExactly(result);
        Check(unzip.ReadByte() == -1 && result.AsSpan().SequenceEqual(bytes), "GZip stream");
    }

    private static void AsyncFiles()
    {
        string root = Directory.CreateTempSubdirectory("wind-legacy-").FullName;
        try
        {
            string path = Path.Combine(root, "probe.dat");
            byte[] source = [1, 2, 0, 255];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            File.WriteAllBytesAsync(path, source, timeout.Token).GetAwaiter().GetResult();
            string moved = path + ".done";
            File.Move(path, moved);
            Check(!File.Exists(path) && Directory.EnumerateFiles(root).Single() == moved, "move and list");
            var read = File.ReadAllBytesAsync(moved, timeout.Token).GetAwaiter().GetResult();
            Check(read.AsSpan().SequenceEqual(source), "async readback");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static int Main()
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        OpenLog();
        Report($"WindAOT Legacy BCL   {rid}   {IntPtr.Size * 8} bit");
        Run("Numbers and GUID", Numbers);
        Run("Secure random bytes", RandomBytes);
        Run("Time and invariant dates", Time);
        Run("Collections, LINQ, JSON", Collections);
        Run("GZip", Compression);
        Run("Process", Processes);
        Run("Reflection", Reflection);
        Run("File content and errors", FileContents);
        Run("File copy and overwrite", CopyFiles);
        Run("Async files", AsyncFiles);
        Run("Threads and events", Synchronization);
        Run("Memory maps", Mappings);
#if LEGACY_NETWORK
        Network();
#else
        Skip("Network", "no socket PAL in this build");
#endif
        Skip("Culture data", "invariant mode");
        Skip("Other crypto, X509 and TLS", "no Apple crypto PAL");
        if (failures.Count != 0) Report("Failed groups: " + string.Join(", ", failures));
        Report($"{rid}   OK {passed}   FAIL {failures.Count}   SKIP {skipped}");
        return failures.Count == 0 ? 0 : 1;
    }
}
