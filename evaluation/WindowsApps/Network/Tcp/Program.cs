using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
#if HOST_PROBE
using System.Runtime.InteropServices;
using Dn2Cpp.Runtime;

var dll = NativeLibrary.Load(args[2]);
NativeLibrary.SetDllImportResolver(typeof(StoreTcp).Assembly,
    (name, _, _) => name == "__Internal" ? dll : IntPtr.Zero);
#endif

int port = int.Parse(args[0]), refused = int.Parse(args[1]);
const int Size = 49153;
byte[] input = new byte[Size + 2];
for (int i = 0; i < Size; i++) input[i + 1] = (byte)(i * 31 + 7);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
var token = timeout.Token;
foreach (bool useAsync in new[] { false, true })
{
    byte[] output = new byte[Size + 2];
    int read = 0;
#if HOST_PROBE
    using var socket = Owner();
    try
    {
        if (useAsync)
        {
            await StoreTcp.ConnectAsync(socket, IPAddress.Loopback, port, token);
            var pending = StoreTcp.ReceiveAsync(socket, output.AsMemory(1, Size), 0, true, token);
            await StoreTcp.SendAsyncForNetworkStream(socket, input.AsMemory(1, Size), 0, token);
            read = await pending;
        }
        else
        {
            StoreTcp.Connect(socket, "localhost", port);
            StoreTcp.Send(socket, input, 1, Size, 0);
        }
        while (read < Size)
        {
            int n = StoreTcp.Receive(socket, output, 1 + read, Size - read, 0);
            if (n == 0) throw new Exception("Premature EOF.");
            read += n;
        }
        if (StoreTcp.Receive(socket, output, 0, 1, 0) != 0) throw new Exception("Missing EOF.");
    }
    finally { StoreTcp.Dispose(socket, true); }
#else
    using var client = new TcpClient();
    if (useAsync) await client.ConnectAsync(IPAddress.Loopback, port, token);
    else client.Connect("localhost", port);
    if (!client.Connected) throw new Exception("Missing connected state.");
    using var network = client.GetStream();
    if (!ReferenceEquals(network, client.GetStream()) || !network.CanRead || !network.CanWrite || network.CanSeek)
        throw new Exception("Unexpected stream state.");
    Stream stream = network;
#if STORE_APP
    if (stream.CanTimeout) throw new Exception("Reported unavailable socket timeout support.");
    try { client.Client.Close(1000); throw new Exception("Timed close not rejected."); }
    catch (PlatformNotSupportedException) { }
    if (!client.Connected) throw new Exception("Rejected close terminated the connection.");
#endif
    if (useAsync)
    {
        var pending = stream.ReadAsync(output.AsMemory(1, Size), token);
        await stream.WriteAsync(input.AsMemory(1, Size), token);
        read = await pending;
    }
    else stream.Write(input, 1, Size);
    while (read < Size)
    {
        int n = useAsync ? await stream.ReadAsync(output, 1 + read, Size - read, token)
                         : stream.Read(output, 1 + read, Size - read);
        if (n == 0) throw new Exception("Premature EOF.");
        read += n;
    }
    if (stream.ReadByte() != -1) throw new Exception("Missing EOF.");
    client.Close();
    try { stream.ReadByte(); throw new Exception("Read after close."); }
    catch (ObjectDisposedException) { }
#endif
    for (int i = 0; i < input.Length; ++i)
        if (input[i] != output[i]) throw new Exception("TCP payload mismatch.");
}

foreach (bool cancel in new[] { true, false })
{
    using var source = new CancellationTokenSource();
    var buffer = new byte[1];
#if HOST_PROBE
    using var socket = Owner();
    await StoreTcp.ConnectAsync(socket, new IPEndPoint(IPAddress.Loopback, port));
    var pending = StoreTcp.ReceiveAsync(socket, buffer, 0, true, source.Token);
#else
    using var client = new TcpClient(AddressFamily.InterNetwork);
    await client.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port));
    var pending = client.GetStream().ReadAsync(buffer.AsMemory(), source.Token);
#endif
    await Task.Delay(80);
    if (pending.IsCompleted) throw new Exception("Expected pending read.");
    GC.Collect();
    if (cancel) source.Cancel();
#if HOST_PROBE
    else StoreTcp.Dispose(socket, true);
#else
    else client.Close();
#endif
    try { await pending; throw new Exception("Read succeeded after cancellation or close."); }
    catch (OperationCanceledException ex) when (cancel && ex.CancellationToken == source.Token) { }
    catch (IOException) when (!cancel) { }
    catch (ObjectDisposedException) when (!cancel) { }
#if HOST_PROBE
    StoreTcp.Dispose(socket, true);
#endif
}

try
{
#if HOST_PROBE
    using var socket = Owner();
    try { StoreTcp.Connect(socket, IPAddress.Loopback, refused); }
    finally { StoreTcp.Dispose(socket, true); }
#else
    using var client = new TcpClient();
    client.Connect(IPAddress.Loopback, refused);
#endif
    throw new Exception("Connected to a non-listening endpoint.");
}
catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) { }
#if STORE_APP
using (var client = new TcpClient())
{
    try { _ = client.Client.Handle; throw new Exception("Exposed a fake Winsock handle."); }
    catch (PlatformNotSupportedException) { }
}
try { using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp); throw new Exception("Accepted UDP."); }
catch (PlatformNotSupportedException) { }
#endif
Console.WriteLine("PASS TCP sync, duplex async, EOF, cancellation, close, refusal");
return args.Length == 3 && args[2] == "--verify-exit" ? 73 : 0;

#if HOST_PROBE
static Socket Owner()
{
    // The unused desktop Socket is only the identity key for the bridge.
    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    StoreTcp.Create(socket, SocketType.Stream, ProtocolType.Tcp);
    return socket;
}
#endif
