using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;

internal static class ReadinessEntry
{
    private static int Main(string[] args)
    {
        try
        {
            string mode = args.Single();
            if (mode is not ("reference" or "portable" or "portable-proof")) return 2;
            int n = Program.Readiness(mode != "reference").GetAwaiter().GetResult();
            Console.WriteLine($"PASS {n} TLS readiness checks");
            return mode == "portable-proof" ? 100 + n : 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }
}

internal static partial class Program
{
    internal static async Task<int> Readiness(bool portable)
    {
        _dir = Path.Combine(AppContext.BaseDirectory, "tls-fixtures");
        _strict = portable;
        using var root = Read("root");
        using var leaf = Read("rsa-direct");
        using var identity = WithKey(leaf, "rsa");
        foreach (var protocol in new[] { SslProtocols.Tls12, SslProtocols.Tls13 })
        foreach (string scenario in new[] { "immediate", "wait", "eof", "truncated" })
        {
            Console.WriteLine($"{protocol} {scenario}");
            await Pair(root, identity, protocol, scenario).WaitAsync(TimeSpan.FromSeconds(30));
        }
        return _checks;
    }

    private static async Task Pair(X509Certificate2 root, X509Certificate2 identity, SslProtocols protocol, string scenario)
    {
        using var up = new Pipe(false);
        using var down = new Pipe(scenario == "wait");
        using var client = new SslStream(new End(down, up));
        using var server = new SslStream(new End(up, down));
        Task c = client.AuthenticateAsClientAsync(Client(root, protocol));
        Task s = server.AuthenticateAsServerAsync(Server(identity, protocol));
        await await Task.WhenAny(c, s);
        await Task.WhenAll(c, s);

        // Hold two complete records until the receiving side reaches each wait.
        byte[] message = "ready"u8.ToArray();
        byte[] second = "again"u8.ToArray();
        byte[] received = new byte[message.Length];
        if (scenario != "eof")
        {
            await server.WriteAsync(message);
            await server.WriteAsync(second);
        }
        byte[] wire = down.TakeWrites();
        using var cancel = new CancellationTokenSource();
        Task blocked = down.NextWait;
        Task<int> first = client.ReadAsync(Memory<byte>.Empty, cancel.Token).AsTask();
        await Pending(first, blocked, "empty read waits");
        if (scenario != "eof")
        {
            blocked = down.NextWait;
            down.Send(wire[..1]);
            await Pending(first, blocked, "one byte does not complete a record");
        }
        if (scenario is "eof" or "truncated")
        {
            down.Dispose();
            if (_strict || scenario == "truncated")
            {
                try { await first; throw new InvalidOperationException("Accepted unexpected EOF"); }
                catch (IOException) { Check(!_strict || !client.IsAuthenticated, "reject unexpected EOF"); }
            }
            else Check(await first == 0 && await client.ReadAsync(received) == 0, "reference EOF between records");
            return;
        }

        try
        {
            int n = await client.ReadAsync(received);
            throw new InvalidOperationException($"Overlapping read returned {n}");
        }
        catch (NotSupportedException) { Check(true, "one reader"); }
        await Cancel(first, cancel, client);
        Task<int> resumed = client.ReadAsync(received, 2, 0, CancellationToken.None);
        Check(!resumed.IsCompleted, "count zero still waits");
        down.Send(wire[1..]);
        Check(await resumed == 0, "zero after complete record");
        Task noWait = down.NextWait;
        Check(await client.ReadAsync(Memory<byte>.Empty, cancel.Token) == 0, "buffered data precedes cancellation");
        foreach (byte[] expected in new[] { message, second })
        {
            Check(await client.ReadAsync(Memory<byte>.Empty) == 0, "repeat empty read");
            await client.ReadExactlyAsync(received);
            Check(received.AsSpan().SequenceEqual(expected) && !noWait.IsCompleted, "read-ahead preserves record");
        }

        blocked = down.NextWait;
        Task<int> sync = Task.Run(() => client.Read(Array.Empty<byte>(), 0, 0));
        await Pending(sync, blocked, "sync read waits");
        await server.WriteAsync(message);
        Check(await sync == 0 && client.Read(Span<byte>.Empty) == 0, "sync read leaves data buffered");
        client.ReadExactly(received);
        Check(received.AsSpan().SequenceEqual(message), "sync read-ahead preserves record");

        using var idle = new CancellationTokenSource();
        blocked = down.NextWait;
        Task<int> waiting = client.ReadAsync(Memory<byte>.Empty, idle.Token).AsTask();
        await Pending(waiting, blocked, "idle wait after sync read");
        await Cancel(waiting, idle, client);
        Task<int> closing = client.ReadAsync(Memory<byte>.Empty).AsTask();
        Check(!closing.IsCompleted, "wait for peer shutdown");
        await server.ShutdownAsync();
        Check(await closing == 0 && await client.ReadAsync(received) == 0 &&
            await client.ReadAsync(Memory<byte>.Empty) == 0, "close_notify and repeat EOF");
        Check(await client.ReadAsync(Memory<byte>.Empty, idle.Token) == 0, "EOF precedes cancellation");
    }

    private static async Task Pending(Task<int> read, Task blocked, string label)
    {
        await Task.WhenAny(read, blocked);
        Check(blocked.IsCompleted && !read.IsCompleted, label);
    }

    private static async Task Cancel(Task<int> read, CancellationTokenSource source, SslStream stream)
    {
        source.Cancel();
        try { await read; throw new InvalidOperationException("Missed cancellation"); }
        catch (OperationCanceledException e)
        {
            Check(e.CancellationToken == source.Token && stream.IsAuthenticated, "cancel leaves TLS usable");
        }
    }

    private sealed class Pipe(bool waitOnEmpty) : IDisposable
    {
        private readonly Channel<byte[]> _queue = Channel.CreateUnbounded<byte[]>();
        private Memory<byte> _current;
        private TaskCompletionSource _blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task NextWait => Volatile.Read(ref _blocked).Task;
        public void Dispose() => _queue.Writer.TryComplete();
        public void Send(byte[] data)
        {
            if (data.Length != 0 && !_queue.Writer.TryWrite(data)) throw new IOException("Closed pipe");
        }

        public byte[] TakeWrites()
        {
            using var bytes = new MemoryStream();
            while (_queue.Reader.TryRead(out byte[]? chunk)) bytes.Write(chunk);
            return bytes.ToArray();
        }

        public async ValueTask<int> Receive(Memory<byte> dst, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (dst.IsEmpty && !waitOnEmpty) return 0;
            if (_current.IsEmpty)
            {
                ValueTask<bool> ready = _queue.Reader.WaitToReadAsync(token);
                if (!ready.IsCompleted)
                    Interlocked.Exchange(ref _blocked, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
                if (!await ready) return 0;
                _current = await _queue.Reader.ReadAsync(token);
            }
            int n = Math.Min(dst.Length, _current.Length);
            _current[..n].CopyTo(dst);
            _current = _current[n..];
            return n;
        }
    }

    private class End(Pipe input, Pipe output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) =>
            input.Receive(buffer.AsMemory(offset, count), default).AsTask().GetAwaiter().GetResult();
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            input.Receive(buffer, token);
        public override void Write(byte[] buffer, int offset, int count) => output.Send(buffer.AsSpan(offset, count).ToArray());
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            output.Send(buffer.ToArray());
            return ValueTask.CompletedTask;
        }
    }
}
