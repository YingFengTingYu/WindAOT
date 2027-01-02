using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;

namespace WindAOT.Security;

public sealed partial class StreamPal
{
    private const int Block = 16384;
    private const int CanceledRead = -1;
    private Memory<byte> _readAhead;

    public int Read(byte[] buffer, int offset, int count) =>
        ReadCore(Segment(buffer, offset, count), false, default).GetAwaiter().GetResult();

    public int Read(Span<byte> buffer)
    {
        byte[] temp = new byte[Math.Min(Block, buffer.Length)];
        try
        {
            int n = Read(temp, 0, temp.Length);
            temp.AsSpan(0, n).CopyTo(buffer);
            return n;
        }
        finally { CryptographicOperations.ZeroMemory(temp); }
    }

    public Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        ReadCore(Segment(buffer, offset, count), true, token);

    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token) =>
        new(ReadCore(buffer, true, token));

    public void Write(byte[] buffer, int offset, int count) =>
        WriteCore(Segment(buffer, offset, count), false, default, false).GetAwaiter().GetResult();

    public void Write(ReadOnlySpan<byte> buffer)
    {
        byte[] temp = buffer.ToArray();
        try { Write(temp, 0, temp.Length); }
        finally { CryptographicOperations.ZeroMemory(temp); }
    }

    public Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
        WriteCore(Segment(buffer, offset, count), true, token, false);

    public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token) =>
        new(WriteCore(buffer, true, token, false));

    public Task ShutdownAsync() => WriteCore(default, true, default, true);

    private static Memory<byte> Segment(byte[] buffer, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return new Memory<byte>(buffer, offset, count);
    }

    private async Task<int> ReadCore(Memory<byte> buffer, bool useAsync, CancellationToken token)
    {
        bool buffered;
        lock (_gate)
        {
            RequireReady();
            if (_reading) throw new NotSupportedException("Concurrent TLS reads are not supported.");
            if (_peerClosed) return 0;
            _reading = true;
            buffered = !_readAhead.IsEmpty;
        }
        byte[]? probe = null;
        try
        {
            if (buffered)
            {
                if (buffer.IsEmpty) return 0;
                // MemoryManager.GetSpan can call back into this stream. Claim
                // the reader first and recheck the state after the callback.
                Span<byte> destination = buffer.Span;
                lock (_gate)
                {
                    CheckState();
                    int count = Math.Min(_readAhead.Length, destination.Length);
                    Span<byte> consumed = _readAhead.Span[..count];
                    consumed.CopyTo(destination);
                    CryptographicOperations.ZeroMemory(consumed);
                    _readAhead = count == _readAhead.Length ? default : _readAhead[count..];
                    return count;
                }
            }
            // A zero-byte read waits for authenticated plaintext or close_notify.
            // The transport alone cannot distinguish data from a partial record.
            Memory<byte> target = buffer.IsEmpty ? (probe = new byte[Block]) : buffer[..Math.Min(buffer.Length, Block)];
            int n = await Pump(Operation.Read, target, useAsync, token).ConfigureAwait(false);
            if (n != CanceledRead)
            {
                if (probe == null || n == 0) return n;
                lock (_gate)
                {
                    CheckState();
                    _readAhead = probe.AsMemory(0, n);
                    probe = null;
                }
                return 0;
            }
        }
        catch
        {
            if (!buffered) Fail();
            throw;
        }
        finally
        {
            if (probe != null) CryptographicOperations.ZeroMemory(probe);
            lock (_gate) _reading = false;
        }
        throw new OperationCanceledException(token);
    }

    private async Task WriteCore(ReadOnlyMemory<byte> buffer, bool useAsync, CancellationToken token, bool close)
    {
        token.ThrowIfCancellationRequested();
        lock (_gate)
        {
            RequireReady();
            if (_writing) throw new NotSupportedException("Concurrent TLS writes are not supported.");
            if (_shutdown || (!close && _peerClosed)) throw new InvalidOperationException("TLS writes are closed.");
            _writing = true;
            if (close) _shutdown = true;
        }
        try
        {
            if (close) await Pump(Operation.Shutdown, default, useAsync, token).ConfigureAwait(false);
            while (!buffer.IsEmpty)
            {
                int n = await Pump(Operation.Write, buffer[..Math.Min(buffer.Length, Block)], useAsync, token).ConfigureAwait(false);
                buffer = buffer[n..];
            }
        }
        catch { Fail(); throw; }
        finally { lock (_gate) _writing = false; }
    }

    // Serialize PAL calls only. One reader may be waiting in the managed
    // transport while one writer encrypts. No managed memory stays pinned
    // across a transport call or await. Only a cancelled transport read with
    // no outgoing flight is resumable. Handshakes and writes still fail closed.
    private async Task<int> Pump(Operation op, ReadOnlyMemory<byte> data, bool useAsync, CancellationToken token)
    {
        byte[]? input = null;
        while (true)
        {
            if (op != Operation.Read) token.ThrowIfCancellationRequested();
            int status, transferred;
            string? error = null;
            byte[]? flight;
            ReadOnlySpan<byte> bytes = data.Span;
            lock (_gate)
            {
                CheckState();
                status = Step(op, bytes, out transferred);
                flight = Drain();
                if (status < 0) error = Diagnostic();
                if (status == Native.PeerClosed && op == Operation.Read) _peerClosed = true;
                if (op == Operation.Read && flight != null && status >= 0)
                    throw Unsupported("post-handshake writes during a read");
            }
            if (flight != null)
            {
                if (useAsync) await _inner.WriteAsync(flight.AsMemory(), token).ConfigureAwait(false);
                else _inner.Write(flight, 0, flight.Length);
            }
            if (error != null)
            {
                if (op == Operation.Handshake) throw new AuthenticationException(error);
                throw new IOException(error);
            }
            if (status == 0)
            {
                if (op is Operation.Read or Operation.Write && (transferred <= 0 || transferred > data.Length))
                    throw new IOException("Invalid TLS progress.");
                GC.KeepAlive(_owner);
                return transferred;
            }
            if (status == Native.PeerClosed && op == Operation.Read) return 0;
            if (status != Native.NeedInput || op is not (Operation.Read or Operation.Handshake))
                throw new IOException("Unexpected TLS operation state.");
            // Process buffered records before testing cancellation, as SslStream
            // does. Mbed TLS retains any partial ciphertext across WANT_READ.
            if (op == Operation.Read && token.IsCancellationRequested) return CanceledRead;
            input ??= new byte[Block + 512];
            int read;
            try
            {
                read = useAsync ? await _inner.ReadAsync(input.AsMemory(), token).ConfigureAwait(false) :
                    _inner.Read(input, 0, input.Length);
            }
            catch (OperationCanceledException) when (op == Operation.Read && token.IsCancellationRequested)
            {
                return CanceledRead;
            }
            if (read <= 0 || read > input.Length)
            {
                if (op == Operation.Handshake) throw new AuthenticationException("Unexpected EOF during the TLS handshake.");
                throw new IOException("Transport closed without TLS close_notify.");
            }
            lock (_gate) { CheckState(); Feed(input, read); }
        }
    }

    // For WA_READ, data always originated as writable Memory<byte> in ReadCore.
    private unsafe int Step(Operation op, ReadOnlySpan<byte> data, out int transferred)
    {
        int n = 0, status;
        fixed (byte* p = data) status = Native.wa_tls_step(_native, (int)op, p, data.Length, &n);
        transferred = n;
        return status;
    }
    private unsafe byte[]? Drain()
    {
        int n = Native.wa_tls_drain(_native, null, 0);
        if (n == 0) return null;
        if (n < 0 || n > 1048576) throw new IOException("Invalid TLS flight length.");
        byte[] result = new byte[n];
        fixed (byte* p = result)
            if (Native.wa_tls_drain(_native, p, n) != n) throw new IOException("Could not drain TLS ciphertext.");
        return result;
    }
    private unsafe void Feed(byte[] input, int length)
    {
        fixed (byte* p = input)
            if (Native.wa_tls_feed(_native, p, length) != 0) throw new IOException("Could not feed TLS ciphertext.");
    }
}

internal static unsafe partial class Native
{
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern nint wa_tls_create(int server, int versions);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern void wa_tls_destroy(nint session);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_certificate(nint s, int kind, byte* der, int length);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_set_alpn(nint s, byte* protocols, int length);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_get_alpn(nint s, byte* protocol, int capacity);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_start(nint s, byte* dnsOrKey, int length);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_feed(nint s, byte* input, int length);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_drain(nint s, byte* output, int capacity);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_step(nint s, int op, byte* data, int length, int* transferred);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_peer(nint s, byte* der, int capacity);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_server_name(nint s, byte* name, int capacity);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_version(nint s);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_cipher(nint s);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern int wa_tls_error(nint s);
    [DllImport(Pal, CallingConvention = CallingConvention.Cdecl)] internal static extern uint wa_tls_verify_flags(nint s);
}
