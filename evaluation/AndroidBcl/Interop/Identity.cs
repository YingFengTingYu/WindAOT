#:property TargetFramework=net11.0
#:property InvariantGlobalization=true
#:property PublishAot=false
using System.Runtime.InteropServices;

internal static class Identity
{
    [DllImport("libc.so")] private static extern uint getuid();
    [DllImport("libc.so")] private static extern uint geteuid();
    [DllImport("libc.so")] private static extern uint getgid();
    [DllImport("libc.so")] private static extern uint getegid();
    [DllImport("libc.so")] private static extern int getgroups(int count, nint groups);
    [DllImport("libc.so")] private static extern nint getpwuid(uint uid);

    [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcessId")]
    private static extern int WindowsPid();

    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidDataException();
    }

    private static void Account()
    {
        if (OperatingSystem.IsWindows())
        {
            Require(WindowsPid() == Environment.ProcessId && Environment.UserName.Length > 0);
            return;
        }

        // The application and shell probes assume an ordinary process with matching real/effective IDs.
        uint id = geteuid();
        Require(getuid() == id && getgid() == getegid() && getgroups(0, 0) >= 0);

        // Both Bionic passwd layouts begin with two pointers and uid_t.
        // Copy the borrowed name before Environment.UserName calls getpwuid_r.
        nint record = getpwuid(id);
        string expected = "";
        if (record != 0)
        {
            Require(unchecked((uint)Marshal.ReadInt32(record, 2 * IntPtr.Size)) == id);
            expected = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(record)) ?? "";
        }
        Require(Environment.UserName == expected);
    }

    private static void Mode(string directory)
    {
        string file = Path.Combine(directory, "wind-mode-" + Guid.NewGuid().ToString("N"));
        bool created = false;
        try
        {
            const UnixFileMode read = UnixFileMode.UserRead;
            const UnixFileMode own = read | UnixFileMode.UserWrite;
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = own;
            using var stream = new FileStream(file, options);
            created = true;
            stream.WriteByte(42);
            stream.Flush();
            if (!OperatingSystem.IsWindows())
            {
                var handle = stream.SafeFileHandle;
                Require((File.GetUnixFileMode(handle) & ~own) == 0);
                File.SetUnixFileMode(handle, read);
                Require(File.GetUnixFileMode(file) == read);
                File.SetUnixFileMode(file, own);
                Require(File.GetUnixFileMode(handle) == own);
            }
            stream.Position = 0;
            Require(stream.ReadByte() == 42 && stream.ReadByte() == -1);
        }
        finally
        {
            if (created) File.Delete(file);
        }
    }

    private static int Main(string[] args)
    {
        if (args.Length > 1 || (!OperatingSystem.IsWindows() && !OperatingSystem.IsAndroid())) return 2;
        int errors = 0;
        try { Account(); Console.WriteLine("PASS Account"); }
        catch (Exception e) { ++errors; Console.WriteLine("FAIL Account " + e.GetType().Name); }
        string root = args.Length == 1 ? args[0] : OperatingSystem.IsAndroid() ? "." : Path.GetTempPath();
        try { Mode(root); Console.WriteLine("PASS Mode"); }
        catch (Exception e) { ++errors; Console.WriteLine("FAIL Mode " + e.GetType().Name); }
        Console.WriteLine(errors == 0 ? "PASS Identity" : "FAIL Identity");
        return errors == 0 ? 0 : 1;
    }
}
