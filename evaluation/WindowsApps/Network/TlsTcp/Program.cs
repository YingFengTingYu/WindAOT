using System;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

// The server and its private key remain in the test harness. Only a temporary
// public root is passed to this process. No global trust-store changes.
int port = int.Parse(args[0]);
using var root = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(args[1]));
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
var token = timeout.Token;
foreach (bool useAsync in new[] { false, true })
{
    using var client = new TcpClient();
    if (useAsync) await client.ConnectAsync(IPAddress.Loopback, port, token);
    else client.Connect(IPAddress.Loopback, port);
    using var tls = new SslStream(client.GetStream());
    var policy = new X509ChainPolicy
    {
        TrustMode = X509ChainTrustMode.CustomRootTrust,
        RevocationMode = X509RevocationMode.NoCheck,
        DisableCertificateDownloads = true
    };
    policy.CustomTrustStore.Add(root);
    var options = new SslClientAuthenticationOptions
    {
        TargetHost = "server.example.test",
        ApplicationProtocols = [new SslApplicationProtocol("unselected"), new SslApplicationProtocol("wind-echo/1")],
        CertificateChainPolicy = policy,
        EnabledSslProtocols = useAsync ? SslProtocols.Tls13 : SslProtocols.Tls12,
        AllowRenegotiation = false,
        AllowTlsResume = false,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck
    };
    if (useAsync) await tls.AuthenticateAsClientAsync(options, token);
    else tls.AuthenticateAsClient(options);
    if (!tls.IsAuthenticated || !tls.IsEncrypted || tls.SslProtocol != options.EnabledSslProtocols)
        throw new Exception("Missing authenticated TLS session.");
    if (tls.NegotiatedApplicationProtocol != new SslApplicationProtocol("wind-echo/1"))
        throw new Exception("Missing negotiated echo protocol.");
    byte[] data = new byte[33001], echo = new byte[data.Length];
    for (int i = 0; i < data.Length; ++i) data[i] = (byte)(53 * i + 31);
    if (useAsync) await tls.WriteAsync(data.AsMemory(), token);
    else tls.Write(data, 0, data.Length);
    int offset = 0;
    while (offset < echo.Length)
    {
        int n = useAsync ? await tls.ReadAsync(echo.AsMemory(offset), token)
                         : tls.Read(echo, offset, echo.Length - offset);
        if (n == 0) throw new Exception("Truncated TLS response.");
        offset += n;
    }
    for (int i = 0; i < data.Length; ++i)
        if (data[i] != echo[i]) throw new Exception("TLS echo mismatch.");
    await tls.ShutdownAsync();
}
Console.WriteLine("PASS SslStream over TcpClient, TLS 1.2 sync and TLS 1.3 async");
return args.Length == 3 && args[2] == "--verify-exit" ? 73 : 0;
