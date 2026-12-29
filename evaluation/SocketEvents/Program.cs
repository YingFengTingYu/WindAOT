using System.Net;
using System.Net.Sockets;

static void Check(bool ok, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!ok) throw new InvalidOperationException("Socket check failed at line " + line);
}

static SocketAsyncEventArgs Watch(AutoResetEvent ready)
{
    var args = new SocketAsyncEventArgs { UserToken = ready };
    args.Completed += static (_, e) => ((AutoResetEvent)e.UserToken!).Set();
    return args;
}

static int Finish(SocketAsyncEventArgs e, bool pending, SocketAsyncOperation operation)
{
    if (pending) Check(((AutoResetEvent)e.UserToken!).WaitOne(10000));
    Check(e.LastOperation == operation && e.SocketError == SocketError.Success);
    return e.BytesTransferred;
}

// Do this before arming any timer or starting other operations. The only
// source of progress can be the native resolver's completion callback.
Check(Dns.GetHostAddresses("localhost").Any(IPAddress.IsLoopback));
for (int i = 0; i < 8; i++)
    Check((await Dns.GetHostAddressesAsync("localhost")).Any(IPAddress.IsLoopback));
Console.WriteLine("localhost resolved");

using (var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
using (var sender = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
{
    receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    sender.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    var bytes = new byte[4];
    var pending = receiver.ReceiveMessageFromAsync(bytes.AsMemory(), SocketFlags.None, new IPEndPoint(IPAddress.Loopback, 0));
    Check(sender.SendTo(new byte[] { 3, 5, 7 }, receiver.LocalEndPoint!) == 3);
    var result = await pending;
    Check(result.ReceivedBytes == 3 && bytes[0] == 3 && bytes[1] == 5 && bytes[2] == 7);
    Check(result.RemoteEndPoint.Equals(sender.LocalEndPoint) && result.SocketFlags == SocketFlags.None);
    Check(result.PacketInformation.Address.Equals(IPAddress.Loopback) && result.PacketInformation.Interface > 0);
}
Console.WriteLine("udp packet info");

using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
listener.Listen(1);
var endpoint = (IPEndPoint)listener.LocalEndPoint!;
Check(endpoint.Address.Equals(IPAddress.Loopback) && endpoint.Port > 0);

using (var cancel = new CancellationTokenSource())
{
    var pending = listener.AcceptAsync(cancel.Token);
    Check(!pending.IsCompleted);
    cancel.Cancel();
    try
    {
        using var unexpected = await pending.AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        throw new InvalidOperationException("Accept did not cancel");
    }
    catch (OperationCanceledException ex)
    {
        Check(ex.CancellationToken == cancel.Token);
    }
}
Console.WriteLine("accept canceled");

using var accepted = new AutoResetEvent(false);
using var accept = Watch(accepted);
using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
Check(listener.AcceptAsync(accept));
client.Connect(endpoint);
Check(Finish(accept, true, SocketAsyncOperation.Accept) == 0);
using var peer = accept.AcceptSocket!;
Check(endpoint.Equals(peer.LocalEndPoint) && client.LocalEndPoint!.Equals(peer.RemoteEndPoint));
peer.NoDelay = true;
Check(peer.NoDelay);

using var received = new AutoResetEvent(false);
using var sent = new AutoResetEvent(false);
using var read = Watch(received);
using var write = Watch(sent);
byte[] input = [11, 0, 22], output = [33, 0, 44];
read.SetBuffer(input.AsMemory(1, 1));
write.SetBuffer(output, 1, 1);
foreach (byte value in new byte[] { 0, 128, 255 })
{
    output[1] = value;
    input[1] = (byte)~value;
    // One byte makes even a short TCP transfer deterministic. Post before sending.
    Check(peer.ReceiveAsync(read));
    Check(Finish(write, client.SendAsync(write), SocketAsyncOperation.Send) == 1);
    Check(Finish(read, true, SocketAsyncOperation.Receive) == 1);
    Check(input[0] == 11 && input[1] == value && input[2] == 22);
}
Check(peer.ReceiveAsync(read));
client.Shutdown(SocketShutdown.Send);
Check(Finish(read, true, SocketAsyncOperation.Receive) == 0);
Console.WriteLine("socket events reuse eof");
