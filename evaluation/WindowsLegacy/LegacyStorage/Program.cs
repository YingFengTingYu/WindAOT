using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

[SupportedOSPlatform("windows")]
internal static class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(nint handle, uint code, nint input, int inputSize,
        nint output, int outputSize, out int written, nint overlapped);

    private static void Require(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    private static void Main()
    {
        nint library = NativeLibrary.Load("kernel32.dll");
        try
        {
            Require(NativeLibrary.TryGetExport(library, "GetCurrentProcessId", out nint id) && id != 0, "export");
            Require(!NativeLibrary.TryGetExport(library, "WindAOT_NoSuchFunction", out _), "missing export");
        }
        finally { NativeLibrary.Free(library); }
        Require(!NativeLibrary.TryLoad("WindAOT_NoSuchLibrary_58343.dll", out _), "missing library");
        Console.WriteLine("Native library lookup passed");

        long counter = 0;
        var producer = new Thread(() =>
        {
            for (int i = 0; i < 10000; ++i) Interlocked.Add(ref counter, 1L << 32);
            Interlocked.MemoryBarrierProcessWide();
        });
        producer.Start();
        for (int i = 0; i < 10000; ++i) Interlocked.Increment(ref counter);
        producer.Join();
        Require(Interlocked.Read(ref counter) == (10000L << 32) + 10000, "64-bit atomic");
        Console.WriteLine("Interlocked and process-wide barrier passed");

        string path = Path.Combine(Path.GetTempPath(), "WindAOT-映射-" + Guid.NewGuid().ToString("N"));
        const long boundary = 1L << 32;
        const long length = boundary + 131073;
        try
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite, 1);
            var handle = file.SafeFileHandle;
            // Require a local sparse-capable volume. Avoid allocating 4 GiB in the guest.
            if (!DeviceIoControl(handle.DangerousGetHandle(), 0x900c4 /* FSCTL_SET_SPARSE */,
                0, 0, 0, 0, out _, 0))
                throw new IOException("FSCTL_SET_SPARSE failed " + Marshal.GetLastWin32Error());
            file.SetLength(length);
            Require(file.Length == length && RandomAccess.GetLength(handle) == length, "64-bit length");
            file.Position = boundary - 2;
            file.Write([10, 20, 30, 40]);
            RandomAccess.Write(handle, [50, 60], boundary + 2);
            Require(file.Position == boundary + 2, "positional writes preserve offset");
            Console.WriteLine("Sparse file length " + length);
            using (var map = MemoryMappedFile.CreateFromFile(file, null, length, MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None, leaveOpen: true))
            using (var view = map.CreateViewAccessor(boundary - 3, 16))
            {
                var bytes = new byte[6];
                Require(view.ReadArray(1, bytes, 0, bytes.Length) == bytes.Length &&
                    bytes.AsSpan().SequenceEqual(new byte[] { 10, 20, 30, 40, 50, 60 }), "cross-boundary map");
                view.Write(6, (byte)70);
                view.Flush();
            }
            Require(file.Position == boundary + 2, "map preserved offset");
            file.Position = boundary + 3;
            Require(file.ReadByte() == 70, "mapped byte");
            file.SetLength(17);
            Require(file.Length == 17, "truncate");
            Console.WriteLine("Unaligned view across 4 GiB and truncation passed");

            // Exercise growth by the section itself. Pre-sizing the file
            // would miss a truncated high DWORD in the XP mapping path.
            file.Position = 5;
            using (var map = MemoryMappedFile.CreateFromFile(file, null, length, MemoryMappedFileAccess.ReadWrite,
                HandleInheritability.None, leaveOpen: true))
            {
                Require(RandomAccess.GetLength(handle) == length, "map extended file before first view");
                using var tail = map.CreateViewAccessor(length - 1, 1);
                tail.Write(0, (byte)90);
                tail.Flush();
            }
            Require(file.Position == 5 && file.Length == length, "map growth preserved position");
            file.Position = length - 1;
            Require(file.ReadByte() == 90 && file.ReadByte() == -1, "mapped end of file");
            Console.WriteLine("Mapping extended a 17-byte file beyond 4 GiB and preserved the stream position");
        }
        finally { File.Delete(path); }
    }
}
