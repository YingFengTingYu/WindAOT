using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Packet
    {
        public byte Tag;
        public nuint Address;
        public ulong Value;
    }

    private abstract class Dispatch
    {
        public abstract T Select<T>(T first, T second);
    }

    private sealed class Last : Dispatch
    {
        public override T Select<T>(T first, T second) => second;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckDispatch(Dispatch dispatch, Packet packet, string text)
    {
        Require(dispatch.Select("unused", text) == text, "reference GVM");
        Packet result = dispatch.Select(default, packet);
        Require(result.Tag == packet.Tag && result.Address == packet.Address && result.Value == packet.Value,
            "value GVM");
    }

    private static void Require(bool condition, string label)
    {
        if (!condition)
            throw new InvalidOperationException(label);
    }

    private static int CheckTarget(string abi)
    {
        Architecture process = RuntimeInformation.ProcessArchitecture;
        string rid = RuntimeInformation.RuntimeIdentifier;
        Console.WriteLine($"target={abi} process={process} rid={rid} width={IntPtr.Size}");
        if (abi == "host")
        {
            Require(!OperatingSystem.IsAndroid() && rid.Length > 0, "host identity");
            return Environment.Is64BitProcess ? 8 : 4;
        }

        // A multi-ABI APK contains one shared argument resource. Its runner
        // must independently check the printed target against the loaded ELF.
        if (abi == "auto")
            abi = (int)process switch
            {
                (int)Architecture.Arm64 => "arm64-v8a", (int)Architecture.Arm => "armeabi-v7a",
                (int)Architecture.X64 => "x86_64", (int)Architecture.X86 => "x86",
                (int)Architecture.RiscV64 => "riscv64",
                100 => "armeabi", 101 => "mips", 102 => "mips64",
                _ => throw new InvalidOperationException("unsupported Android process")
            };
        (Architecture architecture, string expectedRid, int width) = abi switch
        {
            "arm64-v8a" => (Architecture.Arm64, "android-arm64", 8),
            "armeabi-v7a" => (Architecture.Arm, "android-arm", 4),
            "x86_64" => (Architecture.X64, "android-x64", 8),
            "x86" => (Architecture.X86, "android-x86", 4),
            "riscv64" => (Architecture.RiscV64, "windaot-experimental-android-riscv64", 8),
            "armeabi" => ((Architecture)100, "windaot-experimental-android-armeabi", 4),
            "mips" => ((Architecture)101, "windaot-experimental-android-mips", 4),
            "mips64" => ((Architecture)102, "windaot-experimental-android-mips64", 8),
            _ => throw new ArgumentException("unknown Android ABI")
        };
        Require(OperatingSystem.IsAndroid(), "IsAndroid");
        Require(!OperatingSystem.IsLinux(), "IsLinux");
        Require(process == architecture, "ProcessArchitecture");
        Require(rid == expectedRid, "RuntimeIdentifier");
        return width;
    }

    private static unsafe Packet CheckLayout(int width)
    {
        Require(IntPtr.Size == width && Environment.Is64BitProcess == (width == 8), "native width");
        byte[] wire = { 0x81, 0x23, 0x45, 0x67, 0x89, 0xab, 0xcd, 0xef };
        ulong value = BinaryPrimitives.ReadUInt64BigEndian(wire);
        Require(value == 0x8123456789abcdefUL, "big-endian read");
        Packet packet = new() { Tag = 7, Address = unchecked((nuint)value), Value = value };
        Require((byte*)&packet.Address - (byte*)&packet == width, "Address offset");
        Require((byte*)&packet.Value - (byte*)&packet == 2 * width, "Value offset");
        Require(sizeof(Packet) == 2 * width + 8, "packet size");
        Require((ulong)packet.Address == (width == 4 ? 0x89abcdefUL : value), "unsigned native cast");
        byte[] encoded = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(encoded, packet.Value);
        Require(encoded.AsSpan().SequenceEqual(wire), "big-endian write");
        return packet;
    }

    private static void CheckWorker(string text)
    {
        using var ready = new ManualResetEvent(false);
        using var resume = new ManualResetEvent(false);
        string? result = null;
        var worker = new Thread(() =>
        {
            string copy = new string(text.ToCharArray());
            ready.Set();
            if (resume.WaitOne(15000))
                result = copy;
        });
        worker.Start();
        bool started = ready.WaitOne(10000);
        GC.Collect();
        resume.Set();
        Require(worker.Join(10000), "thread join");
        Require(started && result == text, "GC/worker handoff");
    }

    private static void CheckFiles(string text)
    {
        string path = "windaot-" + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        bool created = false;
        try
        {
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                stream.Write(bytes, 0, bytes.Length);
            }
            Require(File.ReadAllText(path, Encoding.UTF8) == text, "UTF-8 file round-trip");
        }
        finally
        {
            if (created)
                File.Delete(path);
        }
    }

    private static int Main(string[] args)
    {
        string step = "arguments";
        try
        {
            Require(args.Length == 2 && args[1] == "中文\U0001F331", "expected <ABI|host|auto> 中文🌱");
            step = "target";
            int width = CheckTarget(args[0]);
            step = "layout";
            Packet packet = CheckLayout(width);
            step = "dispatch";
            CheckDispatch(new Last(), packet, args[1]);
            step = "culture";
            Require(CultureInfo.CurrentCulture.Name.Length == 0, "InvariantGlobalization");
            var date = new DateTime(2040, 2, 29, 23, 59, 58, DateTimeKind.Utc);
            Require(date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) == "2040-02-29 23:59:58",
                "date format");
            Require(date.ToLocalTime().ToUniversalTime() == date, "2040 local clock");
            step = "thread";
            CheckWorker(args[1]);
            step = "files";
            CheckFiles(args[1]);
            Console.WriteLine($"AndroidRuntime PASS {args[0]} {args[1]}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"AndroidRuntime FAIL {step}: {error.Message}");
            return 1;
        }
    }
}
