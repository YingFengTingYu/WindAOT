using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

static class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    static extern IntPtr CreateFileW(string path, uint access, uint share, IntPtr security, uint creation,
        uint flags, IntPtr template);

    static int failures;

    static void Check(bool success)
    {
        Console.WriteLine(success);
        if (!success) failures++;
    }

    static SafeFileHandle Open(string path, bool overlapped)
    {
        // The async bit comes from the actual kernel handle, independently
        // of the FileStream strategy chosen for ordinary managed opens.
        const uint readWrite = 0xc0000000, shareReadWrite = 3, openExisting = 3;
        const uint normal = 0x80, asyncFile = 0x40000000;
        var value = CreateFileW(path, readWrite, shareReadWrite, IntPtr.Zero, openExisting,
            normal | (overlapped ? asyncFile : 0u), IntPtr.Zero);
        if (value == new IntPtr(-1)) throw new IOException("CreateFileW failed.");
        return new SafeFileHandle(value, ownsHandle: true);
    }

    static void Wait(ValueTask pending)
    {
        for (int i = 0; i < 1000 && !pending.IsCompleted; i++) Thread.Sleep(5);
        if (!pending.IsCompleted) throw new TimeoutException("Overlapped write never completed.");
        pending.GetAwaiter().GetResult();
    }

    static int Wait(ValueTask<int> pending)
    {
        for (int i = 0; i < 1000 && !pending.IsCompleted; i++) Thread.Sleep(5);
        if (!pending.IsCompleted) throw new TimeoutException("Overlapped read never completed.");
        return pending.GetAwaiter().GetResult();
    }

    static void Probe(string path, bool overlapped)
    {
        byte[] payload = [87, 162, 3, 255];
        byte[] data = new byte[4];
        using (var file = Open(path, overlapped))
        {
            Check(file.IsAsync == overlapped);
            RandomAccess.Write(file, payload, 2);
            Check(RandomAccess.Read(file, data, 2) == payload.Length);
            Check(data.AsSpan().SequenceEqual(payload));
            Check(RandomAccess.Read(file, data, 12) == 0);
        }
        Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(new byte[] { 22, 180, 87, 162, 3, 255, 29, 28, 27 }));
        using (var file = Open(path, overlapped))
        using (var stream = new FileStream(file, FileAccess.ReadWrite, 1, file.IsAsync))
        {
            stream.Position = 1;
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
            stream.Position = 1;
            Array.Clear(data);
            Check(stream.Read(data, 0, data.Length) == payload.Length);
            Check(data.AsSpan().SequenceEqual(payload));
        }
        Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(new byte[] { 22, 87, 162, 3, 255, 255, 29, 28, 27 }));
        using (var file = Open(path, overlapped))
        using (var source = new CancellationTokenSource())
        {
            var stopped = RandomAccess.WriteAsync(file, payload, 0, new CancellationToken(true));
            Check(stopped.IsCanceled);
            try { Wait(stopped); Check(false); }
            catch (OperationCanceledException) { Check(true); }
            Wait(RandomAccess.WriteAsync(file, payload, 4, source.Token));
            Array.Clear(data);
            var read = RandomAccess.ReadAsync(file, data, 4, source.Token);
            GC.Collect();
            Check(Wait(read) == payload.Length);
            Check(data.AsSpan().SequenceEqual(payload));
            Check(Wait(RandomAccess.ReadAsync(file, data, 12, source.Token)) == 0);
            // A synchronous operation after IOCP binding needs its own event.
            Array.Clear(data);
            Check(RandomAccess.Read(file, data, 4) == payload.Length);
            Check(data.AsSpan().SequenceEqual(payload));
        }
        Check(File.ReadAllBytes(path).AsSpan().SequenceEqual(new byte[] { 22, 87, 162, 3, 87, 162, 3, 255, 27 }));
    }

    sealed class CancelAfterWrite(CancellationTokenSource source) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            source.Cancel();
            return ValueTask.CompletedTask;
        }
    }

    static void Copy(FileStream stream, byte[] bytes)
    {
        var file = stream.SafeFileHandle;
        try
        {
            Check(stream.IsAsync && file.IsAsync);
            using var sink = new MemoryStream();
            stream.Position = 17;
            var canceled = new CancellationToken(true);
            Task stopped = stream.CopyToAsync(sink, 127, canceled);
            Check(stopped.IsCanceled);
            try { stopped.GetAwaiter().GetResult(); Check(false); }
            catch (OperationCanceledException e) { Check(e.CancellationToken == canceled); }
            Check(stream.Position == 17 && sink.Length == 0);

            // Force multiple completions, a short final read, and EOF.
            using var source = new CancellationTokenSource();
            stream.CopyToAsync(sink, 127, source.Token).GetAwaiter().GetResult();
            Check(stream.Position == bytes.Length && sink.ToArray().AsSpan().SequenceEqual(bytes.AsSpan(17)));
            stream.CopyToAsync(sink, 128).GetAwaiter().GetResult();
            Check(sink.Length == bytes.Length - 17);

            stream.Position = 0;
            using var cancel = new CancelAfterWrite(source);
            Task partial = stream.CopyToAsync(cancel, 127, source.Token);
            try { partial.GetAwaiter().GetResult(); Check(false); }
            catch (OperationCanceledException e) { Check(e.CancellationToken == source.Token && partial.IsCanceled); }
            Check(cancel.Length > 0 && cancel.Length < bytes.Length);
        }
        finally { stream.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Check(file.IsClosed && !stream.CanRead);
    }

    static void ProbeCopies(string path)
    {
        byte[] bytes = new byte[10131];
        for (int i = 0; i < bytes.Length; ++i) bytes[i] = (byte)(i * 17 + 2);
        using (var seed = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
            seed.Write(bytes, 0, bytes.Length);
        try
        {
            Copy(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, useAsync: true), bytes);
            Copy(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan), bytes);
            using (var managed = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.Asynchronous))
                Copy(new FileStream(managed, FileAccess.Read, 1, isAsync: true), bytes);
            using (var native = Open(path, overlapped: true))
                Copy(new FileStream(native, FileAccess.Read, 1, isAsync: true), bytes);
        }
        finally { File.Delete(path); }
    }

    static int Main(string[] args)
    {
        if (args.Length > 1) return 2;
        string root = args.Length == 1 ? args[0] : Path.GetTempPath();
        string folder = Path.Combine(root, "overlapped-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            ProbeCopies(Path.Combine(folder, "copy.bin"));
            foreach (bool overlapped in new[] { false, true })
            {
                string path = Path.Combine(folder, overlapped ? "async.bin" : "sync.bin");
                using (var seed = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                    seed.Write(new byte[] { 22, 180, 3, 4, 5, 6, 29, 28, 27 }, 0, 9);
                try { Probe(path, overlapped); }
                finally { File.Delete(path); }
            }
        }
        finally { Directory.Delete(folder); }
        return failures == 0 ? 0 : 1;
    }
}
