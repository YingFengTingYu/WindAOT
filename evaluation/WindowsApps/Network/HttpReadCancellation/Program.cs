using System.Buffers;
using DnHttp;
using DnHttp.Dn2CppInterop;

var timeout = TimeSpan.FromSeconds(10);
using var handler = new SocketsHttpHandler();
using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/");
int failures = 0;

if (args is ["--version-policy"])
{
    foreach (bool asyncSend in new[] { false, true })
    foreach (var (policy, expected) in new (HttpVersionPolicy?, int)[] {
        (null, 0),
        (HttpVersionPolicy.RequestVersionOrLower, 0),
        (HttpVersionPolicy.RequestVersionOrHigher, 2),
        (HttpVersionPolicy.RequestVersionExact, 1)
    })
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, request.RequestUri);
        if (policy.HasValue)
            message.VersionPolicy = policy.Value;
        Http2Native.OpenVersionPolicy = -1;
        using var response = asyncSend ? await DnHttpBackend.SendAsync(handler, message, default)
                                       : DnHttpBackend.Send(handler, message, default);
        int actual = Http2Native.OpenVersionPolicy;
        Console.WriteLine($"{(asyncSend ? "SendAsync" : "Send")} {policy?.ToString() ?? "default"} " +
                          $".NET={(int)message.VersionPolicy} native={actual} expected={expected}");
        if (actual != expected)
            failures++;
    }
    return failures;
}

// Share the in-process native substitute with the independent Http/proxy.py check.
if (args is ["--proxy-options"])
{
    foreach (bool asyncSend in new[] { false, true })
    foreach (bool? proxy in new bool?[] { null, true, false })
    foreach (bool multiple in new[] { false, true })
    {
        using var transport = new SocketsHttpHandler { EnableMultipleHttp2Connections = multiple };
        if (proxy.HasValue)
            transport.UseProxy = proxy.Value;
        Http2Native.OpenOptions = -1;
        using var response = asyncSend ? await DnHttpBackend.SendAsync(transport, request, default)
                                       : DnHttpBackend.Send(transport, request, default);
        int expected = (multiple ? 1 : 0) | (proxy == false ? 2 : 0);
        Check(Http2Native.OpenOptions == expected, $"unexpected options {Http2Native.OpenOptions}, expected {expected}");
    }
    Console.WriteLine("PASS Send and SendAsync proxy and multiple HTTP/2 connection flags");
    return 0;
}

foreach (bool memory in new[] { false, true })
{
    await CheckNormalReads(memory);
    foreach (int offset in new[] { 0, 2 })
    {
        bool unchanged = await CancelBeforeReadReturns(memory, offset);
        Console.WriteLine($"{(memory ? "Memory" : "array")} offset={offset} after cancel: {(unchanged ? "PASS" : "LATE WRITE")}");
        if (!unchanged)
            failures++;
    }
}
using (var source = new CancellationTokenSource())
{
    await CheckNonArrayMemory(source.Token);
    await CheckNonArrayMemory(CancellationToken.None);
}
return failures;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static Task<int> Read(Stream stream, bool memory, byte[] buffer, int offset, CancellationToken token)
    => memory ? stream.ReadAsync(buffer.AsMemory(offset, 4), token).AsTask()
              : stream.ReadAsync(buffer, offset, 4, token);

static int Deliver(byte[] data, int capacity)
{
    Check(capacity == 4, "unexpected read size");
    data[0] = 1;
    data[1] = 2;
    return 2;
}

async Task ExpectCanceled(Task<int> pending, CancellationToken token)
{
    try
    {
        await pending.WaitAsync(timeout);
        throw new InvalidOperationException("read unexpectedly succeeded");
    }
    catch (OperationCanceledException e) when (pending.IsCanceled && e.CancellationToken == token) { }
}

async Task<bool> CancelBeforeReadReturns(bool memory, int offset)
{
    using var response = await DnHttpBackend.SendAsync(handler, request, default);
    Stream stream = await response.Content.ReadAsStreamAsync();
    using var source = new CancellationTokenSource();
    using var resume = new ManualResetEventSlim();
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    bool delivered = false;
    Http2Native.Read = (data, capacity) =>
    {
        entered.SetResult();
        if (!resume.Wait(timeout))
            throw new TimeoutException("read worker was never released");
        int n = Deliver(data, capacity);
        delivered = true;
        return n;
    };

    byte[] buffer = new byte[8];
    try
    {
        Task<int> pending = Read(stream, memory, buffer, offset, source.Token);
        await entered.Task.WaitAsync(timeout);
        source.Cancel();
        await ExpectCanceled(pending, source.Token);
        Check(Http2Native.Aborted, "read cancellation did not abort the call");
        Array.Fill(buffer, (byte)0xA5); // The caller can now reuse the entire array.
        stream.Dispose();
        Check(!Http2Native.Freed.Task.IsCompleted, "freed the call during an active read");
    }
    finally
    {
        resume.Set();
    }
    // Http2Call.Exit frees the handle after the read (including any offset copy).
    await Http2Native.Freed.Task.WaitAsync(timeout);
    Check(delivered, "worker never delivered the delayed bytes");
    return buffer.All(b => b == 0xA5);
}

async Task CheckNormalReads(bool memory)
{
    using var response = DnHttpBackend.Send(handler, request, default);
    Stream stream = await response.Content.ReadAsStreamAsync();
    using var source = new CancellationTokenSource();
    byte[] buffer = new byte[8];
    Http2Native.Read = (_, _) => throw new InvalidOperationException("pre-canceled read reached transport");
    var canceled = new CancellationToken(true);
    await ExpectCanceled(Read(stream, memory, buffer, 2, canceled), canceled);
    Check(!Http2Native.Aborted, "pre-canceled read aborted the call");
    Http2Native.Read = (_, n) => n == 0 ? 0 : throw new InvalidOperationException("expected zero-byte probe");
    Check(await stream.ReadAsync(buffer, 0, 0, source.Token) == 0, "zero-byte probe failed");

    Http2Native.Read = Deliver;
    foreach (var token in new[] { source.Token, CancellationToken.None })
    {
        Array.Fill(buffer, (byte)9);
        Check(await Read(stream, memory, buffer, 2, token) == 2, "incorrect short read");
        Check(buffer.AsSpan().SequenceEqual(new byte[] { 9, 9, 1, 2, 9, 9, 9, 9 }), "wrong offset or length");
    }
    Http2Native.Read = (_, _) => -1;
    try
    {
        await Read(stream, memory, buffer, 2, source.Token);
        throw new InvalidOperationException("transport failure unexpectedly succeeded");
    }
    catch (IOException) { }
}

async Task CheckNonArrayMemory(CancellationToken token)
{
    using var response = await DnHttpBackend.SendAsync(handler, request, default);
    var stream = await response.Content.ReadAsStreamAsync();
    const int size = 128 * 1024 + 3;
    using var owner = new PrivateMemory(size + 2);
    Memory<byte> destination = owner.Memory.Slice(1, size);
    int remaining = size;
    Http2Native.Read = (bytes, capacity) =>
    {
        int n = Math.Min(remaining, capacity);
        bytes.AsSpan(0, n).Fill(42);
        remaining -= n;
        return n;
    };
    await stream.ReadExactlyAsync(destination, token);
    Check(remaining == 0 && !destination.Span.ContainsAnyExcept((byte)42), "incomplete large read");
    Check(owner.Memory.Span[0] == 0 && owner.Memory.Span[^1] == 0, "overwrote guard bytes");
    Check(await stream.ReadAsync(destination, token) == 0, "expected EOF");
    Check(Http2Native.Freed.Task.IsCompletedSuccessfully, "handle retained after EOF");
}

file sealed class PrivateMemory(int size) : MemoryManager<byte>
{
    private byte[]? storage = new byte[size];
    public override Span<byte> GetSpan() => storage ?? throw new ObjectDisposedException(nameof(PrivateMemory));
    public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
    public override void Unpin() => throw new NotSupportedException();
    protected override void Dispose(bool disposing) => storage = null;
}
