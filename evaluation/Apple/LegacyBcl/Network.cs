#if LEGACY_NETWORK
using System.Net;
using System.Net.Sockets;
using System.Text;

internal static partial class Program
{
    private static void Network()
    {
        Run("DNS localhost", () => Check(Dns.GetHostAddresses("localhost").Any(IPAddress.IsLoopback), "DNS"));
        Run("TCP", Tcp);
        Run("UDP IPv4", () => Datagrams(IPAddress.Loopback));
        Run("UDP IPv6", () => Datagrams(IPAddress.IPv6Loopback), () => Socket.OSSupportsIPv6);
        Run("HTTP loopback", () => Http().GetAwaiter().GetResult());
        Run("Loopback interface", LoopbackInterface);
    }

    private static void Tcp()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)server.LocalEndpoint).Port, timeout.Token)
            .AsTask().GetAwaiter().GetResult();
        using var peer = server.AcceptTcpClientAsync(timeout.Token).AsTask().GetAwaiter().GetResult();
        peer.ReceiveTimeout = client.ReceiveTimeout = 5000;
        var output = client.GetStream();
        var input = peer.GetStream();
        output.WriteByte(42);
        client.Client.Shutdown(SocketShutdown.Send);
        Check(input.ReadByte() == 42 && input.ReadByte() == -1, "TCP and EOF");
        input.WriteByte(17);
        Check(output.ReadByte() == 17, "TCP response");
    }

    private static async Task Http()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var uri = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/legacy";
        Task<string> response = client.GetStringAsync(uri, token);
        var accept = server.AcceptTcpClientAsync(token).AsTask();
        if (await Task.WhenAny(accept, response) == response)
        {
            await response;
            throw new InvalidOperationException("HTTP response without a request");
        }
        using var connection = await accept;
        using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        Check(await reader.ReadLineAsync(token) == "GET /legacy HTTP/1.1", "HTTP request");
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 4\r\nConnection: close\r\n\r\nwind"u8.ToArray(), token);
        Check(await response == "wind", "HTTP response");
    }
}
#endif
