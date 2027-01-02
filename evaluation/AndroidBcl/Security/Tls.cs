using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;

internal static partial class Program
{
    private static void Run(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Expected a fixture directory.");
        directory = args[0];
        using var root = Load("root");
        using var leaf = Load("rsa-direct");
        using var key = RSA.Create();
        Import(key, "rsa");
#if SCHANNEL_REFERENCE
        // Windows Schannel requires a temporary user key container. Use the
        // same non-persistent import as the PortableTLS Windows reference.
        using var source = leaf.CopyWithPrivateKey(key);
        byte[] pfx = source.Export(X509ContentType.Pkcs12);
        X509Certificate2 imported;
        try { imported = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
        using var cert = imported;
#else
        using var cert = leaf.CopyWithPrivateKey(key);
#endif
        Exchange(cert, root, false).GetAwaiter().GetResult();
        Exchange(cert, root, true).GetAwaiter().GetResult();
    }

    private static async Task Exchange(X509Certificate2 cert, X509Certificate2 root, bool wrongName)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var a = Channel.CreateUnbounded<byte[]>();
        var b = Channel.CreateUnbounded<byte[]>();
        using var left = new Wire(a.Reader, b.Writer);
        using var right = new Wire(b.Reader, a.Writer);
        using var server = new SslStream(right);
        using var client = new SslStream(left);
        var serverAuth = server.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
        {
            ServerCertificate = cert,
            EnabledSslProtocols = SslProtocols.Tls12,
            AllowTlsResume = false,
            AllowRenegotiation = false,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        }, token);
        var clientAuth = client.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = wrongName ? "other.example.test" : "server.example.test",
            CertificateChainPolicy = Offline(root),
            EnabledSslProtocols = SslProtocols.Tls12,
            AllowTlsResume = false,
            AllowRenegotiation = false,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck
        }, token);

        if (wrongName)
        {
            bool rejected = false;
            try { await clientAuth; }
            catch (AuthenticationException) { rejected = true; }
            left.Close();
            try { await serverAuth; }
            catch (AuthenticationException) { }
            catch (IOException) { }
            Check(rejected && !client.IsAuthenticated, "wrong DNS name rejected");
            return;
        }
        Task first = await Task.WhenAny(clientAuth, serverAuth);
        await first;
        await Task.WhenAll(clientAuth, serverAuth);
        Check(client.IsAuthenticated && server.IsAuthenticated && client.IsEncrypted && server.IsEncrypted &&
              client.SslProtocol == SslProtocols.Tls12 && server.SslProtocol == SslProtocols.Tls12,
              "TLS 1.2 handshake");
        Check(client.RemoteCertificate?.GetRawCertData().AsSpan().SequenceEqual(cert.RawData) == true,
              "server certificate DER");

        byte[] payload = "Android SSL stream"u8.ToArray();
        byte[] received = new byte[payload.Length];
        await client.WriteAsync(payload, token);
        await server.ReadExactlyAsync(received, token);
        Check(received.AsSpan().SequenceEqual(payload), "client to server");
        Array.Reverse(payload);
        await server.WriteAsync(payload, token);
        await client.ReadExactlyAsync(received, token);
        Check(received.AsSpan().SequenceEqual(payload), "server to client");
    }

    // Both directions carry real TLS records in memory. No socket or validation callback.
    private sealed class Wire(ChannelReader<byte[]> input, ChannelWriter<byte[]> output) : Stream
    {
        private ReadOnlyMemory<byte> pending;
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long n, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long length) => throw new NotSupportedException();
        public override void Flush() { }
        public override int Read(byte[] b, int i, int n) => ReadAsync(b.AsMemory(i, n)).AsTask().GetAwaiter().GetResult();
        public override void Write(byte[] b, int i, int n) => WriteAsync(b.AsMemory(i, n)).AsTask().GetAwaiter().GetResult();
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, CancellationToken token = default) =>
            bytes.IsEmpty ? ValueTask.CompletedTask : output.WriteAsync(bytes.ToArray(), token);
        public override async ValueTask<int> ReadAsync(Memory<byte> bytes, CancellationToken token = default)
        {
            while (pending.IsEmpty)
            {
                if (!await input.WaitToReadAsync(token)) return 0;
                if (input.TryRead(out var block)) pending = block;
            }
            int n = Math.Min(bytes.Length, pending.Length);
            pending[..n].CopyTo(bytes);
            pending = pending[n..];
            return n;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) output.TryComplete();
            base.Dispose(disposing);
        }
    }
}
