using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

// Intended for --portable-http --tls-provider disabled. The local test
// service records every connection independently, including redirect hops.
if (args.Length != 1 || !ushort.TryParse(args[0], out ushort port) || port == 0) return 1;
string plain = $"http://127.0.0.1:{port}";
string tls = $"https://127.0.0.1:{port}";
using var handler = new SocketsHttpHandler { UseProxy = false };
using var client = new HttpClient(handler);
if (client.GetStringAsync(plain + "/plain").GetAwaiter().GetResult() != "ready") return 2;
Console.WriteLine("PASS plain HTTP");

void Reject(string url, string reason, Action<SslClientAuthenticationOptions>? set = null)
{
    using var transport = new SocketsHttpHandler { UseProxy = false };
    set?.Invoke(transport.SslOptions);
    using var http = new HttpClient(transport);
    try { http.GetStringAsync(url).GetAwaiter().GetResult(); }
    catch (Exception e) when (e is HttpRequestException or PlatformNotSupportedException)
    {
        if (!string.IsNullOrEmpty(reason) && !e.ToString().Contains(reason, StringComparison.OrdinalIgnoreCase)) throw;
        Console.WriteLine("PASS " + e.Message);
        return;
    }
    throw new Exception("Unexpected request success");
}

Reject(tls + "/direct", "HTTPS is unavailable");
Reject(plain + "/redirect", "");
Reject(plain + "/custom", "Custom TLS policies", o => o.CertificateChainPolicy = new X509ChainPolicy());
Reject(tls + "/revocation", "Custom TLS policies", o => o.CertificateRevocationCheckMode = X509RevocationMode.Online);
Reject(tls + "/callback", "Custom TLS policies", o => o.RemoteCertificateValidationCallback = (_, _, _, _) =>
    throw new InvalidOperationException("Unexpected callback"));
return 0;
