using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

internal static class PackageEntry
{
    private static int Main(string[] args)
    {
        try
        {
            string mode = args.Single();
            bool proof = mode.EndsWith("-proof", StringComparison.Ordinal);
            int count = Program.RunPackage(proof ? mode[..^6] : mode);
            // Store 8.1's CRT can suppress redirected console output.
            return proof ? 100 + count : 0;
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
    internal static int RunPackage(string mode)
    {
        bool alpn = mode.EndsWith("-alpn", StringComparison.Ordinal);
        string label = mode;
        if (alpn) mode = mode[..^5];
        if (mode is not ("stock" or "portable" or "disabled" or "legacy" or "legacy-disabled" or "reference"
            or "chain" or "legacy-chain" or "mixed" or "stream" or "legacy-stream"))
            throw new ArgumentException(mode);
        _dir = Path.Combine(AppContext.BaseDirectory, "tls-fixtures");
        _strict = mode is "portable" or "legacy" or "chain" or "legacy-chain";
        bool disabled = mode is "disabled" or "legacy-disabled" or "chain" or "legacy-chain";
        if (mode.StartsWith("legacy", StringComparison.Ordinal) || mode == "reference") Certificates(mode != "reference");
        Chains(mode is "disabled" or "legacy-disabled" or "stream" or "legacy-stream", packaged: true);
        // Deliberately run the system/disabled chain assertions above and the
        // strict Mbed TLS peer policy below in the same image.
        if (mode is "mixed" or "stream" or "legacy-stream") _strict = true;
        if (alpn && (!_strict || disabled)) throw new ArgumentException(label);
        if (_strict || disabled) StreamPolicy(disabled, packaged: true);
        if (!disabled)
        {
            if (_strict) Keys();
            foreach (var protocol in new[] { SslProtocols.Tls12, SslProtocols.Tls13 })
            {
                Exchange(protocol, "rsa", false, "valid");
                Exchange(protocol, "ec", true, "valid");
                Exchange(protocol, "rsa", true, "name");
                Exchange(protocol, "rsa", false, "root");
                Exchange(protocol, "rsa", false, "expired");
                Exchange(protocol, "rsa", true, "eku");
                if (alpn)
                {
                    Exchange(protocol, "rsa", false, "alpn");
                    Exchange(protocol, "ec", true, "unselected");
                    Exchange(protocol, "rsa", true, "disjoint");
                }
            }
        }
        Console.WriteLine($"PASS {label} {_checks} security checks");
        return _checks;
    }

    // Two real SslStreams in one AppContainer. No sockets, loopback exemptions,
    // network capability, external servers or changes to the system root store.
    private static void Exchange(SslProtocols protocol, string key, bool asyncIO, string scenario)
    {
        using var root = Read(scenario == "root" ? "other" : "root");
        using var leaf = Read(scenario switch
        {
            "expired" => "expired", "eku" => "client-only", _ => key + "-direct"
        });
        using var identity = WithKey(leaf, key);
        using var up = new RecordPipe();
        using var down = new RecordPipe();
        using var client = new SslStream(new Endpoint(down, up));
        using var server = new SslStream(new Endpoint(up, down));
        var options = Client(root, protocol);
        if (scenario == "name") options.TargetHost = "wrong.example.test";
        bool success = scenario is "valid" or "alpn" or "unselected";
        if (scenario is "alpn" or "unselected" or "disjoint")
            options.ApplicationProtocols = [SslApplicationProtocol.Http11, SslApplicationProtocol.Http2];
        var selected = scenario == "alpn" ? SslApplicationProtocol.Http2 : default;
        string label = $"{protocol} {key} {(asyncIO ? "async" : "sync")} {scenario}";
        byte[] payload = new byte[33001];
        for (int i = 0; i < payload.Length; i++) payload[i] = unchecked((byte)(i * 53 + 31));
        Exception? serverFailure = null;
        var worker = new Thread(() =>
        {
            try
            {
                var config = Server(identity, protocol);
                if (scenario == "alpn") config.ApplicationProtocols = [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11];
                if (scenario == "disjoint") config.ApplicationProtocols = [new SslApplicationProtocol("wind-test")];
                if (asyncIO) server.AuthenticateAsServerAsync(config).GetAwaiter().GetResult();
                else server.AuthenticateAsServer(config);
                if (!success) return;
                if (!server.IsAuthenticated || !server.IsServer || server.SslProtocol != protocol ||
                    server.NegotiatedApplicationProtocol != selected ||
                    server.TargetHostName != Host) throw new InvalidOperationException("Server " + label);
                Receive(server);
                Send(server);
                server.ShutdownAsync().GetAwaiter().GetResult();
            }
            catch (Exception e) { serverFailure = e; }
            finally { down.Dispose(); }
        }) { IsBackground = true };
        worker.Start();
        try
        {
            try
            {
                if (asyncIO) client.AuthenticateAsClientAsync(options).GetAwaiter().GetResult();
                else client.AuthenticateAsClient(options);
            }
            catch (AuthenticationException e) when (!success)
            {
                // A server can reject its own client-only identity before it
                // presents the certificate. For the remaining cases require
                // the specific client-side X.509 verification failure.
                if (_strict && scenario is not ("eku" or "disjoint"))
                {
                    const string marker = "certificate flags ";
                    int i = e.Message.IndexOf(marker, StringComparison.Ordinal);
                    int required = scenario switch { "name" => 4, "root" => 8, "expired" => 1, _ => 0 };
                    if (i < 0 || !e.Message.EndsWith(").", StringComparison.Ordinal) ||
                        !uint.TryParse(e.Message.AsSpan(i + marker.Length, e.Message.Length - i - marker.Length - 2), out uint flags) ||
                        (flags & required) == 0)
                        throw new InvalidOperationException("Missing certificate verification error " + label, e);
                }
                Check(!client.IsAuthenticated && !client.CanWrite, "rejected " + label + " " + e.Message);
                return;
            }
            if (!success) throw new InvalidOperationException("Accepted " + label);
            using var peer = client.RemoteCertificate;
            Check(client.IsAuthenticated && client.IsEncrypted && client.IsSigned && !client.IsServer &&
                  client.SslProtocol == protocol && (int)client.NegotiatedCipherSuite > 0 &&
                  client.NegotiatedApplicationProtocol == selected &&
                  peer != null && peer.GetRawCertData().AsSpan().SequenceEqual(leaf.RawData), label);
            Send(client);
            Receive(client);
            Check(client.ReadByte() == -1, "payload and close_notify " + label);
        }
        finally
        {
            up.Dispose();
            if (!worker.Join(30000)) throw new TimeoutException("TLS server " + label);
            if (scenario == "disjoint" && serverFailure is not AuthenticationException)
                throw new InvalidOperationException("Missing server ALPN rejection", serverFailure);
            if (serverFailure != null && (success || serverFailure is not (AuthenticationException or IOException)))
                throw new InvalidOperationException("Server " + label, serverFailure);
        }

        void Send(SslStream s)
        {
            if (asyncIO) s.WriteAsync(payload.AsMemory()).AsTask().GetAwaiter().GetResult();
            else s.Write(payload);
        }
        void Receive(SslStream s)
        {
            byte[] result = new byte[payload.Length];
            if (asyncIO) s.ReadExactlyAsync(result.AsMemory()).AsTask().GetAwaiter().GetResult();
            else s.ReadExactly(result);
            if (!result.AsSpan().SequenceEqual(payload)) throw new InvalidDataException("Payload " + label);
        }
    }

    private sealed class RecordPipe : IDisposable
    {
        private readonly Queue<byte[]> _queue = new();
        private int _consumed;
        private bool _closed;

        public void Dispose()
        {
            lock (_queue) { _closed = true; Monitor.PulseAll(_queue); }
        }
        public void Send(ReadOnlySpan<byte> bytes)
        {
            if (bytes.IsEmpty) return;
            lock (_queue)
            {
                if (_closed) throw new IOException("TLS pipe closed");
                _queue.Enqueue(bytes.ToArray());
                Monitor.PulseAll(_queue);
            }
        }
        public int Receive(Span<byte> dest)
        {
            if (dest.IsEmpty) return 0;
            lock (_queue)
            {
                while (_queue.Count == 0)
                {
                    if (_closed) return 0;
                    if (!Monitor.Wait(_queue, 20000)) throw new TimeoutException("TLS pipe read");
                }
                byte[] next = _queue.Peek();
                int n = Math.Min(997, Math.Min(dest.Length, next.Length - _consumed));
                next.AsSpan(_consumed, n).CopyTo(dest);
                _consumed += n;
                if (_consumed == next.Length) { _queue.Dequeue(); _consumed = 0; }
                return n;
            }
        }
    }

    private sealed class Endpoint(RecordPipe input, RecordPipe output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { } // Writes go straight to the peer's queue.
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => input.Receive(buffer.AsSpan(offset, count));
        public override void Write(byte[] buffer, int offset, int count) => output.Send(buffer.AsSpan(offset, count));
    }
}
