using System.Net;
using System.Net.Sockets;
using System.Text;

internal static class Program
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static async Task Main(string[] args)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string host = listener.LocalEndpoint.ToString()!;
        var address = new Uri("http://" + host + "/");
        if (args is ["--portable-contract"])
        {
            await RejectCallbacks(address);
            Check(!listener.Pending(), "transport connected despite a stream callback");
            Console.WriteLine("stream callbacks rejected before connecting");
            return;
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = true,
            MaxConnectionsPerServer = 1
        })
        {
            BaseAddress = address,
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        client.DefaultRequestHeaders.Add("X-Probe", "local");

        // Accept exactly once. All four requests must use this connection.
        var get = client.GetAsync("start?q=1", token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        using var stream = peer.GetStream();
        await Request(stream, host, "GET /start?q=1", token);
        await stream.WriteAsync("HTTP/1.1 302 Found\r\nLocation: /next\r\nX-Hop: first\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), token);
        await Request(stream, host, "GET /next", token);
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nX-Reply: second\r\nContent-Length: 4\r\n\r\nwind"u8.ToArray(), token);
        using (var response = await get)
        {
            Check(response.Version == HttpVersion.Version11 && response.StatusCode == HttpStatusCode.OK, "GET status");
            Check(!response.Headers.Contains("X-Hop") && response.Headers.GetValues("X-Reply").Single() == "second", "redirect headers");
            Check(await response.Content.ReadAsStringAsync(token) == "wind", "GET body");
        }
        Console.WriteLine("GET redirect and headers");

        byte[] payload = [0, 0x7f, 0x80, 0xff];
        using var content = new ByteArrayContent(payload);
        var post = client.PostAsync("echo", content, token);
        byte[] received = await Request(stream, host, "POST /echo", token, payload.Length);
        Check(received.SequenceEqual(payload), "POST request body");
        await stream.WriteAsync("HTTP/1.1 201 Created\r\nContent-Length: 4\r\n\r\n"u8.ToArray(), token);
        await stream.WriteAsync(received, token);
        using (var response = await post)
        {
            Check(response.StatusCode == HttpStatusCode.Created, "POST status");
            Check((await response.Content.ReadAsByteArrayAsync(token)).SequenceEqual(payload), "POST response body");
        }
        Console.WriteLine("binary POST and response");

        using var cancel = new CancellationTokenSource();
        var pending = client.GetAsync("wait", cancel.Token);
        await Request(stream, host, "GET /wait", token);
        cancel.Cancel();
        try
        {
            using var unexpected = await pending.WaitAsync(token);
            throw new InvalidOperationException("expected request cancellation");
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token && pending.IsCanceled) { }
        Check(!listener.Pending(), "unexpected extra connection");
        Console.WriteLine("connection reuse and cancellation");
    }

    private static async Task<byte[]> Request(NetworkStream stream, string host, string line, CancellationToken token, int length = 0)
    {
        byte[] bytes = new byte[4096];
        int used = 0, end;
        do
        {
            int n = await stream.ReadAsync(bytes.AsMemory(used), token);
            Check(n > 0, "incomplete request " + line);
            used += n;
            end = bytes.AsSpan(0, used).IndexOf("\r\n\r\n"u8);
        } while (end < 0);

        string head = Encoding.ASCII.GetString(bytes, 0, end + 2);
        Check(head.StartsWith(line + " HTTP/1.1\r\n", StringComparison.Ordinal), "request line " + line);
        Check(head.Contains("\r\nHost: " + host + "\r\n", StringComparison.OrdinalIgnoreCase), "host");
        Check(head.Contains("\r\nX-Probe: local\r\n", StringComparison.OrdinalIgnoreCase), "custom request header");
        if (length != 0)
            Check(head.Contains("\r\nContent-Length: " + length + "\r\n", StringComparison.OrdinalIgnoreCase), "content length");
        int total = end + 4 + length;
        Check(used <= total && total <= bytes.Length, "unexpected body");
        if (used < total) await stream.ReadExactlyAsync(bytes.AsMemory(used, total - used), token);
        return bytes.AsSpan(end + 4, length).ToArray();
    }

    private static async Task RejectCallbacks(Uri address)
    {
        foreach (bool connect in new[] { true, false })
        {
            var handler = new SocketsHttpHandler { UseProxy = false };
            if (connect) handler.ConnectCallback = (_, _) => throw new InvalidOperationException("callback invoked");
            else handler.PlaintextStreamFilter = (_, _) => throw new InvalidOperationException("filter invoked");
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
            try
            {
                using var unexpected = await client.GetAsync(address);
                throw new InvalidOperationException("expected unsupported stream callback");
            }
            catch (PlatformNotSupportedException) { }
        }
    }
}
