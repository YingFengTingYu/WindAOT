internal static class Program
{
    private const long High = (1L << 32) + 7;
    private const long SignBit = (1L << 31) + 3;

    private static void WaitFor(FileStream file, byte expected)
    {
        byte[] value = new byte[1];
        long start = Environment.TickCount64;
        while (RandomAccess.Read(file.SafeFileHandle, value, 0) != 1 || value[0] != expected)
        {
            if (Environment.TickCount64 - start > 60000)
                throw new TimeoutException($"waiting for peer state {expected}");
            Thread.Sleep(20);
        }
    }

    private static void Signal(FileStream file, byte state) =>
        RandomAccess.Write(file.SafeFileHandle, new byte[] { state }, 0);

    private static void Probe(FileStream file, string role)
    {
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD() || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS())
            throw new PlatformNotSupportedException();

        // POSIX record locks are per process. Do not open and close another
        // descriptor for this inode while the holder owns the lock.
        if (role == "check")
        {
            WaitFor(file, 1);
            file.Lock(7, 1);
            file.Unlock(7, 1);
            try
            {
                file.Lock(High, 1);
                throw new InvalidOperationException("cross-process lock did not conflict");
            }
            catch (IOException) { }
            Signal(file, 2);
            WaitFor(file, 3);
            file.Lock(High, 1);
            file.Unlock(High, 1);
            Signal(file, 4);
            return;
        }

        // Neither lock requires a large file. Narrowing the first offset would
        // make it negative, and narrowing the second would alias byte seven.
        file.Lock(SignBit, 1);
        file.Unlock(SignBit, 1);
        file.Lock(High, 1);
        if (role == "hold")
        {
            Signal(file, 1);
            Console.WriteLine("AndroidStorage READY Lock");
            Console.Out.Flush();
            WaitFor(file, 2);
        }
        file.Unlock(High, 1);
        if (role == "hold")
        {
            Signal(file, 3);
            WaitFor(file, 4);
        }
    }

    private static int Main(string[] args)
    {
        try
        {
            string role = "single";
            string id = Guid.NewGuid().ToString("N");
            if (args.Length != 0)
            {
                if (args.Length != 2 || args[0] is not ("hold" or "check") || !Guid.TryParseExact(args[1], "N", out _))
                    throw new ArgumentException("expected no arguments or hold|check <32 hex digits>");
                role = args[0];
                id = args[1];
            }
            string root = OperatingSystem.IsAndroid() ? "." : Path.GetTempPath();
            string path = Path.Combine(root, "wa-lock-" + id);
            bool created = false;
            try
            {
                using var file = new FileStream(path, role == "check" ? FileMode.Open : FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 1);
                created = role != "check";
                Probe(file, role);
            }
            finally
            {
                if (created) File.Delete(path);
            }
            string platform = OperatingSystem.IsAndroid() ? "android" : "host";
            Console.WriteLine($"AndroidStorage PASS Lock {platform} {IntPtr.Size * 8} {role}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"AndroidStorage FAIL Lock {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }
}
