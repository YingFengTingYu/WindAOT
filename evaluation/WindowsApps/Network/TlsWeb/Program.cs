using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

if (args.Length != 1 || args[0] is not ("example12" or "example13" or "apple12" or "apple13"))
{
    Console.Error.WriteLine("Expected example12, example13, apple12 or apple13.");
    return 2;
}

bool apple = args[0] is "apple12" or "apple13";
string host = apple ? "captive.apple.com" : "example.com";
string target = apple ? "/hotspot-detect.html" : "/";
SslProtocols protocol = args[0] is "apple12" or "example12" ? SslProtocols.Tls12 : SslProtocols.Tls13;
string stage = "root";
try
{
    string digest = apple ? "cb3ccbb76031e5e0138f8dd39a23f9de47ffc35e43c1144cea27d46a5ab1cb5f"
                          : "c32ffd9f46f936d16c3673990959434b9ad60aafbb9e7cf33654f144cc1ba143";
    byte[] der = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "tls-web", apple ? "apple.der" : "example.der"));
    if (!SHA256.HashData(der).AsSpan().SequenceEqual(Convert.FromHexString(digest)))
        throw new CryptographicException("Unexpected trust anchor.");
    using var root = X509CertificateLoader.LoadCertificate(der);
    var policy = new X509ChainPolicy
    {
        TrustMode = X509ChainTrustMode.CustomRootTrust,
        RevocationMode = X509RevocationMode.NoCheck,
        DisableCertificateDownloads = true
    };
    policy.CustomTrustStore.Add(root);
    var options = new SslClientAuthenticationOptions
    {
        TargetHost = host,
        EnabledSslProtocols = protocol,
        ApplicationProtocols = [SslApplicationProtocol.Http11],
        CertificateChainPolicy = policy,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        AllowRenegotiation = false,
        AllowTlsResume = false
    };

    stage = "connect";
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    CancellationToken token = deadline.Token;
    using var client = new TcpClient();
    await client.ConnectAsync(host, 443, token);
    Console.WriteLine("TCP connected");

    stage = "authenticate";
    using var tls = new SslStream(client.GetStream());
    await tls.AuthenticateAsClientAsync(options, token);
    if (!tls.IsAuthenticated || !tls.IsEncrypted || tls.IsServer || tls.SslProtocol != protocol ||
        tls.RemoteCertificate is null || tls.NegotiatedApplicationProtocol != SslApplicationProtocol.Http11)
        throw new AuthenticationException("Unexpected TLS session.");
    Console.WriteLine("TLS authenticated, ALPN http/1.1");

    stage = "write";
    byte[] request = Encoding.ASCII.GetBytes($"HEAD {target} HTTP/1.1\r\nHost: {host}\r\nConnection: close\r\n\r\n");
    await tls.WriteAsync(request.AsMemory(), token);
    stage = "headers";
    await CheckHeaders(tls, token);
    Console.WriteLine($"PASS {args[0]} HEAD HTTP/1.1 200");
    return 0;
}
catch (Exception error)
{
    // Exception messages can include the host, local file paths or certificate details.
    Console.Error.WriteLine($"FAIL {stage} {error.GetType().Name} 0x{error.HResult:X8}");
    return 1;
}

static async Task CheckHeaders(SslStream tls, CancellationToken token)
{
    byte[] buffer = new byte[16384];
    int used = 0;
    while (used < buffer.Length)
    {
        int n = await tls.ReadAsync(buffer.AsMemory(used), token);
        if (n == 0) throw new EndOfStreamException();
        int first = Math.Max(0, used - 3);
        used += n;
        for (int i = first; i <= used - 4; i++)
        {
            if (buffer[i] != 13 || buffer[i + 1] != 10 || buffer[i + 2] != 13 || buffer[i + 3] != 10)
                continue;
            if (i + 4 != used) throw new InvalidDataException("Unexpected body after HEAD.");
            string[] lines = Encoding.ASCII.GetString(buffer, 0, i).Split("\r\n", StringSplitOptions.None);
            if (!lines[0].StartsWith("HTTP/1.1 200 ", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected HTTP status.");
            for (int j = 1; j < lines.Length; j++)
            {
                string line = lines[j];
                if ((line.StartsWith("Date:", StringComparison.OrdinalIgnoreCase) ||
                     line.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase)) &&
                    line[(line.IndexOf(':') + 1)..].Trim().Length != 0)
                    return;
            }
            throw new InvalidDataException("Expected Date or Content-Type.");
        }
    }
    throw new InvalidDataException("Response headers too large.");
}
