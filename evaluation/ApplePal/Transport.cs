using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static partial class Program
{
    private static X509ChainPolicy Offline(X509Certificate2? anchor)
    {
        var policy = new X509ChainPolicy
        {
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        };
        if (anchor != null)
        {
            policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            policy.CustomTrustStore.Add(anchor);
        }
        return policy;
    }

    // The server identity exists only in this process. Neither the trust store
    // nor certificate validation callbacks are changed for this test.
    private const string ServerName = "server.example.test";

    private static void Transport(bool mbed)
    {
        Check(Dns.GetHostAddresses("localhost").Any(IPAddress.IsLoopback), "DNS localhost");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(mbed ? "CN=" + ServerName : "CN=localhost",
            rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        if (mbed) names.AddDnsName(ServerName);
        else names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection
        {
            new Oid("1.3.6.1.5.5.7.3.1")
        }, false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (mbed)
        {
            using var caKey = RSA.Create(2048);
            var ca = new CertificateRequest("CN=ApplePal temporary CA", caKey,
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            ca.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            ca.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
            using var issuer = ca.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(2));
            using var root = X509CertificateLoader.LoadCertificate(issuer.RawData);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            using var leaf = request.Create(issuer, now.AddMinutes(-5), now.AddDays(1), new byte[] { 1 });
            using var server = leaf.CopyWithPrivateKey(rsa);
            using var verifier = new X509Chain { ChainPolicy = Offline(null) };
            try
            {
                _ = verifier.Build(leaf);
                throw new InvalidOperationException("Mbed TLS accepted a system trust policy");
            }
            catch (PlatformNotSupportedException) { }
            verifier.ChainPolicy = Offline(root);
            Check(verifier.Build(leaf) && verifier.ChainElements.Count == 2 &&
                verifier.ChainElements[1].Certificate.RawData.AsSpan().SequenceEqual(root.RawData), "issued leaf");
            Https(server, root, SslProtocols.Tls12, ServerName);
            Https(server, root, SslProtocols.Tls13, ServerName);
            return;
        }
        using var identity = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
        using var anchor = X509CertificateLoader.LoadCertificate(identity.RawData);
        using var chain = new X509Chain { ChainPolicy = Offline(null) };
        Check(!chain.Build(anchor), "self-signed server must be rejected by system trust");
        chain.ChainPolicy = Offline(anchor);
        Check(chain.Build(anchor), "explicit root trust");
        Https(identity, anchor, SslProtocols.Tls12, null);
    }

    private static void Https(X509Certificate2 identity, X509Certificate2 anchor, SslProtocols protocol, string? dns)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        Task server = Task.Run(() =>
        {
            using TcpClient peer = listener.AcceptTcpClient();
            peer.ReceiveTimeout = peer.SendTimeout = 10000;
            using var stream = new SslStream(peer.GetStream());
            stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = identity,
                EnabledSslProtocols = protocol,
                AllowRenegotiation = false,
                AllowTlsResume = false
            }).GetAwaiter().GetResult();
            Check(stream.IsAuthenticated && stream.IsEncrypted && stream.SslProtocol == protocol, "server TLS handshake");
            if (dns != null) Check(stream.TargetHostName == dns, "server SNI");
            using var reader = new StreamReader(stream);
            Check(reader.ReadLine() == "GET /pal HTTP/1.1", "request");
            while (reader.ReadLine() is { Length: > 0 }) { }
            stream.Write("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\nwind"u8);
            stream.Flush();
            if (dns != null) stream.ShutdownAsync().GetAwaiter().GetResult();
        });

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = protocol,
                CertificateChainPolicy = Offline(anchor),
                AllowRenegotiation = false,
                AllowTlsResume = false
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        // SocketsHttpHandler uses the explicit Host header for SNI and
        // certificate checks. The TCP destination stays on loopback.
        if (dns != null) http.DefaultRequestHeaders.Host = dns;
        string response = http.GetStringAsync($"https://127.0.0.1:{port}/pal").GetAwaiter().GetResult();
        Check(response == "wind", "HTTPS response");
        server.GetAwaiter().GetResult();
        Console.WriteLine($"PASS DNS RSA X509 trust SslStream HttpClient {protocol}");
    }
}
