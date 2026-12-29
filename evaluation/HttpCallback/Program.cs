using System.Net;
using System.Text;

internal static class Program
{
    private const string Address = "http://127.0.0.1:0/memory?probe=1";

    private static HttpClient Open(Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> connect) =>
        new(new SocketsHttpHandler { UseProxy = false, ConnectCallback = connect })
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    private static async Task Main()
    {
        await Chunked();
        await Failed();
        await Cancelled();
    }

    private static async Task Chunked()
    {
        using var stream = new FragmentStream(
            "HTTP/1.1 200 OK\r\nConnection: close\r\nTransfer-Encoding: chunked\r\nTrailer: X-Test\r\n\r\n" +
            "4;part=1\r\nWind\r\n3\r\nAOT\r\n0\r\nX-Test: done\r\n\r\n");
        using var request = new HttpRequestMessage(HttpMethod.Get, Address)
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        int calls = 0;
        using var client = Open((context, _) =>
        {
            calls++;
            Check(context.DnsEndPoint.Host == "127.0.0.1" && context.DnsEndPoint.Port == 0, "endpoint");
            Check(ReferenceEquals(context.InitialRequestMessage, request), "request identity");
            return new ValueTask<Stream>(stream);
        });
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        Check(calls == 1 && stream.Sent.StartsWith("GET /memory?probe=1 HTTP/1.1\r\n", StringComparison.Ordinal)
            && stream.Sent.Contains("\r\nHost: 127.0.0.1:0\r\n", StringComparison.Ordinal), "request bytes");
        Check(response.StatusCode == HttpStatusCode.OK && response.Headers.TransferEncodingChunked == true, "headers");
        Check(!response.TrailingHeaders.Contains("X-Test"), "early trailer");
        Check(await response.Content.ReadAsStringAsync() == "WindAOT", "body");
        Check(response.TrailingHeaders.GetValues("X-Test").Single() == "done", "trailer");
        Console.WriteLine("fragmented chunks and trailer: ok");
    }

    private static async Task Failed()
    {
        var inner = new IOException("nested");
        var failure = new HttpRequestException(HttpRequestError.InvalidResponse, "connect", inner);
        using var client = Open((_, _) => ValueTask.FromException<Stream>(failure));
        try
        {
            using var unexpected = await client.GetAsync(Address);
            throw new InvalidOperationException("missing connection error");
        }
        catch (HttpRequestException ex)
        {
            Check(ex.HttpRequestError == HttpRequestError.ConnectionError
                && ReferenceEquals(ex.InnerException, failure)
                && ReferenceEquals(ex.InnerException.InnerException, inner), "exception chain");
        }
        Console.WriteLine("nested connection error: ok");
    }

    private static async Task Cancelled()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        using var client = Open(async (_, token) =>
        {
            entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { if (token.IsCancellationRequested) stopped.TrySetResult(); }
            throw new InvalidOperationException("unexpected connection");
        });
        Task<HttpResponseMessage> pending = client.GetAsync(Address, cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();
        try
        {
            using var unexpected = await pending;
            throw new InvalidOperationException("missing request cancellation");
        }
        catch (OperationCanceledException ex)
        {
            Check(ex.CancellationToken == cancel.Token, "caller token");
        }
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Console.WriteLine("pending callback cancellation: ok");
    }

    // Independent read and write buffers. No listener or socket is needed.
    private sealed class FragmentStream(string response) : Stream
    {
        private readonly byte[] _response = Encoding.ASCII.GetBytes(response);
        private readonly MemoryStream _sent = new();
        private int _offset;
        internal string Sent => Encoding.ASCII.GetString(_sent.ToArray());

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Length => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer)
        {
            int n = Math.Min(3, Math.Min(buffer.Length, _response.Length - _offset));
            _response.AsSpan(_offset, n).CopyTo(buffer);
            _offset += n;
            return n;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return new ValueTask<int>(Read(buffer.Span));
        }
        public override void Write(byte[] buffer, int offset, int count) => _sent.Write(buffer, offset, count);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
            => _sent.WriteAsync(buffer, token);
    }
}
