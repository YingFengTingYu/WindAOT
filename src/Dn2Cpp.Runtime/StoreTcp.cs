using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Dn2Cpp.Runtime;

// The BCL still owns TcpClient, NetworkStream, their lifetime rules and
// argument checks. A Store StreamSocket does not expose a Winsock SOCKET.
internal static class StoreTcp
{
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr windaot_tcp_create();
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void windaot_tcp_free(IntPtr handle);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void windaot_tcp_close(IntPtr handle);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern int windaot_tcp_begin(IntPtr handle, int direction);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void windaot_tcp_cancel(IntPtr handle, int direction);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void windaot_tcp_end(IntPtr handle, int direction);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int windaot_tcp_connect(IntPtr handle, string address, string port);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern int windaot_tcp_read(IntPtr handle, [Out] byte[] data, int length, out int count);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern int windaot_tcp_write(IntPtr handle, byte[] data, int length, out int count);

    private static readonly ConditionalWeakTable<Socket, Connection> Connections = new();
    private const int Block = 16384;

    private sealed class Connection : SafeHandle
    {
        internal readonly AddressFamily Family;
        internal volatile bool Connected;

        internal Connection(AddressFamily family) : base(IntPtr.Zero, true)
        {
            Family = family;
            SetHandle(windaot_tcp_create());
            if (IsInvalid) throw new OutOfMemoryException();
        }

        public override bool IsInvalid => handle == IntPtr.Zero;
        protected override bool ReleaseHandle()
        {
            windaot_tcp_free(handle);
            return true;
        }

        internal void Stop()
        {
            // Close must interrupt a blocked reader before its lease ends.
            bool held = false;
            try
            {
                DangerousAddRef(ref held);
                windaot_tcp_close(handle);
                Connected = false;
                Dispose();
            }
            catch (ObjectDisposedException) { }
            finally { if (held) DangerousRelease(); }
        }
    }

    private sealed class Lease : IDisposable
    {
        private readonly Connection _connection;
        private readonly int _direction;
        private readonly CancellationTokenRegistration _registration;
        internal readonly IntPtr Handle;

        internal Lease(Connection connection, int direction, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            _connection = connection;
            _direction = direction;
            bool held = false, active = false;
            try
            {
                connection.DangerousAddRef(ref held);
                Handle = connection.DangerousGetHandle();
                int error = windaot_tcp_begin(Handle, direction);
                if (error != 0) throw new SocketException(error);
                active = true;
                _registration = token.Register(Cancel);
            }
            catch
            {
                if (active) windaot_tcp_end(Handle, direction);
                if (held) connection.DangerousRelease();
                throw;
            }
        }

        private void Cancel() => windaot_tcp_cancel(Handle, _direction);
        public void Dispose()
        {
            _registration.Dispose();
            windaot_tcp_end(Handle, _direction);
            _connection.DangerousRelease();
        }
    }

    private static Connection Get(Socket socket)
    {
        if (!Connections.TryGetValue(socket, out Connection? value) || value.IsClosed)
            throw new ObjectDisposedException(nameof(Socket));
        return value;
    }

    internal static void Create(Socket socket, SocketType type, ProtocolType protocol) =>
        Create(socket, AddressFamily.Unspecified, type, protocol);

    internal static void Create(Socket socket, AddressFamily family, SocketType type, ProtocolType protocol)
    {
        if (family is not (AddressFamily.Unspecified or AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
            || type != SocketType.Stream || protocol is not (ProtocolType.Tcp or ProtocolType.Unspecified))
            throw new PlatformNotSupportedException("The StreamSocket provider supports outbound IP TCP only.");
        Connections.Add(socket, new Connection(family));
    }

    internal static AddressFamily get_AddressFamily(Socket socket) => Get(socket).Family == AddressFamily.Unspecified
        ? AddressFamily.InterNetworkV6 : Get(socket).Family;
    internal static bool get_DualMode(Socket socket) => Get(socket).Family == AddressFamily.Unspecified;
    internal static SocketType get_SocketType(Socket socket) => SocketType.Stream;
    internal static ProtocolType get_ProtocolType(Socket socket) => ProtocolType.Tcp;
    internal static bool get_Blocking(Socket socket) => true;
    internal static bool get_CanTimeout(NetworkStream stream) => false;
    internal static bool get_Connected(Socket socket) =>
        Connections.TryGetValue(socket, out Connection? value) && value.Connected && !value.IsClosed;

    internal static void Dispose(Socket socket, bool disposing)
    {
        if (Connections.TryGetValue(socket, out Connection? connection)) connection.Stop();
    }

    private static void CheckCloseTimeout(int timeout)
    {
        if (timeout < -1) throw new ArgumentOutOfRangeException(nameof(timeout));
        if (timeout > 0) throw new PlatformNotSupportedException("StreamSocket does not support timed close.");
    }

    internal static void Close(Socket socket, int timeout)
    {
        CheckCloseTimeout(timeout);
        socket.Dispose();
    }

    internal static void Close(NetworkStream stream, int timeout)
    {
        // NetworkStream.Dispose(bool) calls InternalShutdown before Socket.Close.
        // Reject unsupported timeouts before either object changes state.
        CheckCloseTimeout(timeout);
        stream.Dispose();
    }

    internal static void InternalShutdown(Socket socket, SocketShutdown how)
    {
        if (how != SocketShutdown.Both) throw new PlatformNotSupportedException("StreamSocket cannot half-close.");
        Dispose(socket, true);
    }

    private static void Validate(Socket socket, int port)
    {
        if ((uint)port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (Get(socket).Connected) throw new SocketException((int)SocketError.IsConnected);
    }

    private static void Open(Socket socket, IPAddress[] addresses, int port, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        if (addresses.Length == 0) throw new ArgumentException("An address is required.", nameof(addresses));
        Validate(socket, port);
        var connection = Get(socket);
        using var lease = new Lease(connection, 1, token);
        if (connection.Connected) throw new SocketException((int)SocketError.IsConnected);
        int error = (int)SocketError.AddressFamilyNotSupported;
        foreach (var address in addresses)
        {
            ArgumentNullException.ThrowIfNull(address);
            if (connection.Family != AddressFamily.Unspecified && connection.Family != address.AddressFamily) continue;
            error = windaot_tcp_connect(lease.Handle, address.ToString(), port.ToString(CultureInfo.InvariantCulture));
            if (error == 0)
            {
                connection.Connected = true;
                return;
            }
            token.ThrowIfCancellationRequested();
            if (error == (int)SocketError.OperationAborted) break;
        }
        throw new SocketException(error);
    }

    internal static void Connect(Socket socket, string host, int port)
    {
        Validate(socket, port);
        Open(socket, Dns.GetHostAddresses(host), port, default);
    }
    internal static void Connect(Socket socket, IPAddress address, int port) => Open(socket, new[] { address }, port, default);
    internal static void Connect(Socket socket, IPAddress[] addresses, int port) => Open(socket, addresses, port, default);
    internal static void Connect(Socket socket, EndPoint endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (endpoint is not IPEndPoint ip) throw new PlatformNotSupportedException("Expected an IP endpoint.");
        Connect(socket, ip.Address, ip.Port);
    }

    internal static Task ConnectAsync(Socket socket, string host, int port) => ConnectAsync(socket, host, port, default).AsTask();
    internal static Task ConnectAsync(Socket socket, IPAddress address, int port) => ConnectAsync(socket, address, port, default).AsTask();
    internal static Task ConnectAsync(Socket socket, IPAddress[] addresses, int port) => ConnectAsync(socket, addresses, port, default).AsTask();
    internal static Task ConnectAsync(Socket socket, EndPoint endpoint) => ConnectAsync(socket, endpoint, default).AsTask();
    internal static async ValueTask ConnectAsync(Socket socket, string host, int port, CancellationToken token)
    {
        Validate(socket, port);
        var addresses = await Dns.GetHostAddressesAsync(host, token).ConfigureAwait(false);
        await ConnectAsync(socket, addresses, port, token).ConfigureAwait(false);
    }
    internal static ValueTask ConnectAsync(Socket socket, IPAddress address, int port, CancellationToken token) =>
        ConnectAsync(socket, new[] { address }, port, token);
    internal static ValueTask ConnectAsync(Socket socket, IPAddress[] addresses, int port, CancellationToken token) =>
        new(Task.Run(() => Open(socket, addresses, port, token), token));
    internal static ValueTask ConnectAsync(Socket socket, EndPoint endpoint, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (endpoint is not IPEndPoint ip) throw new PlatformNotSupportedException("Expected an IP endpoint.");
        return ConnectAsync(socket, ip.Address, ip.Port, token);
    }

    private static void Check(int error, CancellationToken token)
    {
        if (error == 0) return;
        token.ThrowIfCancellationRequested();
        throw new SocketException(error);
    }

    private static int Read(Socket socket, Span<byte> destination, SocketFlags flags, CancellationToken token)
    {
        if (flags != SocketFlags.None) throw new PlatformNotSupportedException("Unsupported StreamSocket read flags.");
        var connection = Get(socket);
        if (!connection.Connected) throw new SocketException((int)SocketError.NotConnected);
        if (destination.IsEmpty) return 0;
        using var lease = new Lease(connection, 0, token);
        var data = new byte[Math.Min(destination.Length, Block)];
        Check(windaot_tcp_read(lease.Handle, data, data.Length, out int count), token);
        data.AsSpan(0, count).CopyTo(destination);
        return count;
    }

    private static int Write(Socket socket, ReadOnlySpan<byte> source, SocketFlags flags, CancellationToken token)
    {
        if (flags != SocketFlags.None) throw new PlatformNotSupportedException("Unsupported StreamSocket write flags.");
        var connection = Get(socket);
        if (!connection.Connected) throw new SocketException((int)SocketError.NotConnected);
        if (source.IsEmpty) return 0;
        using var lease = new Lease(connection, 1, token);
        var data = new byte[Math.Min(source.Length, Block)];
        int total = source.Length;
        while (!source.IsEmpty)
        {
            int n = Math.Min(source.Length, data.Length);
            source.Slice(0, n).CopyTo(data);
            Check(windaot_tcp_write(lease.Handle, data, n, out int sent), token);
            source = source.Slice(sent);
        }
        return total;
    }

    internal static int Receive(Socket socket, byte[] data, int offset, int count, SocketFlags flags)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Read(socket, data.AsSpan(offset, count), flags, default);
    }
    internal static int Receive(Socket socket, byte[] data) => Receive(socket, data, SocketFlags.None);
    internal static int Receive(Socket socket, byte[] data, SocketFlags flags)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Read(socket, data, flags, default);
    }
    internal static int Receive(Socket socket, Span<byte> data) => Read(socket, data, SocketFlags.None, default);
    internal static int Receive(Socket socket, Span<byte> data, SocketFlags flags) => Read(socket, data, flags, default);
    internal static int Send(Socket socket, byte[] data, int offset, int count, SocketFlags flags)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Write(socket, data.AsSpan(offset, count), flags, default);
    }
    internal static int Send(Socket socket, byte[] data) => Send(socket, data, SocketFlags.None);
    internal static int Send(Socket socket, byte[] data, SocketFlags flags)
    {
        ArgumentNullException.ThrowIfNull(data);
        return Write(socket, data, flags, default);
    }
    internal static int Send(Socket socket, ReadOnlySpan<byte> data) => Write(socket, data, SocketFlags.None, default);
    internal static int Send(Socket socket, ReadOnlySpan<byte> data, SocketFlags flags) => Write(socket, data, flags, default);

    internal static ValueTask<int> ReceiveAsync(Socket socket, Memory<byte> data, CancellationToken token) =>
        ReceiveAsync(socket, data, SocketFlags.None, false, token);
    internal static ValueTask<int> ReceiveAsync(Socket socket, Memory<byte> data, SocketFlags flags, CancellationToken token) =>
        ReceiveAsync(socket, data, flags, false, token);
    internal static ValueTask<int> SendAsync(Socket socket, ReadOnlyMemory<byte> data, CancellationToken token) =>
        SendAsync(socket, data, SocketFlags.None, token);
    internal static ValueTask<int> SendAsync(Socket socket, ReadOnlyMemory<byte> data, SocketFlags flags, CancellationToken token) =>
        new(Task.Run(() => Write(socket, data.Span, flags, token), token));
    internal static ValueTask<int> ReceiveAsync(Socket socket, Memory<byte> data, SocketFlags flags, bool stream, CancellationToken token) =>
        new(Task.Run(() =>
        {
            try { return Read(socket, data.Span, flags, token); }
            catch (SocketException ex) when (stream) { throw new IOException("StreamSocket read failed.", ex); }
        }, token));
    internal static ValueTask SendAsyncForNetworkStream(Socket socket, ReadOnlyMemory<byte> data, SocketFlags flags, CancellationToken token) =>
        new(Task.Run(() =>
        {
            try { Write(socket, data.Span, flags, token); }
            catch (SocketException ex) { throw new IOException("StreamSocket write failed.", ex); }
        }, token));
}
