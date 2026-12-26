using System.Net.WebSockets;

if (args.Length != 1) return 64;
return Run(new Uri(args[0])).GetAwaiter().GetResult();

static async Task<int> Run(Uri url)
{
    using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(12));
    using var socket = new ClientWebSocket();
    var token = lifetime.Token;
    await socket.ConnectAsync(url, token).ConfigureAwait(false);
    byte[] bytes = [75,10,20,30,40,50];
    await socket.SendAsync(bytes.AsMemory(1,2), WebSocketMessageType.Binary, false, token).ConfigureAwait(false);
    await socket.SendAsync(bytes.AsMemory(3,3), WebSocketMessageType.Binary, true, token).ConfigureAwait(false);
    byte[] received = new byte[64];
    int offset = 0;
    while (true)
    {
        var result = await socket.ReceiveAsync(received.AsMemory(offset), token).ConfigureAwait(false);
        if (result.MessageType != WebSocketMessageType.Binary) return 2;
        offset += result.Count;
        if (result.EndOfMessage) break;
    }
    if (offset != 5 || !received.AsSpan(0, offset).SequenceEqual(bytes.AsSpan(1))) return 3;
    Console.WriteLine("echo ok");
    lifetime.CancelAfter(100);
    try { await socket.ReceiveAsync(received.AsMemory(), token).ConfigureAwait(false); }
    catch (OperationCanceledException) { Console.WriteLine("cancel ok"); return 0; }
    return 4;
}
