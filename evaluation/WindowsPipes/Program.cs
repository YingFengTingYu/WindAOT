using System.Globalization;
using System.IO.Pipes;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        string name = "dn2cpp-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance | PipeOptions.CurrentUserOnly, 8192, 256);
        Console.Error.WriteLine("listen");
        using var cancelled = new CancellationTokenSource();
        Task cancelledWait = server.WaitForConnectionAsync(cancelled.Token);
        Console.Error.WriteLine("pending");
        if (cancelledWait.IsCompleted) throw new Exception("Unexpected client.");
        cancelled.Cancel();
        try { cancelledWait.GetAwaiter().GetResult(); throw new Exception("Missing cancellation."); }
        catch (OperationCanceledException) { Console.Error.WriteLine("cancelled"); }
        for (int round = 0; round < 3; ++round)
        {
            using var timeout = new CancellationTokenSource(5000);
            Task connected = server.WaitForConnectionAsync(timeout.Token);
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.Connect(2500);
            connected.GetAwaiter().GetResult();
            if (!server.IsConnected) throw new Exception("Not connected.");
            byte[] received = new byte[4];
            byte[] payload = [37, (byte)round, 0, 254];
            var read = server.ReadExactlyAsync(received, timeout.Token).AsTask();
            GC.Collect();
            client.WriteAsync(payload, timeout.Token).AsTask().GetAwaiter().GetResult();
            read.GetAwaiter().GetResult();
            if (!received.AsSpan().SequenceEqual(payload)) throw new Exception("Wrong request.");
            var reply = new byte[4];
            var response = client.ReadExactlyAsync(reply, timeout.Token).AsTask();
            server.WriteAsync(received, timeout.Token).AsTask().GetAwaiter().GetResult();
            response.GetAwaiter().GetResult();
            if (!reply.AsSpan().SequenceEqual(payload)) throw new Exception("Wrong response.");
            server.Disconnect();
            Console.Error.WriteLine("round trip");
        }
    }
}
