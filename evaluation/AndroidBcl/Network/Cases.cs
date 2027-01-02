using System.Net;
using System.Net.Sockets;
using System.Text;

internal static class Cases
{
    public static async Task<int> Run(Action<string> report)
    {
        int failures = 0;
#if NETPROBE_All || NETPROBE_Dns
        failures += await Check("Dns", Names, report);
#endif
#if NETPROBE_All || NETPROBE_Udp
        failures += await Check("Udp", Datagram, report);
#endif
#if NETPROBE_All || NETPROBE_Tcp
        failures += await Check("Tcp", Stream, report);
#endif
#if NETPROBE_All || NETPROBE_Http
        failures += await Check("Http", token => Http(
            new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }, token), report);
#endif
#if NETPROBE_All || NETPROBE_SocketsHttp
        failures += await Check("SocketsHttp", token => Http(
            new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }, token), report);
#endif
        report(failures == 0 ? "PASS Network" : "FAIL Network");
        return failures == 0 ? 0 : 1;
    }

    private static async Task<int> Check(string name, Func<CancellationToken, Task> probe, Action<string> report)
    {
        report("START " + name);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await probe(deadline.Token).WaitAsync(deadline.Token);
            report("PASS " + name);
            return 0;
        }
        catch (Exception error)
        {
            report("FAIL " + name);
            for (Exception? ex = error; ex != null; ex = ex.InnerException)
                report(ex.GetType().Name + " " + ex.HResult +
                    (ex is SocketException socket ? " socket=" + socket.ErrorCode : ""));
            return 1;
        }
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException();
    }

#if NETPROBE_All || NETPROBE_Dns
    private static async Task Names(CancellationToken token)
    {
        Require(Dns.GetHostName().Length > 0);
        IPAddress[] sync = Dns.GetHostAddresses("localhost", AddressFamily.InterNetwork);
        Require(sync.Contains(IPAddress.Loopback));
        IPAddress[] addresses = await Dns.GetHostAddressesAsync("localhost", AddressFamily.InterNetwork, token);
        Require(addresses.Contains(IPAddress.Loopback));
        IPAddress[] v6 = await Dns.GetHostAddressesAsync("::1", AddressFamily.InterNetworkV6, token);
        Require(v6.Length == 1 && v6[0].Equals(IPAddress.IPv6Loopback));
        var canceled = new CancellationToken(true);
        try
        {
            await Dns.GetHostAddressesAsync("localhost", canceled);
            throw new InvalidDataException();
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == canceled) { }
    }
#endif

#if NETPROBE_All || NETPROBE_Udp
    private static Task Datagram(CancellationToken token)
    {
        using var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        receiver.ReceiveTimeout = sender.SendTimeout = 5000;
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        sender.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        byte[] payload = [0, 0x7f, 0x80, 0xff];
        byte[] buffer = new byte[8];
        EndPoint origin = new IPEndPoint(IPAddress.Any, 0);
        Require(sender.SendTo(payload, receiver.LocalEndPoint!) == payload.Length);
        Require(receiver.ReceiveFrom(buffer, 2, payload.Length, SocketFlags.None, ref origin) == payload.Length);
        Require(origin.Equals(sender.LocalEndPoint) && payload.AsSpan().SequenceEqual(buffer.AsSpan(2, payload.Length)));
        return Task.CompletedTask;
    }
#endif

#if NETPROBE_All || NETPROBE_Tcp
    private static async Task Stream(CancellationToken token)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        var accept = listener.AcceptTcpClientAsync(token);
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, token);
        using var peer = await accept;
        using var source = peer.GetStream();
        using var sink = client.GetStream();
        byte[] buffer = new byte[8];
        using (var cancel = new CancellationTokenSource())
        {
            var pending = sink.ReadAsync(buffer, cancel.Token);
            Require(!pending.IsCompleted);
            cancel.Cancel();
            try
            {
                await pending;
                throw new InvalidDataException();
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancel.Token) { }
        }

        byte[] payload = [0xff, 0, 0x80];
        await source.WriteAsync(payload, token);
        await sink.ReadExactlyAsync(buffer.AsMemory(2, payload.Length), token);
        Require(payload.AsSpan().SequenceEqual(buffer.AsSpan(2, payload.Length)));
        client.Client.Shutdown(SocketShutdown.Send);
        Require(await source.ReadAsync(buffer, token) == 0);
    }
#endif

#if NETPROBE_All || NETPROBE_Http || NETPROBE_SocketsHttp
    private static async Task Http(HttpMessageHandler handler, CancellationToken token)
    {
        using var client = new HttpClient(handler);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var uri = new Uri("http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/loop");
        using var content = new ByteArrayContent([0x00, 0x80, 0xff]);
        var response = client.PostAsync(uri, content, token);
        using (var peer = await Accept(listener, response, token))
        {
            using var stream = peer.GetStream();
            await Headers(stream, "POST", token);
            byte[] payload = new byte[3];
            await stream.ReadExactlyAsync(payload, token);
            Require(payload[0] == 0 && payload[1] == 0x80 && payload[2] == 0xff);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 201 Created\r\nContent-Length: 2\r\nConnection: close\r\nX-Probe: local\r\n\r\nOK"), token);
        }
        using var result = await response;
        Require(result.StatusCode == HttpStatusCode.Created && result.Headers.GetValues("X-Probe").Single() == "local");
        Require(await result.Content.ReadAsStringAsync(token) == "OK");

        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        var pending = client.GetAsync(uri, cancel.Token);
        using var blocked = await Accept(listener, pending, token);
        using var input = blocked.GetStream();
        await Headers(input, "GET", token);
        Require(!pending.IsCompleted);
        cancel.Cancel();
        try
        {
            using var unexpected = await pending.WaitAsync(token);
            throw new InvalidDataException();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && pending.IsCanceled) { }
    }

    private static async Task<TcpClient> Accept(TcpListener listener, Task<HttpResponseMessage> request,
                                                 CancellationToken token)
    {
        var accept = listener.AcceptTcpClientAsync(token).AsTask();
        if (await Task.WhenAny(accept, request) == request)
        {
            // Surface local policy and handler errors without waiting for the listener timeout.
            using var unexpected = await request;
            throw new InvalidDataException();
        }
        return await accept;
    }

    private static async Task Headers(NetworkStream stream, string verb, CancellationToken token)
    {
        byte[] header = new byte[4096];
        for (int i = 0; i < header.Length; ++i)
        {
            await stream.ReadExactlyAsync(header.AsMemory(i, 1), token);
            if (i < 3 || header[i - 3] != 13 || header[i - 2] != 10 || header[i - 1] != 13 || header[i] != 10)
                continue;
            Require(Encoding.ASCII.GetString(header, 0, i + 1).StartsWith(verb + " /loop HTTP/1.1\r\n", StringComparison.Ordinal));
            return;
        }
        throw new InvalidDataException();
    }
#endif
}
