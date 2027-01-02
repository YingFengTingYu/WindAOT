using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

// WindAOT-specific stress probe. These are not upstream Facts.
internal static class Program
{
    private static readonly AsyncLocal<int> Context = new();

    private static int Main(string[] args)
    {
        bool fail = args.Length == 1 && args[0] == "--throw-in-callback";
        if (args.Length != 0 && !fail) return 1;
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        Task<Socket> accept = listener.AcceptAsync();
        client.Connect(listener.LocalEndPoint!);
        using Socket server = accept.GetAwaiter().GetResult();
        using var done = new AutoResetEvent(false);
        using var receive = new SocketAsyncEventArgs();
        byte[] data = new byte[1];
        receive.SetBuffer(data, 0, 1);
        int completed = 0, error = 0;
        receive.Completed += (_, result) =>
        {
            if (fail) throw new InvalidOperationException("UwpIo callback fault");
            int n = Interlocked.Increment(ref completed);
            if (!Thread.CurrentThread.IsThreadPoolThread) error = 11;
            if (Context.Value != n) error = 12;
            if (result.SocketError != SocketError.Success || result.BytesTransferred != 1 || data[0] != n)
                error = 13;
            Context.Value = -1;
            done.Set();
        };
        long before = ThreadPool.CompletedWorkItemCount;
        const int rounds = 32;
        for (int i = 1; i <= rounds; ++i)
        {
            Context.Value = i;
            if (!server.ReceiveAsync(receive)) return 2;
            if ((i & 3) == 1) GC.Collect();
            if (client.Send(new byte[] { (byte)i }) != 1 || !done.WaitOne(10000)) return 3;
            if (error != 0) return error;
            if (Context.Value != i || completed != i) return 4;
        }
        // The last callback may still be unwinding after setting the event.
        if (ThreadPool.CompletedWorkItemCount - before < rounds - 1) return 5;
        using var cancel = new CancellationTokenSource();
        Task<int> pending = server.ReceiveAsync(data.AsMemory(), SocketFlags.None, cancel.Token).AsTask();
        cancel.Cancel();
        try { pending.GetAwaiter().GetResult(); return 6; }
        catch (OperationCanceledException) { }
        Task<int> closing = server.ReceiveAsync(data, SocketFlags.None);
        server.Dispose();
        try { closing.GetAwaiter().GetResult(); return 7; }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        Console.WriteLine("PASS UwpIo callbacks, context, GC, cancellation, disposal");
        return 0;
    }
}
