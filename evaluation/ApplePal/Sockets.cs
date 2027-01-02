using System.Net;
using System.Net.Sockets;

internal static partial class Program
{
    private static void Datagrams(IPAddress loopback)
    {
        using var receiver = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        using var sender = new Socket(loopback.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        receiver.Bind(new IPEndPoint(loopback, 0));
        sender.Bind(new IPEndPoint(loopback, 0));
        var read = new List<Socket> { sender, receiver };
        Socket.Select(read, null, null, 0);
        Check(read.Count == 0, "empty UDP select");
        Check(sender.SendTo(new byte[] { 0, 255 }, receiver.LocalEndPoint!) == 2, "UDP send");
        read.Add(sender);
        read.Add(receiver);
        Socket.Select(read, null, null, 2_000_000);
        Check(read.Count == 1 && read[0] == receiver && receiver.Poll(0, SelectMode.SelectRead), "UDP select");
        var bytes = new byte[8];
        receiver.ReceiveTimeout = 5000;
        EndPoint remote = new IPEndPoint(loopback, 0);
        Check(receiver.ReceiveFrom(bytes, ref remote) == 2 && bytes[0] == 0 && bytes[1] == 255 &&
            remote.Equals(sender.LocalEndPoint), "UDP source and payload");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending = receiver.ReceiveMessageFromAsync(bytes.AsMemory(), SocketFlags.None, remote, timeout.Token);
        Check(sender.SendTo(new byte[] { 11, 22, 33 }, receiver.LocalEndPoint!) == 3, "UDP send for packet info");
        var result = pending.AsTask().GetAwaiter().GetResult();
        Check(result.ReceivedBytes == 3 && bytes[0] == 11 && bytes[1] == 22 && bytes[2] == 33 &&
            result.RemoteEndPoint.Equals(sender.LocalEndPoint) && result.PacketInformation.Address.Equals(loopback)
            && result.PacketInformation.Interface > 0, "UDP packet info");
        Console.WriteLine(loopback.Equals(IPAddress.Loopback) ? "PASS IPv4 UDP select and packet info" :
            "PASS IPv6 UDP select and packet info");
    }

    private static void Sockets()
    {
        Check(Socket.OSSupportsIPv4, "IPv4 loopback");
        Datagrams(IPAddress.Loopback);
        if (Socket.OSSupportsIPv6) Datagrams(IPAddress.IPv6Loopback);
        else Console.WriteLine("SKIP IPv6 unavailable");

        // CoreLib deliberately disables AF_UNIX for iOS and tvOS. A successful
        // socket() alone cannot establish whether a sandbox permits bind().
        if (OperatingSystem.IsMacOS() || OperatingSystem.IsMacCatalyst())
            Check(Socket.OSSupportsUnixDomainSockets, "desktop Unix socket support");
        else if (OperatingSystem.IsIOS() || OperatingSystem.IsTvOS())
            Check(!Socket.OSSupportsUnixDomainSockets, "mobile Unix socket restriction");
        if (!Socket.OSSupportsUnixDomainSockets)
        {
            Unsupported(() => _ = new UnixDomainSocketEndPoint("probe.sock"), "Unix domain socket endpoint");
            Console.WriteLine("PASS Unix domain sockets unavailable");
            return;
        }

        // The simulator's absolute container path can exceed sizeof(sun_path).
        // Restore the process directory before any other probe runs.
        string saved = Environment.CurrentDirectory;
        string folder = Directory.CreateTempSubdirectory("wind-socket-").FullName;
        try
        {
            Environment.CurrentDirectory = folder;
            const string path = "probe.sock";
            var endpoint = new UnixDomainSocketEndPoint(path);
            using (var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                server.Bind(endpoint);
                Check(File.Exists(path), "bound Unix socket");
                server.Listen(1);
                using var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                client.Connect(endpoint);
                using var peer = server.Accept();
                peer.ReceiveTimeout = 5000;
                var bytes = new byte[1];
                Check(client.Send(new byte[] { 97 }) == 1 && peer.Receive(bytes) == 1 && bytes[0] == 97, "Unix stream");
                client.Shutdown(SocketShutdown.Send);
                Check(peer.Receive(bytes) == 0, "Unix stream EOF");
            }
            Check(!File.Exists(path), "Unix socket unlink");
        }
        finally
        {
            Environment.CurrentDirectory = saved;
            Directory.Delete(folder, recursive: true);
        }
        Console.WriteLine("PASS Unix domain socket bind stream and cleanup");
    }
}
