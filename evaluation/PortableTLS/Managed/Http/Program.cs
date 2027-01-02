using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

// A separate process for each trust configuration. Only loopback addresses
// are accepted. The server verifies the SNI, path and number of requests.
if (args is ["--verify-https" or "--verify-h2", "localhost" or "127.0.0.1", var service] &&
    ushort.TryParse(service, out ushort tlsPort) && tlsPort != 0)
{
    using var transport = new SocketsHttpHandler { UseProxy = false };
    using var http = new HttpClient(transport) { Timeout = TimeSpan.FromSeconds(10) };
    try
    {
        string uri = $"https://{args[1]}:{tlsPort}/verified";
        if (args[0] == "--verify-h2")
        {
            // Exceed the default HTTP/2 flow control window in both directions.
            byte[] bytes = new byte[98317];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = unchecked((byte)(i * 31 + 17));
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Version = System.Net.HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Content = new ByteArrayContent(bytes)
            };
            using var reply = http.SendAsync(request).GetAwaiter().GetResult();
            if (reply.Version != System.Net.HttpVersion.Version20 || reply.StatusCode != System.Net.HttpStatusCode.OK)
                return 2;
            Array.Reverse(bytes);
            if (!reply.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult().AsSpan().SequenceEqual(bytes)) return 2;
            Console.WriteLine("PASS verified HTTP/2");
            return 0;
        }
        string body = http.GetStringAsync(uri).GetAwaiter().GetResult();
        if (body != "verified") return 2;
        Console.WriteLine("PASS verified HTTPS");
        return 0;
    }
    catch (HttpRequestException e)
    {
        Console.WriteLine("REJECT " + e.Message);
        return 3;
    }
}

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
