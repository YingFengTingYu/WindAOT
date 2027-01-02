using System.Net;
using System.Net.Security;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using DnHttp;

if (args.Length != 4 || !ushort.TryParse(args[1], out ushort plain) || plain == 0 ||
    !ushort.TryParse(args[2], out ushort tls) || tls == 0)
    throw new ArgumentException("Run through Network/http_bridge.py.");
var dll = NativeLibrary.Load(Path.GetFullPath(args[0]));
NativeLibrary.SetDllImportResolver(typeof(DnHttpBackend).Assembly,
    (name, _, _) => name == "dn2cpp_http" ? dll : IntPtr.Zero);
string http = $"http://127.0.0.1:{plain}";
string https = $"https://127.0.0.1:{tls}";

// Keep a process MTA alive while the transport crosses thread-pool workers.
Marshal.ThrowExceptionForHR(RoInitialize(1));
try
{
    Run().GetAwaiter().GetResult();
}
finally
{
    RoUninitialize();
}

async Task Run()
{
    foreach (bool asyncSend in new[] { false, true })
    {
        async Task<HttpResponseMessage> Send(string url, Action<SslClientAuthenticationOptions>? configure = null,
                                             Action<HttpRequestMessage>? configureRequest = null)
        {
            using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false };
            configure?.Invoke(handler.SslOptions);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            configureRequest?.Invoke(request);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return asyncSend ? await DnHttpBackend.SendAsync(handler, request, timeout.Token)
                             : DnHttpBackend.Send(handler, request, timeout.Token);
        }

        foreach (var set in new Action<SslClientAuthenticationOptions>[] {
            o => o.RemoteCertificateValidationCallback = (_, _, _, _) => throw new Exception("Unexpected callback"),
            o => o.CertificateChainPolicy = new X509ChainPolicy(),
            o => o.CertificateRevocationCheckMode = X509RevocationMode.Online,
            o => o.TargetHost = "localhost"
        })
        {
            try
            {
                using var refused = await Send(http + "/unexpected", set);
                throw new Exception("Ignored custom certificate policy.");
            }
            catch (PlatformNotSupportedException ex) when (ex.Message.Contains("Custom TLS policies", StringComparison.Ordinal))
            {
                // A policy applies even when the first URL uses plain HTTP.
            }
        }
        using (var response = await Send(http + "/missing?q=test%20value"))
        {
            if (response.StatusCode != HttpStatusCode.NotFound || await response.Content.ReadAsStringAsync() != "abcdef")
                throw new Exception("Expected an ordinary HTTP error response with its body.");
        }
        // The loopback endpoint always returns HTTP/1.1, even to a 1.0 request.
        foreach (var policy in new[] { HttpVersionPolicy.RequestVersionOrHigher,
                                       HttpVersionPolicy.RequestVersionExact,
                                       HttpVersionPolicy.RequestVersionOrLower })
        {
            try
            {
                using var response = await Send(http + "/head", configureRequest: request =>
                {
                    request.Method = HttpMethod.Head;
                    request.Version = HttpVersion.Version10;
                    request.VersionPolicy = policy;
                });
                if (policy != HttpVersionPolicy.RequestVersionOrHigher ||
                    response.StatusCode != HttpStatusCode.OK || response.Version != HttpVersion.Version11)
                    throw new Exception($"HTTP/1.0 {policy} unexpectedly returned {response.Version}.");
            }
            catch (HttpRequestException ex) when (policy != HttpVersionPolicy.RequestVersionOrHigher &&
                ex.StatusCode is null && ex.Message.Contains("satisfy the request policy", StringComparison.Ordinal))
            {
                // Only the explicit version mismatch is an expected refusal.
            }
        }
        Console.WriteLine($"PASS {(asyncSend ? "SendAsync" : "Send")} HTTP/1.0 version policies against HTTP/1.1");
        try
        {
            using var rejected = await Send(https + "/unexpected");
            throw new Exception("Accepted an untrusted certificate.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null && ex.Message.Contains(args[3], StringComparison.Ordinal))
        {
            Console.WriteLine($"PASS {(asyncSend ? "SendAsync" : "Send")} policy, HTTP 404 and TLS rejection {args[3]}");
        }
    }
}

[DllImport("combase.dll")]
static extern int RoInitialize(int mode);
[DllImport("combase.dll")]
static extern void RoUninitialize();
