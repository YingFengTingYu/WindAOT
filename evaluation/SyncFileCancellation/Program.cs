using System.Buffers;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

static class Program
{
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern int CreatePipe(out IntPtr read, out IntPtr write, IntPtr attributes, int size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern IntPtr OpenThread(int access, int inherit, int id);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern int GetCurrentThreadId();

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    static extern int GetThreadIOPendingFlag(IntPtr thread, out int pending);

    // RandomAccess accesses the memory on the worker immediately before ReadFile/WriteFile.
    sealed class Buffer(int size) : MemoryManager<byte>
    {
        readonly byte[] data = new byte[size];
        readonly int caller = GetCurrentThreadId();
        public readonly ManualResetEventSlim Started = new();
        public int Worker;
        public Memory<byte> View => CreateMemory(data.Length);

        public override Span<byte> GetSpan()
        {
            int id = GetCurrentThreadId();
            if (id != caller)
            {
                Worker = id;
                Started.Set();
            }
            return data;
        }

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) => Started.Dispose();
    }

    static bool HasPendingIO(SafeWaitHandle thread)
    {
        if (GetThreadIOPendingFlag(thread.DangerousGetHandle(), out int pending) == 0)
            throw new IOException("GetThreadIOPendingFlag failed.");
        return pending != 0;
    }

    static void Run(bool writing)
    {
        // No data for the read. The write exceeds the capacity of the undrained pipe.
        if (CreatePipe(out var read, out var write, IntPtr.Zero, 4096) == 0)
            throw new IOException("CreatePipe failed.");
        using var peer = new SafeFileHandle(writing ? read : write, true);
        using var file = new SafeFileHandle(writing ? write : read, true);
        using var stream = new FileStream(file, writing ? FileAccess.Write : FileAccess.Read, 1, false);
        using var source = new CancellationTokenSource();
        using var buffer = new Buffer(writing ? 262144 : 1);

        // Even if cancellation itself blocks, closing the other end releases the worker.
        using var done = new ManualResetEventSlim();
        var watchdog = new Thread(() =>
        {
            if (!done.Wait(12000)) peer.Dispose();
        });
        watchdog.Start();
        try
        {
            Task operation = writing ? stream.WriteAsync(buffer.View, source.Token).AsTask()
                                     : stream.ReadAsync(buffer.View, source.Token).AsTask();
            if (!buffer.Started.Wait(3000)) throw new TimeoutException("Missing I/O worker.");
            const int ThreadQueryInformation = 0x40;
            using var worker = new SafeWaitHandle(OpenThread(ThreadQueryInformation, 0, buffer.Worker), true);
            if (worker.IsInvalid) throw new IOException("OpenThread failed.");
            if (!SpinWait.SpinUntil(() => HasPendingIO(worker), 3000))
                throw new TimeoutException("No pending synchronous I/O.");

            source.Cancel();
            if (!SpinWait.SpinUntil(() => operation.IsCompleted, 3000) || peer.IsClosed)
                throw new TimeoutException("Cancellation did not interrupt the pending I/O.");
            try
            {
                operation.GetAwaiter().GetResult();
                throw new InvalidOperationException("Unexpected I/O completion.");
            }
            catch (OperationCanceledException ex) when (operation.IsCanceled && ex.CancellationToken == source.Token)
            {
                Console.WriteLine(writing ? "write canceled" : "read canceled");
            }
        }
        finally
        {
            peer.Dispose();
            done.Set();
            if (!watchdog.Join(2000)) throw new TimeoutException("Watchdog failed to exit.");
        }
    }

    static int Main()
    {
        int unsupported = 0;
        foreach (bool writing in new[] { false, true })
        {
            try { Run(writing); }
            catch (PlatformNotSupportedException ex) when (!OperatingSystem.IsWindowsVersionAtLeast(6)
                && ex.Message.Contains("synchronous pipe I/O", StringComparison.Ordinal))
            {
                Console.WriteLine($"{(writing ? "write" : "read")} unsupported: {ex.Message}");
                ++unsupported;
            }
        }
        if (unsupported == 1) throw new Exception("Inconsistent pipe cancellation support.");
        return unsupported == 2 ? 77 : 0;
    }
}
