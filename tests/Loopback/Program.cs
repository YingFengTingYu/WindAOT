using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

foreach (string program in args)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
    var token = timeout.Token;
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var entry = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
    if (program.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
    {
        entry.FileName = "dotnet";
        entry.ArgumentList.Add(program);
    }
    else entry.FileName = program;
    entry.ArgumentList.Add($"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/race");
    using var process = Process.Start(entry)!;
    try
    {
        var completed = process.WaitForExitAsync(token);
        var accepted = listener.AcceptTcpClientAsync(token).AsTask();
        if (await Task.WhenAny(completed, accepted) == completed)
            throw new InvalidOperationException($"Exited before connect, code {process.ExitCode}");
        using var client = await accepted;
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, false, leaveOpen: true);
        string? key = null;
        if (await reader.ReadLineAsync(token) != "GET /race HTTP/1.1") throw new IOException("Bad target.");
        while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                key = line[(line.IndexOf(':')+1)..].Trim();
        ArgumentNullException.ThrowIfNull(key);
        byte[] material = Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11");
        string accept = Convert.ToBase64String(SHA1.HashData(material));
        string response = "HTTP/1.1 101 Switching Protocols\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token);
        using var socket = WebSocket.CreateFromStream(stream, isServer: true, subProtocol: null, Timeout.InfiniteTimeSpan);
        var buffer = new byte[64];
        int size = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(size), token);
            size += result.Count;
            if (result.EndOfMessage) break;
        }
        if (!buffer.AsSpan(0, size).SequenceEqual(new byte[] {10,20,30,40,50})) throw new IOException("Wrong payload.");
        await socket.SendAsync(buffer.AsMemory(0,1), WebSocketMessageType.Binary, false, token);
        await socket.SendAsync(buffer.AsMemory(1,size-1), WebSocketMessageType.Binary, true, token);
        await completed;
        string actual = (await process.StandardOutput.ReadToEndAsync()).ReplaceLineEndings("\n");
        Console.WriteLine($"{program} {process.ExitCode} {actual}");
        if (process.ExitCode != 0 || actual != "echo ok\ncancel ok\n") throw new IOException("Loopback test failed.");
    }
    finally { if (!process.HasExited) process.Kill(true); }
}
