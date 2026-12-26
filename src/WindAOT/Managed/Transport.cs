using System.Net.WebSockets;
using System.Runtime.CompilerServices;

namespace WindAOT.Managed;

internal sealed class SocketHandle
{
    [MethodImpl(MethodImplOptions.InternalCall)] internal extern void Initialize();
    [MethodImpl(MethodImplOptions.InternalCall)] internal extern int Connect(Uri endpoint);
    [MethodImpl(MethodImplOptions.InternalCall)] internal extern int Send(ReadOnlySpan<byte> data, int type, bool end);
    [MethodImpl(MethodImplOptions.InternalCall)] internal extern int Receive(Span<byte> data, out int size, out int type, out bool end);
    [MethodImpl(MethodImplOptions.InternalCall)] internal extern void Abort();
}

internal abstract class Transport : IDisposable
{
    protected readonly SocketHandle Socket = new();
    protected Transport() => Socket.Initialize();
    public void Abort() => Socket.Abort();
    public void Dispose() => Abort();

    protected static void Check(int code, StopKey token)
    {
        token.ThrowIfCancellationRequested();
        if (code != 0) throw new WebSocketException(code);
    }

    public SmallWork SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, bool end, StopKey token)
    {
        return new SmallWork(Work.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var sub = token.Register(Abort);
            Check(Socket.Send(data.Span, (int)type, end), token);
        }));
    }
    public SmallWork<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> data, StopKey token)
    {
        return new SmallWork<ValueWebSocketReceiveResult>(Work.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var sub = token.Register(Abort);
            Check(Socket.Receive(data.Span, out int count, out int kind, out bool end), token);
            return new ValueWebSocketReceiveResult(count, (WebSocketMessageType)kind, end);
        }));
    }
}

internal sealed class ClientTransport : Transport
{
    public Work ConnectAsync(Uri endpoint, StopKey token) => Work.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        using var sub = token.Register(Abort);
        Check(Socket.Connect(endpoint), token);
    });
}
