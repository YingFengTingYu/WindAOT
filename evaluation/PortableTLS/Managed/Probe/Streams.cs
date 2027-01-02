using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static partial class Program
{
    private const string Host = "server.example.test";

    private static SslClientAuthenticationOptions Client(X509Certificate2 root, SslProtocols protocols) => new()
    {
        TargetHost = Host, CertificateChainPolicy = Offline(root),
        EnabledSslProtocols = protocols, AllowRenegotiation = false, AllowTlsResume = false,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck
    };

    private static SslServerAuthenticationOptions Server(X509Certificate2 cert, SslProtocols protocols) => new()
    {
        ServerCertificate = cert, EnabledSslProtocols = protocols,
        AllowRenegotiation = false, AllowTlsResume = false,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck
    };

    private static void StreamPolicy(bool disabled)
    {
        if (!_strict && !disabled) throw new ArgumentException("Expected an opt-in or disabled target.");
        using var root = Read("root");
        using var transport = new MemoryStream();
        void Reject(string name, Action<SslClientAuthenticationOptions> change)
        {
            using var s = new SslStream(transport, leaveInnerStreamOpen: true);
            var options = Client(root, SslProtocols.Tls12);
            change(options);
            ExpectUnsupported(() => s.AuthenticateAsClient(options), name);
            Check(!s.IsAuthenticated && !s.CanWrite && transport.Length == 0, "no transport writes");
        }
        if (disabled)
        {
            Reject("disabled client", _ => { });
            using var server = new SslStream(transport, true);
            ExpectUnsupported(() => server.AuthenticateAsServer(Server(root, SslProtocols.Tls12)), "disabled server");
            return;
        }
        Reject("system trust", o => o.CertificateChainPolicy = null);
        Reject("empty root set", o => o.CertificateChainPolicy!.CustomTrustStore.Clear());
        Reject("online revocation", o => o.CertificateChainPolicy!.RevocationMode = X509RevocationMode.Online);
        Reject("offline revocation", o => o.CertificateRevocationCheckMode = X509RevocationMode.Offline);
        Reject("implicit protocols", o => o.EnabledSslProtocols = SslProtocols.None);
        Reject("ignored errors", o => o.CertificateChainPolicy!.VerificationFlags = X509VerificationFlags.AllFlags);
        Reject("certificate callbacks", o => o.RemoteCertificateValidationCallback = (_, _, _, _) =>
            throw new InvalidOperationException("callback invoked"));
        Reject("resumption", o => o.AllowTlsResume = true);
        Reject("renegotiation", o => o.AllowRenegotiation = true);
        Reject("ALPN", o => o.ApplicationProtocols = [SslApplicationProtocol.Http2]);
        Reject("IP identity", o => o.TargetHost = "127.0.0.1");
        Reject("no target host", o => o.TargetHost = "");
        using (var server = new SslStream(transport, true))
        {
            var options = Server(root, SslProtocols.Tls13);
            options.ClientCertificateRequired = true;
            ExpectUnsupported(() => server.AuthenticateAsServer(options), "client authentication");
        }
        using (var canceled = new SslStream(transport, true))
        {
            bool caught = false;
            try { canceled.AuthenticateAsClientAsync(Client(root, SslProtocols.Tls13), new CancellationToken(true)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { caught = true; }
            Check(caught && !canceled.IsAuthenticated && transport.Length == 0, "cancel before handshake");
        }
        Check(transport.CanRead, "leaveOpen");
    }

    private static X509Certificate2 WithKey(X509Certificate2 cert, string algorithm)
    {
        byte[] bytes = FileBytes(algorithm + ".pk8");
        try
        {
            using AsymmetricAlgorithm key = algorithm == "rsa" ? RSA.Create() : ECDsa.Create();
            key.ImportPkcs8PrivateKey(bytes, out int n);
            if (n != bytes.Length) throw new InvalidDataException("test PKCS8 length");
            var copy = key is RSA rsa ? cert.CopyWithPrivateKey(rsa) : cert.CopyWithPrivateKey((ECDsa)key);
            if (_strict || !OperatingSystem.IsWindows()) return copy;
            // Schannel requires a key container. Do not install a trust root
            // or request PersistKeySet. Disposal removes the temporary key.
            using (copy)
            {
                byte[] pfx = copy.Export(X509ContentType.Pkcs12);
                try { return X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet); }
                finally { CryptographicOperations.ZeroMemory(pfx); }
            }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static void Keys()
    {
        foreach (var name in new[] { "rsa", "ec" })
        {
            using var leaf = Read(name + "-direct");
            using var identity = WithKey(leaf, name);
            using AsymmetricAlgorithm? key = (AsymmetricAlgorithm?)identity.GetRSAPrivateKey() ?? identity.GetECDsaPrivateKey();
            Check(key != null && (key is RSA) == (name == "rsa"), name + " identity");
            byte[] data = key!.ExportPkcs8PrivateKey();
            try
            {
                using AsymmetricAlgorithm copy = name == "rsa" ? RSA.Create() : ECDsa.Create();
                Console.Error.WriteLine(name + " PKCS8 length " + data.Length);
                copy.ImportPkcs8PrivateKey(data, out int n);
                Check(n == data.Length && copy.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(
                    leaf.PublicKey.ExportSubjectPublicKeyInfo()), name + " key round trip");
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
    }

    private static void Wire(string[] args)
    {
        // stdin and stdout carry binary TLS records only. The runner connects
        // the two processes directly so no ports, network or installed CA are used.
        bool server = args[2] == "server", useAsync = args[6] == "async";
        string kind = args[3], scenario = args[5];
        var protocols = args[4] == "12" ? SslProtocols.Tls12 : SslProtocols.Tls13;
        bool reject = scenario is "name" or "root" or "expired" or "eku";
        using var root = Read(scenario == "root" ? "other" : "root");
        using var leaf = Read(scenario switch { "expired" => "expired", "eku" => "client-only", _ => kind + "-direct" });
        using var identity = server ? WithKey(leaf, kind) : null;
        using var transport = new Duplex(args.Length == 8 && args[7] == "hex");
        using var ssl = new SslStream(transport, true);
        Check(!ssl.IsAuthenticated && !ssl.CanWrite, "before handshake");
        try
        {
            if (server)
            {
                var options = Server(identity!, protocols);
                if (useAsync) ssl.AuthenticateAsServerAsync(options).GetAwaiter().GetResult();
                else ssl.AuthenticateAsServer(options);
            }
            else
            {
                var options = Client(root, protocols);
                if (scenario == "name") options.TargetHost = "other.example.test";
                if (useAsync) ssl.AuthenticateAsClientAsync(options).GetAwaiter().GetResult();
                else ssl.AuthenticateAsClient(options);
            }
        }
        catch (AuthenticationException e) when (reject && !server)
        {
            Check(!ssl.IsAuthenticated && !ssl.CanWrite, "certificate rejected " + scenario + " " + e.Message);
            return;
        }
        catch (IOException) when (!server && !_strict && scenario == "eku" &&
            protocols == SslProtocols.Tls13 && OperatingSystem.IsMacOS())
        {
            // Network.framework can report transport EOF before its alert
            // callback. The harness must also see the Mbed server's explicit
            // handshake failure. This is not a client certificate diagnosis.
            Check(!ssl.IsAuthenticated && !ssl.CanWrite, "client transport ended during handshake");
            return;
        }
        catch (Exception e) when (reject && server && e is AuthenticationException or IOException)
        {
            Check(!ssl.IsAuthenticated && !ssl.CanWrite, "peer ended handshake " + e.Message);
            return;
        }
        if (reject)
        {
            if (!server) throw new InvalidOperationException("Accepted invalid certificate");
            try { Check(ssl.ReadByte() == -1, "peer closed"); }
            catch (IOException) { Check(true, "peer rejected"); }
            return;
        }
        Check(ssl.IsAuthenticated && ssl.IsEncrypted && ssl.IsSigned && ssl.IsServer == server &&
            !ssl.IsMutuallyAuthenticated && ssl.CanRead && ssl.CanWrite, "authenticated");
        Check(ssl.SslProtocol == protocols && (int)ssl.NegotiatedCipherSuite > 0, "negotiated TLS " + args[4]);
        Check(ssl.TargetHostName == Host, "SNI");
        using var peer = ssl.RemoteCertificate;
        Check(server ? peer == null && ssl.LocalCertificate != null :
            peer != null && peer.GetRawCertData().AsSpan().SequenceEqual(leaf.RawData), "peer identity");
        byte[] data = new byte[35119];
        for (int i = 0; i < data.Length; i++) data[i] = unchecked((byte)(i * 31 + 17));
        void Send()
        {
            if (useAsync) ssl.WriteAsync(data.AsMemory()).AsTask().GetAwaiter().GetResult();
            else ssl.Write(data.AsSpan());
            ssl.Flush();
        }
        void Receive()
        {
            byte[] received = new byte[data.Length];
            int offset = 0;
            while (offset < received.Length)
            {
                int n = useAsync ? ssl.ReadAsync(received.AsMemory(offset)).AsTask().GetAwaiter().GetResult()
                    : ssl.Read(received, offset, received.Length - offset);
                if (n == 0) throw new EndOfStreamException("missing TLS application data");
                offset += n;
            }
            Check(data.AsSpan().SequenceEqual(received), "complete payload");
        }
        if (server) { Receive(); Send(); }
        else { Send(); Receive(); }
        if (scenario == "truncate")
        {
            if (server) return;
            try { ssl.ReadByte(); }
            catch (IOException) { Check(!ssl.IsAuthenticated, "truncation rejected"); return; }
            throw new InvalidOperationException("accepted truncated TLS");
        }
        if (!server) ssl.ShutdownAsync().GetAwaiter().GetResult();
        Check(ssl.ReadByte() == -1, "close_notify");
        if (server) ssl.ShutdownAsync().GetAwaiter().GetResult();
        Check(!ssl.CanWrite, "shutdown");
    }

    private sealed class Duplex(bool hex) : Stream
    {
        // Android's ConsolePal rejects stdin and sends stdout to logcat.
        // The emulator's shell test host provides two real binary pipes.
        private readonly Stream _in = OperatingSystem.IsAndroid()
            ? new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(0, false), FileAccess.Read, 1)
            : Console.OpenStandardInput();
        private readonly Stream _out = OperatingSystem.IsAndroid()
            ? new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(1, false), FileAccess.Write, 1)
            : Console.OpenStandardOutput();
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long o, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long n) => throw new NotSupportedException();
        public override void Flush() => _out.Flush();
        // Windows adb shell can convert LF and treat 0x1A as EOF even with
        // -T. In that mode only, encode the transport bytes on both sides.
        private static byte[] Encode(ReadOnlySpan<byte> bytes) =>
            System.Text.Encoding.ASCII.GetBytes(Convert.ToHexString(bytes));
        private static int Decode(byte[] wire, int n, Span<byte> dst)
        {
            if ((n & 1) != 0) throw new EndOfStreamException("truncated transport encoding");
            Convert.FromHexString(System.Text.Encoding.ASCII.GetString(wire, 0, n)).AsSpan().CopyTo(dst);
            return n / 2;
        }
        public override int Read(byte[] b, int i, int n)
        {
            n = Math.Min(n, 257);
            if (!hex) return _in.Read(b, i, n);
            byte[] wire = new byte[2 * n];
            int count = _in.Read(wire, 0, wire.Length);
            if ((count & 1) != 0) count += _in.Read(wire, count, 1);
            return Decode(wire, count, b.AsSpan(i, n));
        }
        public override void Write(byte[] b, int i, int n)
        {
            if (hex) _out.Write(Encode(b.AsSpan(i, n)));
            else _out.Write(b, i, n);
        }
        private async ValueTask<int> ReadEncoded(Memory<byte> b, CancellationToken t)
        {
            byte[] wire = new byte[2 * Math.Min(b.Length, 257)];
            int n = await _in.ReadAsync(wire.AsMemory(), t);
            if ((n & 1) != 0) n += await _in.ReadAsync(wire.AsMemory(n, 1), t);
            return Decode(wire, n, b.Span);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken t = default) =>
            hex ? ReadEncoded(b, t) : _in.ReadAsync(b[..Math.Min(b.Length, 257)], t);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken t = default) =>
            _out.WriteAsync(hex ? Encode(b.Span) : b, t);
        protected override void Dispose(bool disposing)
        {
            if (disposing) { _in.Dispose(); _out.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
