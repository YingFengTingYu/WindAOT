using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("__Internal")] static extern int WindApplePlatform();
    [DllImport("__Internal")] static extern nint WindAppleWord(nint value);
    [DllImport("__Internal")] static extern int WindAppleGC();
    [DllImport("__Internal")] static extern nint WindAppleResource();
    [DllImport("__Internal")] static extern void WindAppleFree(nint value);

    [ThreadStatic] static int local;
    [ThreadStatic] static Box<string>? root;

    sealed class Box<T>(T value)
    {
        public T Value { get; } = value;
        public T Read() => Value;
    }

    static void Require(bool ok, string operation)
    {
        if (!ok) throw new InvalidOperationException(operation);
    }

    static void Abi()
    {
        int id = WindApplePlatform();
        string os = id switch
        {
            1 => "osx", 2 => "ios", 3 => "tvos", 4 => "watchos", 6 => "maccatalyst",
            7 => "iossimulator", 8 => "tvossimulator", 9 => "watchossimulator",
            11 => "visionos", 12 => "visionossimulator", _ => throw new Exception("platform")
        };
        string rid = RuntimeInformation.RuntimeIdentifier;
        int width = IntPtr.Size;
        Console.WriteLine($"Apple probe {rid} platform={id} ptr={width} arch={RuntimeInformation.ProcessArchitecture} gc={WindAppleGC()}");
        Require(rid.StartsWith(os + "-", StringComparison.Ordinal), "RID");
        string cpu = rid.Substring(os.Length + 1);
        Architecture expected = cpu switch
        {
            "arm64" or "arm64_32" => Architecture.Arm64, "armv7k" => Architecture.Arm,
            "x64" => Architecture.X64, "x86" => Architecture.X86, _ => throw new Exception("CPU")
        };
        Require(RuntimeInformation.ProcessArchitecture == expected &&
                width == (cpu is "x86" or "armv7k" or "arm64_32" ? 4 : 8), "ISA and pointer width");
        Require(OperatingSystem.IsMacOS() == (id == 1) && OperatingSystem.IsIOS() == (id is 2 or 6 or 7) &&
                OperatingSystem.IsMacCatalyst() == (id == 6) && OperatingSystem.IsTvOS() == (id is 3 or 8) &&
                OperatingSystem.IsWatchOS() == (id is 4 or 9), "OperatingSystem guards");
        Require(OperatingSystem.IsOSPlatform(os.Replace("simulator", "")), "OS platform name");
        Require(Unsafe.SizeOf<nint>() == width && Unsafe.SizeOf<CLong>() == width &&
                NFloat.Size == width && Unsafe.SizeOf<NFloat>() == width, "native sizes");
        nint word = width == 4 ? -12345 : unchecked((nint)0x1_2345_6789L);
        Require(WindAppleWord(word) == (word ^ width), "P/Invoke nint");
        Console.WriteLine("PASS ABI and P/Invoke");
    }

    static void Collect()
    {
        for (int i = 0; i < 512; ++i) GC.KeepAlive(new Box<int[]>(new int[128]));
        GC.Collect();
    }

    static void Managed()
    {
        bool caught = false, cleaned = false;
        try { throw new ArgumentException("probe"); }
        catch (ArgumentException ex) when (ex.Message == "probe") { caught = true; }
        finally { cleaned = true; }
        Require(caught && cleaned, "exception filter/finally");
        var number = new Box<int>(42);
        var method = typeof(Box<int>).GetMethod(nameof(Box<int>.Read))!;
        Require((int)method.Invoke(number, null)! == 42 && new Box<string>("ok").Read() == "ok", "generics/reflection");
        Console.WriteLine("PASS exceptions, generics and reflection");

        local = 17;
        root = new Box<string>("parent");
        int main = Environment.CurrentManagedThreadId;
        // Keep several registered threads live during collection. On watchOS
        // this exercises the suspend and restart acknowledgements for each
        // peer, including callers blocked inside another collection.
        using var ready = new CountdownEvent(3);
        using var start = new ManualResetEvent(false);
        var threads = new Thread[ready.InitialCount];
        var failures = new Exception?[threads.Length];
        for (int i = 0; i < threads.Length; i++)
        {
            int index = i;
            threads[i] = new Thread(() =>
            {
                try
                {
                    Require(local == 0 && root == null && Environment.CurrentManagedThreadId != main, "fresh worker");
                    local = 29 + index;
                    root = new Box<string>("child" + index);
                    ready.Signal();
                    Require(start.WaitOne(15000), "worker start");
                    for (int round = 0; round < 4; round++)
                    {
                        Collect();
                        Require(local == 29 + index && root.Read() == "child" + index, "worker thread static roots");
                    }
                }
                catch (Exception ex) { failures[index] = ex; }
            });
            threads[i].Start();
        }
        bool allReady = ready.Wait(15000);
        start.Set();
        foreach (var thread in threads) Require(thread.Join(15000), "thread timeout");
        foreach (var failure in failures) if (failure != null) throw failure;
        Collect();
        Require(allReady && local == 17 && root.Read() == "parent", "thread static roots");
        Console.WriteLine("PASS threads, thread statics and GC");
    }

    static void Files()
    {
        nint path = WindAppleResource();
        Require(path != 0, "NSBundle resource");
        string text;
        try { text = File.ReadAllText(Marshal.PtrToStringUTF8(path)!); }
        finally { WindAppleFree(path); }
        Require(text.Trim() == "WindAOT 资源 ✓", "resource bytes");
        string file = Path.Combine(Path.GetTempPath(), $"windaot-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(file, text);
            Require(File.ReadAllText(file) == text, "temporary file");
        }
        finally { File.Delete(file); }
        Console.WriteLine("PASS bundle resource and file I/O");
    }

    static void Network()
    {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        client.Connect(listener.LocalEndPoint!);
        using var server = listener.Accept();
        client.ReceiveTimeout = server.ReceiveTimeout = 5000;
        byte[] buffer = [41];
        Require(client.Send(buffer) == 1 && server.Receive(buffer) == 1 && buffer[0] == 41, "TCP request");
        ++buffer[0];
        Require(server.Send(buffer) == 1 && client.Receive(buffer) == 1 && buffer[0] == 42, "TCP response");
        Console.WriteLine("PASS TCP loopback");
    }

    static int Main()
    {
        try
        {
            Abi();
            Managed();
            Files();
            Network();
            Console.WriteLine("PASS WindAOT Apple probe");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"FAIL {ex}");
            return 1;
        }
    }
}
