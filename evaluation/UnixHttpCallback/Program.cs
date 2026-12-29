using System.Net.Sockets;
using System.Text;

static void Check(bool value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!value) throw new InvalidOperationException("HTTP callback check failed at " + line);
}

static void Respond(Socket peer, string path, CancellationTokenSource cancel)
{
    using var stream = new NetworkStream(peer, ownsSocket: true);
    stream.ReadTimeout = 5000;
    stream.WriteTimeout = 5000;
    var bytes = new byte[4096];
    int count = 0;
    while (true)
    {
        Check(count < bytes.Length);
        int n = stream.Read(bytes, count, bytes.Length - count);
        Check(n > 0);
        count += n;
        if (count >= 4 && bytes[count - 4] == 13 && bytes[count - 3] == 10 &&
            bytes[count - 2] == 13 && bytes[count - 1] == 10) break;
    }
    string request = Encoding.ASCII.GetString(bytes, 0, count);
    Check(request.StartsWith("GET " + path + " HTTP/1.1\r\n", StringComparison.Ordinal));
    Check(request.Contains("\r\nHost: 127.0.0.1:0\r\n", StringComparison.OrdinalIgnoreCase));
    if (path == "/cancel")
    {
        cancel.Cancel();
        return;
    }
    string body = path == "/first?q=1"
        ? "Content-Length: 5\r\n\r\nfirst"
        : "Transfer-Encoding: chunked\r\n\r\n3\r\nsec\r\n3\r\nond\r\n0\r\n\r\n";
    var response = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\n" + body);
    stream.Write(response, 0, response.Length);
}

string socketPath = Path.Combine(Path.GetTempPath(), "wa-" + Guid.NewGuid().ToString("N") + ".sock");
using (var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
using (var cancel = new CancellationTokenSource())
{
    var endpoint = new UnixDomainSocketEndPoint(socketPath);
    listener.Bind(endpoint);
    listener.Listen(2);
    int calls = 0;
    Task peer = Task.CompletedTask;
    Socket? connected = null;
    var failure = new IOException("connection refused by callback");
    using var handler = new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectCallback = async (context, token) =>
        {
            ++calls;
            Check(context.DnsEndPoint.Host == "127.0.0.1" && context.DnsEndPoint.Port == 0);
            string path = context.InitialRequestMessage.RequestUri!.PathAndQuery;
            if (path == "/fail") throw failure;
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(endpoint, token);
                var accepted = listener.Accept();
                peer = Task.Run(() => Respond(accepted, path, cancel));
                connected = socket;
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };
    // Port zero has no TCP listener. The only transport is the private Unix socket.
    using var client = new HttpClient(handler)
    {
        BaseAddress = new Uri("http://127.0.0.1:0/"),
        Timeout = TimeSpan.FromSeconds(10)
    };
    Check(await client.GetStringAsync("first?q=1") == "first");
    await peer;
    Check(calls == 1 && !connected!.Connected);
    Check(await client.GetStringAsync("second") == "second");
    await peer;
    Check(calls == 2 && !connected!.Connected);
    Console.WriteLine("unix GET fixed and chunked");
    try
    {
        await client.GetAsync("cancel", cancel.Token);
        Check(false);
    }
    catch (OperationCanceledException e)
    {
        Check(cancel.IsCancellationRequested && e.CancellationToken == cancel.Token);
    }
    await peer;
    Check(calls == 3);
    Console.WriteLine("caller cancellation during response");
    try
    {
        await client.GetAsync("fail");
        Check(false);
    }
    catch (HttpRequestException e)
    {
        Check(ReferenceEquals(e.InnerException, failure));
    }
    Check(calls == 4);
    Console.WriteLine("callback failure preserved");
}
Check(!File.Exists(socketPath));
