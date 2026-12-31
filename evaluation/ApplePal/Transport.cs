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
    private static void Transport()
    {
        const SslProtocols protocol = SslProtocols.Tls12;
        Check(Dns.GetHostAddresses("localhost").Any(IPAddress.IsLoopback), "DNS localhost");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection
        {
            new Oid("1.3.6.1.5.5.7.3.1")
        }, false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using var identity = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
        using var anchor = X509CertificateLoader.LoadCertificate(identity.RawData);
        using var chain = new X509Chain { ChainPolicy = Offline(null) };
        Check(!chain.Build(anchor), "self-signed server must be rejected by system trust");
        chain.ChainPolicy = Offline(anchor);
        Check(chain.Build(anchor), "explicit root trust");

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
                AllowTlsResume = false
            }).GetAwaiter().GetResult();
            Check(stream.IsAuthenticated && stream.IsEncrypted && stream.SslProtocol == protocol, "server TLS handshake");
            using var reader = new StreamReader(stream);
            Check(reader.ReadLine() == "GET /pal HTTP/1.1", "request");
            while (reader.ReadLine() is { Length: > 0 }) { }
            stream.Write("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\nwind"u8);
            stream.Flush();
        });

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = protocol,
                CertificateChainPolicy = Offline(anchor),
                AllowTlsResume = false
            }
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        string response = http.GetStringAsync($"https://127.0.0.1:{port}/pal").GetAwaiter().GetResult();
        Check(response == "wind", "HTTPS response");
        server.GetAwaiter().GetResult();
        Console.WriteLine($"PASS DNS RSA X509 trust SslStream HttpClient {protocol}");
    }
}
