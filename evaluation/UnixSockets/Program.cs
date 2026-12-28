using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;

static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!ok) throw new InvalidOperationException("Unexpected socket result at line " + line);
}

static async Task Pipes()
{
    var name = "wind-" + Guid.NewGuid().ToString("N");
    var options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, options);
    foreach (bool early in new[] { true, false })
    {
        using var cancel = new CancellationTokenSource();
        if (early) cancel.Cancel();
        var pending = server.WaitForConnectionAsync(cancel.Token);
        if (!early) cancel.Cancel();
        try
        {
            await pending;
            throw new InvalidOperationException("Wait was not canceled");
        }
        catch (OperationCanceledException ex)
        {
            Check(cancel.IsCancellationRequested && !server.IsConnected);
            Console.WriteLine($"early={early} callerToken={ex.CancellationToken == cancel.Token}");
        }
    }
    for (int i = 0; i < 2; ++i)
    {
        var pending = server.WaitForConnectionAsync();
        var data = new byte[3];
        using (var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, options))
        {
            await client.ConnectAsync(5000);
            await pending;
            Check(server.IsConnected && client.IsConnected);
            await client.WriteAsync(new byte[] { 0x00, 0x80, 0xff });
            await server.ReadExactlyAsync(data);
            Check(data[0] == 0 && data[1] == 128 && data[2] == 255);
            server.WriteByte(42);
            Check(client.ReadByte() == 42);
        }
        Check(await server.ReadAsync(data) == 0);
        server.Disconnect();
    }
    Console.WriteLine("pipes: cancellation, reconnect, duplex, eof");
}

static async Task RoundTrip(EndPoint address)
{
    using var listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Unspecified);
    listener.Bind(address);
    listener.Listen(2);
    using var client = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Unspecified);
    var pending = listener.AcceptAsync();
    await client.ConnectAsync(listener.LocalEndPoint!);
    using var peer = await pending;
    var data = new byte[2];
    Check(!peer.Poll(0, SelectMode.SelectRead));
    var receiving = peer.ReceiveAsync(data.AsMemory(), SocketFlags.None);
    Check(await client.SendAsync(new byte[] { 33, 199 }.AsMemory(), SocketFlags.None) == 2);
    Check(await receiving == 2 && data[0] == 33 && data[1] == 199);
    if (address is IPEndPoint)
    {
        client.NoDelay = true;
        Check(client.NoDelay);
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, new byte[] { 4, 6, 8 });
            client.SendFile(file);
        }
        finally
        {
            File.Delete(file);
        }
        var read = new List<Socket> { peer, client };
        Socket.Select(read, null, null, 1000000);
        Check(read.Count == 1 && read[0] == peer);
        using var stream = new NetworkStream(peer, ownsSocket: false);
        var bytes = new byte[3];
        stream.ReadExactly(bytes);
        Check(bytes[0] == 4 && bytes[1] == 6 && bytes[2] == 8);
    }
    client.Shutdown(SocketShutdown.Send);
    Check(peer.Poll(1000000, SelectMode.SelectRead) && peer.Receive(data) == 0);
    Console.WriteLine(address is IPEndPoint ? "tcp: ok" : "unix: ok");
}

static async Task Datagram(IPAddress loopback)
{
    var family = loopback.AddressFamily;
    using var server = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
    using var client = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
    server.Bind(new IPEndPoint(loopback, 0));
    client.Bind(new IPEndPoint(loopback, 0));
    var buffer = new byte[32];
    var remote = new IPEndPoint(loopback, 0);
    var pending = server.ReceiveMessageFromAsync(buffer.AsMemory(), SocketFlags.None, remote);
    Check(client.SendTo(new byte[] { 3, 5, 7 }, server.LocalEndPoint!) == 3);
    var result = await pending;
    Check(result.ReceivedBytes == 3 && buffer[0] == 3 && buffer[1] == 5 && buffer[2] == 7);
    Check(result.RemoteEndPoint.Equals(client.LocalEndPoint) && result.SocketFlags == SocketFlags.None);
    Check(result.PacketInformation.Address.Equals(loopback) && result.PacketInformation.Interface > 0);
    Console.WriteLine(family == AddressFamily.InterNetwork ? "udp4: ok" : "udp6: ok");
}

if (args.Length == 0 || args[0] == "pipes") await Pipes();
if (args.Length == 0 || args[0] == "unix")
{
    string path = Path.Combine(Path.GetTempPath(), "wind-" + Guid.NewGuid().ToString("N") + ".sock");
    await RoundTrip(new UnixDomainSocketEndPoint(path));
    Check(!File.Exists(path));
}
if (args.Length == 0 || args[0] == "tcp") await RoundTrip(new IPEndPoint(IPAddress.Loopback, 0));
if (args.Length == 0 || args[0] == "udp")
{
    await Datagram(IPAddress.Loopback);
    if (Socket.OSSupportsIPv6) await Datagram(IPAddress.IPv6Loopback);
}
if (args.Length == 0 || args[0] == "dns")
{
    Check(Dns.GetHostAddresses("localhost").Any(IPAddress.IsLoopback));
    Check((await Dns.GetHostAddressesAsync("localhost")).Any(IPAddress.IsLoopback));
    Console.WriteLine("localhost: ok");
}
