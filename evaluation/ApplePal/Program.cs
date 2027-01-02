using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

internal static partial class Program
{
    private static void Check(bool condition, string operation)
    {
        if (!condition) throw new InvalidOperationException(operation);
    }

    private static void Unicode()
    {
        const string accent = "e\u0301";
        Check(!accent.IsNormalized() && accent.Normalize() == "é", "NFC");
        Check("é".Normalize(NormalizationForm.FormD) == accent, "NFD");
        Check("Ａ".Normalize(NormalizationForm.FormKC) == "A", "NFKC");
        Check("\u1100\u1161".Normalize() == "가", "Hangul composition");
        Check(new string('é', 1024).Normalize(NormalizationForm.FormD).Length == 2048, "NFD expansion");
        Span<char> output = stackalloc char[1];
        Check(accent.AsSpan().TryNormalize(output, out int written) && written == 1 && output[0] == 'é',
            "span NFC");
        try
        {
            _ = new string('\ud800', 1).Normalize();
            throw new InvalidOperationException("unpaired surrogate accepted");
        }
        catch (ArgumentException) { }
        Console.WriteLine("PASS Unicode normalization");
    }

    [DllImport("libc", EntryPoint = "getpid")]
    private static extern int GetPid();

    private static void Platform()
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        string family = rid.Split('-')[0].Replace("simulator", "");
#pragma warning disable CA1418 // WindAOT also supplies the visionOS platform identifier.
        Check(family is "osx" or "ios" or "maccatalyst" or "tvos" or "watchos" or "visionos" &&
            OperatingSystem.IsMacOS() == (family == "osx") &&
            OperatingSystem.IsMacCatalyst() == (family == "maccatalyst") &&
            OperatingSystem.IsIOS() == (family is "ios" or "maccatalyst") &&
            OperatingSystem.IsTvOS() == (family == "tvos") &&
            OperatingSystem.IsWatchOS() == (family == "watchos") &&
            OperatingSystem.IsOSPlatform("visionos") == (family == "visionos"), "Apple OS / RID");
#pragma warning restore CA1418
        Check(GetPid() == Environment.ProcessId, "libc getpid");
        nint libc = NativeLibrary.Load("libc");
        try
        {
            Check(NativeLibrary.GetExport(libc, "getpid") != 0, "NativeLibrary.GetExport");
            Check(!NativeLibrary.TryGetExport(libc, "MissingApplePalEntryPoint", out _), "missing symbol");
        }
        finally { NativeLibrary.Free(libc); }
        Console.WriteLine($"PASS {rid} {RuntimeInformation.ProcessArchitecture} {Environment.OSVersion} libc");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMarker() => throw new InvalidOperationException("marker");

    public static int Add(int a, int b) => checked(a + b);

    private static void Unsupported(Action action, string operation)
    {
        try { action(); }
        catch (PlatformNotSupportedException) { return; }
        throw new InvalidOperationException(operation + " must be rejected on this platform");
    }

    private static void ConsoleCapabilities()
    {
        if (OperatingSystem.IsMacOS()) return;
        Check(!Console.IsInputRedirected && !Console.IsOutputRedirected && !Console.IsErrorRedirected
            && !Console.KeyAvailable, "Apple mobile console capabilities");
        Unsupported(() => _ = Console.ForegroundColor, "get foreground");
        Unsupported(() => Console.ForegroundColor = ConsoleColor.Green, "set foreground");
        Unsupported(() => _ = Console.BackgroundColor, "get background");
        Unsupported(() => Console.BackgroundColor = ConsoleColor.Black, "set background");
        Unsupported(Console.ResetColor, "reset color");
        Unsupported(Console.Clear, "clear console");
#pragma warning disable CA1416 // Exercise the unsupported Windows-only properties on Apple.
        Unsupported(() => _ = Console.CapsLock, "caps lock");
        Unsupported(() => _ = Console.NumberLock, "number lock");
#pragma warning restore CA1416
        Unsupported(() => _ = Console.ReadKey(), "read key with default intercept");
        Unsupported(() => _ = Console.ReadKey(true), "read intercepted key");
        Console.WriteLine("PASS Apple mobile console capabilities");
    }

    private static void Threads()
    {
        string? previous = Environment.GetEnvironmentVariable("DOTNET_PROCESSOR_COUNT");
        int processors;
        try
        {
            // Set before the first managed read to check startup snapshotting.
            Environment.SetEnvironmentVariable("DOTNET_PROCESSOR_COUNT", "60000");
            processors = Environment.ProcessorCount;
            Check(processors > 0, "processor count");
        }
        finally { Environment.SetEnvironmentVariable("DOTNET_PROCESSOR_COUNT", previous); }
        Check(Environment.ProcessorCount == processors, "stable processor count");

        using var ready = new AutoResetEvent(false);
        using var resume = new AutoResetEvent(false);
        ThreadPriority initial = ThreadPriority.Normal;
        var thread = new Thread(() =>
        {
            initial = Thread.CurrentThread.Priority;
            ready.Set();
            resume.WaitOne(10000);
        });
        thread.Priority = ThreadPriority.BelowNormal;
        Check(thread.Priority == ThreadPriority.BelowNormal, "unstarted priority");
        thread.Start();
        try
        {
            Check(ready.WaitOne(10000) && initial == ThreadPriority.BelowNormal, "starting priority");
            thread.Priority = ThreadPriority.AboveNormal;
            Check(thread.Priority == ThreadPriority.AboveNormal, "live priority");
        }
        finally { resume.Set(); }
        Check(thread.Join(10000), "join after priority change");
        try { _ = thread.Priority; throw new Exception("priority read after join"); }
        catch (ThreadStateException) { }
        try { Thread.CurrentThread.Priority = (ThreadPriority)5; throw new Exception("invalid priority"); }
        catch (ArgumentOutOfRangeException) { }
        Console.WriteLine($"PASS priority processors={processors}");
    }

    private static void Runtime()
    {
        using (var running = new AutoResetEvent(false))
        using (var release = new AutoResetEvent(false))
        {
            Thread? worker = null;
            var task = Task.Run(() =>
            {
                worker = Thread.CurrentThread;
                running.Set();
                Check(release.WaitOne(10000), "worker priority timeout");
                return Thread.CurrentThread.Priority;
            });
            try
            {
                Check(running.WaitOne(10000), "worker start");
                worker!.Priority = ThreadPriority.AboveNormal;
            }
            finally { release.Set(); }
            Check(task.GetAwaiter().GetResult() == ThreadPriority.AboveNormal, "worker priority");
        }

        using var ready = new AutoResetEvent(false);
        using var resume = new AutoResetEvent(false);
        string? result = null;
        var thread = new Thread(() =>
        {
            byte[] payload = RandomNumberGenerator.GetBytes(128);
            string expected = Convert.ToHexString(payload);
            ready.Set();
            if (resume.WaitOne(10000) && Convert.ToHexString(payload) == expected)
                result = "alive";
        });
        thread.Start();
        Check(ready.WaitOne(10000), "thread start");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        resume.Set();
        Check(thread.Join(10000) && result == "alive", "thread stack root across GC");
        MethodInfo method = typeof(Program).GetMethod(nameof(Add))!;
        Check((int)method.Invoke(null, [19, 23])! == 42, "reflection invocation");
        try { ThrowMarker(); throw new Exception("missing exception"); }
        catch (InvalidOperationException error)
        {
            Check(error.Message == "marker" &&
                error.StackTrace?.Contains(nameof(ThrowMarker), StringComparison.Ordinal) == true, "managed stack");
        }
        Console.WriteLine("PASS threads GC reflection exceptions");
    }

    private static void Files()
    {
        string path = Path.Combine(Path.GetTempPath(), $"wind-临时-{Guid.NewGuid():N}");
        try
        {
            const string text = "Apple 文件 🍎";
            File.WriteAllText(path, text, Encoding.UTF8);
            Check(File.ReadAllText(path, Encoding.UTF8) == text, "UTF-8 path and contents");
            DateTime stamp = new DateTime(2023, 3, 19, 12, 34, 10, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, stamp);
            Check(File.GetLastWriteTimeUtc(path) == stamp, "last write time");
            File.SetCreationTimeUtc(path, stamp.AddDays(-2));
            Check(File.GetCreationTimeUtc(path) == stamp.AddDays(-2), "creation time");
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite);
            File.SetCreationTimeUtc(handle, stamp.AddDays(-1));
            Check(File.GetCreationTimeUtc(handle) == stamp.AddDays(-1), "handle creation time");
        }
        finally { File.Delete(path); }
        Check(!File.Exists(path), "unlink");
        Console.WriteLine("PASS files timestamps");
    }

    private static void Cultures()
    {
        CultureInfo de = CultureInfo.GetCultureInfo("de-DE");
        Check(12.5.ToString("F1", de) == "12,5", "decimal separator");
        Check(de.Parent.Name == "de" && de.EnglishName.Contains("German", StringComparison.Ordinal), "locale identity");
        var german = StringComparer.Create(de, ignoreCase: false);
        var swedish = StringComparer.Create(CultureInfo.GetCultureInfo("sv-SE"), ignoreCase: false);
        Check(german.Compare("ä", "z") < 0 && swedish.Compare("ä", "z") > 0, "locale collation");
        Check(german.Equals("ä", "a\u0308") &&
            german.GetHashCode("ä") == german.GetHashCode("a\u0308"), "canonical equivalence");
        Check(de.CompareInfo.Compare("A-B", "AB", CompareOptions.IgnoreSymbols) == 0, "ignore symbols");
        if (!OperatingSystem.IsMacOS())
        {
            try
            {
                _ = de.CompareInfo.Compare("2", "10", CompareOptions.NumericOrdering);
                throw new InvalidOperationException("unsupported hybrid numeric ordering accepted");
            }
            catch (PlatformNotSupportedException) { }
        }
        else
        {
            Check(de.CompareInfo.Compare("2", "10", CompareOptions.NumericOrdering) < 0, "numeric ordering");
        }
        DateTime date = new DateTime(2024, 3, 1, 14, 12, 23, DateTimeKind.Utc);
        Check(date.ToString("MMMM", de) == "März", "localized month");
        foreach (string name in new[] { "zh-CN", "ja-JP" })
        {
            var culture = CultureInfo.GetCultureInfo(name);
            Check(date.ToString("MMMM", culture).Contains('月'), "CJK month");
            string formatted = date.ToString("G", culture);
            Check(DateTime.TryParse(formatted, culture, DateTimeStyles.None, out var parsed) &&
                parsed == date, "CJK date round trip");
        }
        Check(date.ToLocalTime().ToUniversalTime() == date, "UTC round trip");
        Console.WriteLine("PASS German Swedish Chinese Japanese dates collation timezone");
    }

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--watch"] && (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst()))
            {
                Platform();
                Watch();
                return 0;
            }
            Unicode();
            Threads();
            PoolMinimum();
            if (args.Length == 1 && args[0] == "--threads") return 0;
            Platform();
            ConsoleCapabilities();
            Processes();
            Runtime();
            Reflection();
            Synchronization();
            Files();
            FileContents();
            CopyFiles();
            if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsMacCatalyst())
            {
#pragma warning disable CA1416 // The mobile watcher assembly rejects construction.
                Unsupported(() => new FileSystemWatcher(Path.GetTempPath()).Dispose(), "FileSystemWatcher");
#pragma warning restore CA1416
                Console.WriteLine("PASS mobile FileSystemWatcher unavailable");
            }
            Mappings();
            Cultures();
            Eras();
            TimeZones();
            Primitives();
            KeyAgreement();
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
                LoopbackInterface();
            Sockets();
            Transport(args.Contains("--mbedtls"));
            Console.WriteLine("PASS Apple PAL");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
