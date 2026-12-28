class ProbeStream : Stream
{
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => 0;
    public override long Position { get => 0; set => throw new NotSupportedException(); }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void Flush() { }
    public int Reads, Writes, Value, Begun, Ended;
    public bool Fault;

    public override int Read(byte[] b, int off, int count)
    {
        Reads++;
        if (Fault) throw new IOException("read error");
        if (count == 0) return 0;
        b[off] = 42;
        return 1;
    }

    public override void Write(byte[] b, int off, int count)
    {
        Writes++;
        if (Fault) throw new IOException("write error");
        if (count > 0) Value = b[off];
    }
}

// Inherited overrides must count even when the other half comes from Stream.
class BeginOnly : ProbeStream
{
    public override IAsyncResult BeginRead(byte[] b, int off, int n, AsyncCallback? cb, object? state)
    { Begun++; return base.BeginRead(b, off, n, cb, state); }
    public override IAsyncResult BeginWrite(byte[] b, int off, int n, AsyncCallback? cb, object? state)
    { Begun++; return base.BeginWrite(b, off, n, cb, state); }
}
class EndOnly : ProbeStream
{
    public override int EndRead(IAsyncResult ar) { Ended++; return base.EndRead(ar); }
    public override void EndWrite(IAsyncResult ar) { Ended++; base.EndWrite(ar); }
}
sealed class BeginLeaf : BeginOnly { }
sealed class EndLeaf : EndOnly { }

sealed class LegacyStream(bool synchronous) : ProbeStream
{
    sealed class Completed(object? state, int value) : IAsyncResult
    {
        public int Value => value;
        public object? AsyncState => state;
        public bool IsCompleted => true;
        public bool CompletedSynchronously => true;
        public WaitHandle AsyncWaitHandle => ((IAsyncResult)Task.CompletedTask).AsyncWaitHandle;
    }

    IAsyncResult Ready(int value, AsyncCallback? callback, object? state)
    {
        Begun++;
        IAsyncResult result;
        if (synchronous) result = new Completed(state, value);
        else
        {
            var promise = new TaskCompletionSource<int>(state);
            promise.SetResult(value);
            result = promise.Task;
        }
        callback?.Invoke(result);
        return result;
    }

    public CancellationToken EndCancellation;
    int Finish(IAsyncResult result)
    {
        Ended++;
        EndCancellation.ThrowIfCancellationRequested();
        if (Fault) throw new IOException("end error");
        return result is Completed c ? c.Value : ((Task<int>)result).GetAwaiter().GetResult();
    }

    public override IAsyncResult BeginRead(byte[] b, int off, int n, AsyncCallback? cb, object? state)
    { b[off] = 7; return Ready(n, cb, state); }
    public override int EndRead(IAsyncResult ar) => Finish(ar);
    public override IAsyncResult BeginWrite(byte[] b, int off, int n, AsyncCallback? cb, object? state)
    { Value = b[off] * 3; return Ready(0, cb, state); }
    public override void EndWrite(IAsyncResult ar) => Finish(ar);
}

static class Program
{
    const int TimeoutMs = 10000;
    static readonly AsyncLocal<int> Flow = new();

    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (Exception e)
        {
            if (e.GetType() != typeof(T)) throw;
            return;
        }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    static void Wait(Task task) => task.WaitAsync(TimeSpan.FromMilliseconds(TimeoutMs)).GetAwaiter().GetResult();

    static void Direct(ProbeStream s, bool reading)
    {
        byte[] b = [0, 27, 0];
        object marker = new();
        IAsyncResult? seen = null;
        int calls = 0, context = 0;
        using var ready = new ManualResetEventSlim();
        Flow.Value = 10;
        AsyncCallback callback = ar =>
        {
            Check(Interlocked.Increment(ref calls) == 1, "duplicate callback");
            seen = ar;
            context = Flow.Value;
            ready.Set();
        };
        var result = reading ? s.BeginRead(b, 1, 2, callback, marker) : s.BeginWrite(b, 1, 2, callback, marker);
        Flow.Value = 11;
        Check(ready.Wait(TimeoutMs), "APM callback timeout");
        Check(seen == result && result.AsyncState == marker && result.IsCompleted && !result.CompletedSynchronously, "APM identity");
        if (reading)
        {
            Check(s.EndRead(result) == 1 && b[1] == 42, "read data");
            Throws<InvalidOperationException>(() => s.EndRead(result));
            Throws<ArgumentException>(() => s.EndWrite(result));
        }
        else
        {
            s.EndWrite(result);
            Check(s.Value == 27, "write data");
            Throws<InvalidOperationException>(() => s.EndWrite(result));
            Throws<ArgumentException>(() => s.EndRead(result));
        }
        Check(calls == 1 && context == 10 && Flow.Value == 11, "APM callback context");
        Console.WriteLine($"apm {reading} {b[1]} {calls} {context}");
    }

    static void Dispatch(ProbeStream s, int begun, int ended)
    {
        byte[] b = new byte[8];
        var read = s.ReadAsync(b, 3, 4);
        Wait(read);
        Wait(s.WriteAsync(b, 3, 1));
        int n = read.GetAwaiter().GetResult();
        Check(s.Begun == begun && s.Ended == ended, "APM override counts");
        if (s is LegacyStream) Check(n == 4 && b[3] == 7 && s.Value == 21 && s.Reads == 0 && s.Writes == 0, "legacy");
        else Check(n == 1 && b[3] == 42 && s.Value == 42 && s.Reads == 1 && s.Writes == 1, "base");
        Console.WriteLine($"dispatch {n} {s.Value} {s.Reads} {s.Writes} {s.Begun} {s.Ended}");
    }

    sealed class Gated(ManualResetEventSlim entered, ManualResetEventSlim release) : ProbeStream
    {
        int _phase;
        public int Phase => Volatile.Read(ref _phase);
        public override int Read(byte[] b, int off, int n)
        {
            Check(Flow.Value == 21 && Interlocked.CompareExchange(ref _phase, 1, 0) == 0, "read context/order");
            entered.Set();
            Check(release.Wait(TimeoutMs), "read gate timeout");
            int result = base.Read(b, off, n);
            Check(Interlocked.CompareExchange(ref _phase, 2, 1) == 1, "read overlapped");
            return result;
        }
        public override void Write(byte[] b, int off, int n)
        {
            Check(Flow.Value == 22 && Interlocked.CompareExchange(ref _phase, 3, 2) == 2, "write context/order");
            base.Write(b, off, n);
        }
    }

    static void Queued()
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var s = new Gated(entered, release);
        Flow.Value = 21;
        byte[] b = new byte[1];
        var read = s.ReadAsync(b, 0, 1);
        Task write;
        try
        {
            Check(entered.Wait(TimeoutMs), "read start timeout");
            Flow.Value = 22;
            write = s.WriteAsync(b, 0, 1);
            Flow.Value = 23;
            Check(!read.IsCompleted && !write.IsCompleted && s.Phase == 1, "write not queued");
        }
        finally { release.Set(); }
        Wait(read);
        Wait(write);
        Check(s.Phase == 3 && read.GetAwaiter().GetResult() == 1 && s.Value == 42 && Flow.Value == 23, "read/write order");
        Console.WriteLine($"queued {s.Phase} {s.Value} {Flow.Value}");
    }

    static void ChainedCallbacks()
    {
        using var stream = new ProbeStream();
        using var done = new ManualResetEventSlim();
        byte[] data = new byte[2];
        Exception? failure = null;
        Flow.Value = 36;
        using (ExecutionContext.SuppressFlow())
        {
            stream.BeginRead(data, 1, 1, read =>
            {
                try
                {
                    Check(Flow.Value == 0 && stream.EndRead(read) == 1, "suppressed read");
                    stream.BeginWrite(data, 1, 1, write =>
                    {
                        try { stream.EndWrite(write); }
                        catch (Exception ex) { failure = ex; }
                        finally { done.Set(); }
                    }, null);
                }
                catch (Exception ex) { failure = ex; done.Set(); }
            }, null);
        }
        Check(done.Wait(TimeoutMs), "nested callback timeout");
        if (failure is not null) throw failure;
        Check(Flow.Value == 36 && stream.Reads == 1 && stream.Writes == 1 && stream.Value == 42, "nested callback");
        Console.WriteLine($"nested {stream.Value} {Flow.Value}");
    }

    static void MemoryOverloads()
    {
        using var stream = new ProbeStream();
        byte[] bytes = [1, 2, 3];
        var read = stream.ReadAsync(bytes.AsMemory(1, 1)).AsTask();
        Wait(read);
        Wait(stream.WriteAsync(bytes.AsMemory(1, 1)).AsTask());
        Check(read.GetAwaiter().GetResult() == 1 && bytes[0] == 1 && bytes[1] == 42
            && bytes[2] == 3 && stream.Value == 42, "memory slice");
        Console.WriteLine($"memory {stream.Reads} {stream.Writes} {stream.Value}");
    }

    static void Main()
    {
        using var basic = new ProbeStream();
        Direct(basic, true);
        Direct(basic, false);
        Dispatch(new ProbeStream(), 0, 0);
        Dispatch(new BeginLeaf(), 2, 0);
        Dispatch(new EndLeaf(), 0, 2);
        Dispatch(new LegacyStream(false), 2, 2);
        Dispatch(new LegacyStream(true), 2, 2);
        Queued();
        ChainedCallbacks();
        MemoryOverloads();

        byte[] b = new byte[1];
        basic.Fault = true;
        Task read = basic.ReadAsync(b, 0, 1);
        Task write = basic.WriteAsync(b, 0, 1);
        Throws<IOException>(() => Wait(read));
        Throws<IOException>(() => Wait(write));
        var legacy = new LegacyStream(true) { Fault = true };
        Task end = legacy.ReadAsync(b, 0, 1);
        Throws<IOException>(() => Wait(end));
        Check(read.IsFaulted && write.IsFaulted && end.IsFaulted && legacy.Ended == 1, "faulted tasks");
        var token = new CancellationToken(true);
        legacy.Fault = false;
        legacy.EndCancellation = token;
        Task canceled = legacy.WriteAsync(b, 0, 1);
        Check(canceled.IsCanceled && legacy.Ended == 2, "EndWrite cancellation");
        try { Wait(canceled); throw new InvalidOperationException("missing cancellation"); }
        catch (OperationCanceledException e) { Check(e.CancellationToken == token, "cancellation token"); }
        Check(basic.ReadAsync(b, 0, 1, token).IsCanceled && basic.WriteAsync(b, 0, 1, token).IsCanceled, "pre-canceled");
        Check(basic.Reads == 2 && basic.Writes == 2, "canceled work ran");
        Throws<ArgumentNullException>(() => basic.BeginRead(null!, 0, 1, null, null));
        Throws<ArgumentOutOfRangeException>(() => basic.BeginWrite(b, -1, 0, null, null));
        Throws<ArgumentNullException>(() => basic.EndRead(null!));
        Throws<ArgumentNullException>(() => basic.EndWrite(null!));
        Console.WriteLine($"fault cancel args {basic.Reads} {basic.Writes} {legacy.Ended}");
    }
}
