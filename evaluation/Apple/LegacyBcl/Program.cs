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

    private static void LogFailure(Exception error)
    {
        logFile = null;
        failures.Add("Documents log");
        Console.WriteLine("FAIL Documents log " + error.GetType().Name);
    }

    private static void OpenLog(string? resultsFolder)
    {
        if (resultsFolder == null && !OperatingSystem.IsIOS()) return;
        try
        {
            string folder = resultsFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            Check(Path.IsPathFullyQualified(folder), "documents path");
            string path = Path.Combine(folder, "LegacyBcl.log");
            if (File.Exists(path))
            {
                string[] previous = File.ReadAllLines(path);
                if (previous.Length > 0)
                {
                    File.Copy(path, Path.Combine(folder, "LegacyBcl.previous.log"), overwrite: true);
                    Console.WriteLine("Previous run ended at " + previous[^1]);
                }
            }
            File.WriteAllText(path, string.Empty);
            logFile = path;
        }
        catch (Exception error) { LogFailure(error); }
    }

    private static void Report(string line)
    {
        Console.WriteLine(line);
        if (logFile == null) return;
        try { File.AppendAllText(logFile, line + "\n"); }
        catch (Exception error) { LogFailure(error); }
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
        OperatingSystem os = Environment.OSVersion;
        Version version = os.Version;
        Console.WriteLine($"OS {os.Platform} {version}");
        Check(os.Platform == PlatformID.Unix && version.Major > 0 && version.Minor >= 0 && version.Build >= 0,
            "product version");
        if (OperatingSystem.IsIOS())
            Check(OperatingSystem.IsIOSVersionAtLeast(version.Major, version.Minor, version.Build) &&
                !OperatingSystem.IsIOSVersionAtLeast(version.Major + 1), "iOS version comparison");
        if (OperatingSystem.IsMacOS())
            Check(OperatingSystem.IsMacOSVersionAtLeast(version.Major, version.Minor, version.Build) &&
                !OperatingSystem.IsMacOSVersionAtLeast(version.Major + 1), "macOS version comparison");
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

#if LEGACY_CRYPTO_EXTENDED
    private static void AesCbc()
    {
        // NIST SP 800-38A, F.2.1, first AES-128 block.
        using Aes aes = Aes.Create();
        aes.Key = Convert.FromHexString("2B7E151628AED2A6ABF7158809CF4F3C");
        byte[] iv = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        byte[] plain = Convert.FromHexString("6BC1BEE22E409F96E93D7E117393172A");
        byte[] encrypted = aes.EncryptCbc(plain, iv, PaddingMode.None);
        Check(Convert.ToHexString(encrypted) == "7649ABAC8119B246CEE98E9B12E9197D", "AES-CBC vector");
        Check(aes.DecryptCbc(encrypted, iv, PaddingMode.None).AsSpan().SequenceEqual(plain), "AES-CBC roundtrip");
        byte[] empty = aes.EncryptCbc(Array.Empty<byte>(), iv);
        Check(empty.Length == 16 && aes.DecryptCbc(empty, iv).Length == 0, "AES-CBC PKCS7 padding");
    }
#endif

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
#if LEGACY_SUITE
        return RunSuite();
#else
        return SelfTests(null);
#endif
    }

    private static string Summary() =>
        $"{RuntimeInformation.RuntimeIdentifier}   OK {passed}   FAIL {failures.Count}   SKIP {skipped}";

    private static int SelfTests(string? resultsFolder)
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        OpenLog(resultsFolder);
        Report($"WindAOT Legacy BCL   {rid}   {IntPtr.Size * 8} bit");
        Run("Numbers and GUID", Numbers);
        Run("Secure random bytes", RandomBytes);
#if LEGACY_CRYPTO
        Run("SHA-256", DigestChecks);
        Run("HMAC-SHA-256", HmacChecks);
#if LEGACY_CRYPTO_EXTENDED
        Run("PBKDF2-SHA-256", Pbkdf2Checks);
        Run("AES-CBC", AesCbc);
#endif
#endif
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
#if LEGACY_CRYPTO
        Skip("X509 and TLS", "no certificate PAL");
#else
        Skip("Other crypto, X509 and TLS", "no Apple crypto PAL");
#endif
        if (failures.Count != 0) Report("Failed groups " + string.Join(", ", failures));
        string summary = Summary();
        if (logFile != null)
        {
            try
            {
                File.AppendAllText(logFile, summary + "\n");
                string[] lines = File.ReadAllLines(logFile);
                Check(lines.Length > 1 && lines[^1] == summary &&
                    lines.Count(s => s.StartsWith("OK ", StringComparison.Ordinal)) == passed &&
                    lines.Count(s => s.StartsWith("SKIP ", StringComparison.Ordinal)) == skipped, "log contents");
            }
            catch (Exception error) { LogFailure(error); }
        }
        Console.WriteLine(Summary());
        return failures.Count == 0 ? 0 : 1;
    }
}
