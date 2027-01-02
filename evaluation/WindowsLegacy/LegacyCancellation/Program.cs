using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;

static void CancelPending(Task operation, CancellationTokenSource source)
{
    if (operation.IsCompleted) throw new Exception("Expected pending I/O");
    source.Cancel();
    try
    {
        operation.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        throw new Exception("The operation completed without cancellation");
    }
    catch (OperationCanceledException error) when (error.CancellationToken == source.Token) { }
}

static void Pipe()
{
    string name = "windaot-" + Guid.NewGuid().ToString("N");
    using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous);
    using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
    Task connect = server.WaitForConnectionAsync();
    client.Connect(5000);
    connect.GetAwaiter().GetResult();
    for (byte i = 1; i <= 3; i++)
    {
        using var cancel = new CancellationTokenSource();
        byte[] buffer = new byte[1];
        CancelPending(server.ReadAsync(buffer.AsMemory(), cancel.Token).AsTask(), cancel);
        Task<int> next = server.ReadAsync(buffer.AsMemory()).AsTask();
        client.WriteByte(i);
        if (next.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() != 1 || buffer[0] != i)
            throw new Exception("Pipe did not recover");
    }
    // With no reader a message well above the local pipe quota stays pending.
    // Cancel the read without cancelling the write on the same server handle.
    using var write = new CancellationTokenSource();
    using var read = new CancellationTokenSource();
    Task pending = server.WriteAsync(new byte[256 * 1024].AsMemory(), write.Token).AsTask();
    CancelPending(server.ReadAsync(new byte[1].AsMemory(), read.Token).AsTask(), read);
    CancelPending(pending, write);
    Console.WriteLine("Independent cancellation on the same pipe handle passed");
}

static void Tcp()
{
    using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    listener.ReceiveBufferSize = 4096;
    listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    listener.Listen(1);
    using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    client.Connect(listener.LocalEndPoint!);
    using var peer = listener.Accept();
    for (byte i = 1; i <= 3; i++)
    {
        using var cancel = new CancellationTokenSource();
        byte[] buffer = new byte[1];
        Task<int> first = peer.ReceiveAsync(new byte[1].AsMemory(), SocketFlags.None, cancel.Token).AsTask();
        Task<int> other = client.ReceiveAsync(buffer.AsMemory(), SocketFlags.None).AsTask();
        CancelPending(first, cancel);
        if (other.IsCompleted || peer.Send(new byte[] { i }) != 1 ||
            other.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult() != 1 || buffer[0] != i)
            throw new Exception("Unrelated receive was affected");
    }
    client.SendBufferSize = 4096;
    using var send = new CancellationTokenSource();
    // Winsock may buffer an initial transfer even when the peer isn't reading.
    byte[] chunk = new byte[64 * 1024];
    for (int i = 0; i < 64; i++)
    {
        Task<int> pending = client.SendAsync(chunk.AsMemory(), SocketFlags.None, send.Token).AsTask();
        Thread.Sleep(20);
        if (!pending.IsCompleted)
        {
            CancelPending(pending, send);
            return;
        }
        if (pending.GetAwaiter().GetResult() <= 0) throw new Exception("Empty send");
    }
    throw new Exception("Could not fill local send buffers");
}

int failures = 0;
try { Pipe(); Console.WriteLine("Pipe cancellation and reuse passed"); }
catch (Exception ex) { Console.WriteLine("Pipe: " + ex); failures++; }
try { Tcp(); Console.WriteLine("Selective TCP cancellation passed"); }
catch (Exception ex) { Console.WriteLine("TCP: " + ex); failures++; }
return failures;
