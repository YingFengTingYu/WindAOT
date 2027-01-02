using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

// Keep the platform certificate loader out of the curl-only legacy probe.
if (args is not ["plain" or "tls" or "name", var service, var anchor] ||
    !ushort.TryParse(service, out ushort port) || port == 0) return 1;
bool tls = args[0] != "plain";
using var root = anchor == "-" ? null : X509CertificateLoader.LoadCertificateFromFile(anchor);
using var handler = new SocketsHttpHandler { UseProxy = false };
if (tls)
{
    var policy = new X509ChainPolicy
    {
        RevocationMode = X509RevocationMode.NoCheck,
        DisableCertificateDownloads = true
    };
    if (root != null)
    {
        policy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        policy.CustomTrustStore.Add(root);
    }
    handler.SslOptions = new SslClientAuthenticationOptions
    {
        AllowRenegotiation = false,
        AllowTlsResume = false,
        CertificateChainPolicy = policy,
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
    };
}
using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
// SNI and certificate name follow Host. The connection stays on loopback.
http.DefaultRequestHeaders.Host = args[0] == "name" ? "mismatch.example.test" : "localhost";
string uri = (tls ? "https" : "http") + $"://127.0.0.1:{port}/verified";
try
{
    return VerifyHttp2.Send(http, uri);
}
catch (HttpRequestException e) when (e.InnerException is AuthenticationException or PlatformNotSupportedException)
{
    Console.WriteLine($"REJECT {e.InnerException.GetType().Name} {e.InnerException.Message}");
    return 3;
}
