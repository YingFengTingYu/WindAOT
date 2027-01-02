using System.Buffers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

internal static class ReentryEntry
{
    private static int Main(string[] args)
    {
        try
        {
            string mode = args.Single();
            if (mode is not ("reference" or "portable" or "portable-proof")) return 2;
            int n = Program.Reentry(mode != "reference").GetAwaiter().GetResult();
            Console.WriteLine($"PASS {n} TLS reentry checks");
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
    internal static async Task<int> Reentry(bool portable)
    {
        _dir = Path.Combine(AppContext.BaseDirectory, "tls-fixtures");
        _strict = portable;
        using var root = Read("root");
        using var leaf = Read("rsa-direct");
        using var identity = WithKey(leaf, "rsa");
        foreach (var protocol in new[] { SslProtocols.Tls12, SslProtocols.Tls13 })
        foreach (string scenario in new[] { "nested", "dispose-read", "dispose-write" })
        {
            Console.WriteLine($"{protocol} {scenario}");
            await Reenter(root, identity, protocol, scenario).WaitAsync(TimeSpan.FromSeconds(30));
        }
        return _checks;
    }

    private static async Task Reenter(X509Certificate2 root, X509Certificate2 identity, SslProtocols protocol, string scenario)
    {
        using var up = new Pipe(false);
        using var down = new Pipe(false);
        using var client = new SslStream(new LinkedEnd(down, up));
        using var server = new SslStream(new End(up, down));
        Task c = client.AuthenticateAsClientAsync(Client(root, protocol));
        Task s = server.AuthenticateAsServerAsync(Server(identity, protocol));
        await await Task.WhenAny(c, s);
        await Task.WhenAll(c, s);
        using var buffer = new CallbackBuffer();
        if (scenario != "dispose-write") await server.WriteAsync("ABCD"u8.ToArray());
        if (scenario == "nested")
        {
            Check(await client.ReadAsync(Memory<byte>.Empty) == 0, "prime read-ahead");
            bool rejected = false;
            buffer.Callback = () =>
            {
                try { client.ReadByte(); }
                catch (NotSupportedException) { rejected = true; }
            };
            int n = await client.ReadAsync(buffer.One);
            Check(rejected && n == 1 && buffer.One.Span[0] == 'A', "nested read rejected without advancing");
            byte[] tail = new byte[3];
            await client.ReadExactlyAsync(tail);
            Check(tail.AsSpan().SequenceEqual("BCD"u8), "remaining data intact");

            using var cancel = new CancellationTokenSource();
            Task blocked = down.NextWait;
            Task<int> read = client.ReadAsync(Memory<byte>.Empty, cancel.Token).AsTask();
            await Pending(read, blocked, "linked transport waits");
            cancel.Cancel();
            try { await read; throw new InvalidOperationException("Missed linked cancellation"); }
            catch (OperationCanceledException)
            {
                Check(cancel.IsCancellationRequested && client.IsAuthenticated, "linked cancellation");
            }
            await server.WriteAsync("XYZ"u8.ToArray());
            await client.ReadExactlyAsync(tail);
            Check(tail.AsSpan().SequenceEqual("XYZ"u8), "continue after linked cancellation");
            return;
        }

        buffer.Callback = client.Dispose;
        try
        {
            if (scenario == "dispose-write") await client.WriteAsync(buffer.One);
            else if (await client.ReadAsync(buffer.One) != 0) throw new InvalidOperationException("Read after disposal");
            throw new InvalidOperationException("Unexpected success after disposal");
        }
        catch (Exception e) when (e is ObjectDisposedException or IOException { InnerException: ObjectDisposedException })
        {
            Check(!client.IsAuthenticated && !client.CanRead && !client.CanWrite, scenario);
        }
    }

    // A transport may link the caller's token to its own cancellation source.
    private sealed class LinkedEnd(Pipe input, Pipe output) : End(input, output)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (!token.CanBeCanceled) return await base.ReadAsync(buffer, token);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, CancellationToken.None);
            return await base.ReadAsync(buffer, linked.Token);
        }
    }

    // Creating a Memory view must not itself trigger the callback.
    private sealed class CallbackBuffer : MemoryManager<byte>
    {
        private readonly byte[] _storage = new byte[1];
        public Action? Callback;
        public Memory<byte> One => CreateMemory(1);
        public override Span<byte> GetSpan()
        {
            Action? action = Callback;
            Callback = null;
            action?.Invoke();
            return _storage;
        }
        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }
}
