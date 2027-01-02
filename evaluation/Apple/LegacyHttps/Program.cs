using System.Net;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("__Internal")]
    private static extern unsafe int LegacyHttpsStart(byte* pem, int capacity, int* length);

    [DllImport("__Internal")]
    private static extern int LegacyHttpsServe(int expectRejection);

    [DllImport("__Internal")]
    private static extern void LegacyHttpsStop();

    private static unsafe int Start(string path)
    {
        byte[] pem = new byte[2048];
        int length = 0;
        int port;
        fixed (byte* bytes = pem)
            port = LegacyHttpsStart(bytes, pem.Length, &length);
        if (port is < 1 or > 65535 || length < 1 || length > pem.Length)
            throw new InvalidOperationException($"Server setup failed ({port})");
        File.WriteAllBytes(path, pem.AsSpan(0, length));
        return port;
    }

    private static void Exchange(HttpClient client, int port, bool reject)
    {
        string host = reject ? "127.0.0.1" : "localhost";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://{host}:{port}/legacy")
        {
            Version = HttpVersion.Version11,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };

        // curl drives the client on its transport thread. The native server
        // handles one socket on this thread under its own monotonic deadline.
        Task<HttpResponseMessage> pending = client.SendAsync(request);
        int server = LegacyHttpsServe(reject ? 1 : 0);
        try
        {
            using var response = pending.GetAwaiter().GetResult();
            if (reject || server != 1 || response.Version != HttpVersion.Version11 ||
                response.StatusCode != HttpStatusCode.OK ||
                response.Content.ReadAsStringAsync().GetAwaiter().GetResult() != "wind")
                throw new InvalidOperationException($"Unexpected HTTPS response from {host} (server {server})");
        }
        catch (HttpRequestException e)
        {
            if (!reject || server != 0 ||
                !e.Message.Contains("Common Name (CN) does not match", StringComparison.Ordinal))
                throw new InvalidOperationException($"{host} server={server} client={e.Message}", e);
            Console.WriteLine("PASS HTTPS 127.0.0.1 name mismatch, requests=0");
            return;
        }
        Console.WriteLine("PASS HTTPS localhost TLS 1.2 HTTP/1.1, requests=1");
    }

    private static void Run()
    {
        string directory = Directory.CreateTempSubdirectory("legacy-https-").FullName;
        try
        {
            string path = Path.Combine(directory, "root.pem");
            int port = Start(path);
            // curl caches the CA override at the first request in this process.
            Environment.SetEnvironmentVariable("DN2CPP_HTTP_CAINFO", path);
            Environment.SetEnvironmentVariable("NO_PROXY", "*");
            Environment.SetEnvironmentVariable("no_proxy", "*");
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            Exchange(client, port, false);
            Exchange(client, port, true);
        }
        finally
        {
            LegacyHttpsStop();
            Directory.Delete(directory, recursive: true);
        }
    }

    private static int Main()
    {
        try
        {
            Console.WriteLine($"Legacy HTTPS {RuntimeInformation.RuntimeIdentifier} {IntPtr.Size * 8} bit");
            Console.WriteLine($"OS {Environment.OSVersion.Version}");
            Run();
            Console.WriteLine("PASS Legacy HTTPS");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine($"FAIL Legacy HTTPS {e.GetType().Name} {e.Message}");
            return 1;
        }
    }
}
