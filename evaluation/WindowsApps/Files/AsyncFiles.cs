#if UWP_IO
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

internal static class AsyncFiles
{
    public static async Task RoundTrip(string path)
    {
        const int length = 65539;
        byte[] data = new byte[length], result = new byte[length];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)(i * 53 + 1);
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                   4096, FileOptions.Asynchronous))
        {
            if (!stream.IsAsync) throw new InvalidOperationException("Expected overlapped file I/O");
            await stream.WriteAsync(data.AsMemory());
            await stream.FlushAsync();
            stream.Position = 0;
            try
            {
                int count = await stream.ReadAsync(result.AsMemory(), new CancellationToken(canceled: true));
                throw new InvalidOperationException("Cancelled file read returned " + count);
            }
            catch (OperationCanceledException) { }
            if (stream.Position != 0) throw new InvalidOperationException("Cancelled read moved position");
            await stream.ReadExactlyAsync(result.AsMemory());
            if (await stream.ReadAsync(result.AsMemory(0, 1)) != 0 || stream.Position != length ||
                !data.AsSpan().SequenceEqual(result)) throw new InvalidDataException("File round trip");
        }
        if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) throw new InvalidDataException("File reopen");
        Console.WriteLine("PASS overlapped file write, flush, cancelled read, exact read, EOF and reopen");
    }
}

internal static unsafe partial class Program
{
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateFile2(char* name, uint access, uint share, uint disposition, void* options);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetFileInformationByHandleEx(nint handle, int type, void* output, uint size);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(nint handle, char* path, uint capacity, uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int CloseHandle(nint handle);

    // Observe the SDK APIs independently of the CoreLib adapter. Never log
    // the user's path. A denied normalized name is a diagnostic, and the
    // actual managed recursive enumeration must still pass.
    private static void DirectoryQueries(string path)
    {
        int size = 16 + 2 * sizeof(nint);
        byte* options = stackalloc byte[size];
        new Span<byte>(options, size).Clear();
        ((int*)options)[0] = size;
        ((int*)options)[2] = 0x02000000; // FILE_FLAG_BACKUP_SEMANTICS
        nint handle;
        fixed (char* p = path) handle = CreateFile2(p, 0x100001, 7, 3, options);
        if (handle == -1) throw new IOException("Directory open " + Marshal.GetLastPInvokeError());
        try
        {
            char* name = stackalloc char[512];
            byte* id = stackalloc byte[24];
            int normalized = GetFinalPathNameByHandleW(handle, name, 512, 0) == 0 ? Marshal.GetLastPInvokeError() : 0;
            int opened = GetFinalPathNameByHandleW(handle, name, 512, 8) == 0 ? Marshal.GetLastPInvokeError() : 0;
            int fileId = GetFileInformationByHandleEx(handle, 18, id, 24) == 0 ? Marshal.GetLastPInvokeError() : 0;
            Console.WriteLine($"Directory errors normalized={normalized} opened={opened} id={fileId}");
        }
        finally { if (CloseHandle(handle) == 0) throw new IOException("Directory close failed"); }
    }
}
#endif
