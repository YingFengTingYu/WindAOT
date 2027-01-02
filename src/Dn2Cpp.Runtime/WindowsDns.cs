using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Dn2Cpp.Runtime;

// Forward lookups on Store 8.x and Phone 8.x. Endpoint pairs cannot answer PTR
// queries or supply a canonical host entry, so do not substitute those methods.
internal static class WindowsDns
{
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr windaot_dns_create();
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void windaot_dns_free(IntPtr call);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern void windaot_dns_cancel(IntPtr call);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int windaot_dns_lookup(IntPtr call, string? host);
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr windaot_dns_item(IntPtr call, int index);

    // A null input asks for the local host name. The public API accepts an
    // empty string for local interface addresses but rejects a null string.
    internal static string GetHostName()
    {
        IntPtr call = Start(null, default);
        try
        {
            string name = Marshal.PtrToStringUni(windaot_dns_item(call, 0))!;
            int dot = name.IndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }
        finally { windaot_dns_free(call); }
    }

    internal static IPAddress[] GetHostAddresses(string hostNameOrAddress) =>
        GetHostAddresses(hostNameOrAddress, AddressFamily.Unspecified);

    internal static IPAddress[] GetHostAddresses(string hostNameOrAddress, AddressFamily family)
    {
        ArgumentNullException.ThrowIfNull(hostNameOrAddress);
        return Literal(hostNameOrAddress, family) ?? Resolve(hostNameOrAddress, family, default);
    }

    internal static Task<IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress) =>
        GetHostAddressesAsync(hostNameOrAddress, AddressFamily.Unspecified, default);

    internal static Task<IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress, CancellationToken cancellationToken) =>
        GetHostAddressesAsync(hostNameOrAddress, AddressFamily.Unspecified, cancellationToken);

    internal static Task<IPAddress[]> GetHostAddressesAsync(string hostNameOrAddress, AddressFamily family,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hostNameOrAddress);
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled<IPAddress[]>(cancellationToken);
        IPAddress[]? literal = Literal(hostNameOrAddress, family);
        if (literal != null) return Task.FromResult(literal);
        return Task.Run(() => Resolve(hostNameOrAddress, family, cancellationToken), cancellationToken);
    }

    // Match Dns's immediate errors, including for the Task overloads.
    private static IPAddress[]? Literal(string hostNameOrAddress, AddressFamily family)
    {
        if (IPAddress.TryParse(hostNameOrAddress, out IPAddress? address))
        {
            if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
                throw new ArgumentException("An unspecified address cannot be resolved.", nameof(hostNameOrAddress));
            return Matches(address, family) ? new[] { address } : Array.Empty<IPAddress>();
        }
        if (hostNameOrAddress.Length > 255 || (hostNameOrAddress.Length == 255 && hostNameOrAddress[254] != '.'))
            throw new ArgumentOutOfRangeException("hostName");
        if (hostNameOrAddress.Contains('\0'))
            throw new ArgumentException("Invalid character in host name.", "hostName");
        return null;
    }

    private static bool Matches(IPAddress address, AddressFamily family) =>
        family == AddressFamily.Unspecified || address.AddressFamily == family;

    private static IPAddress[] Resolve(string host, AddressFamily family, CancellationToken token)
    {
        if (family != AddressFamily.Unspecified && family != AddressFamily.InterNetwork &&
            family != AddressFamily.InterNetworkV6)
            throw new SocketException((int)SocketError.AddressFamilyNotSupported);

        // .NET 11 special-use names (RFC 6761). Never send these to a resolver
        // outside the host, even if the platform does not recognize the suffix.
        string name = host.EndsWith('.') ? host.Substring(0, host.Length - 1) : host;
        if (name.Equals("invalid", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase))
            throw new SocketException((int)SocketError.HostNotFound);
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            host = "localhost";

        IntPtr call = Start(host, token);
        try
        {
            var result = new List<IPAddress>();
            for (int i = 0; ; ++i)
            {
                IntPtr item = windaot_dns_item(call, i);
                if (item == IntPtr.Zero) break;
                if (!IPAddress.TryParse(Marshal.PtrToStringUni(item), out IPAddress? ip))
                    throw new SocketException((int)SocketError.NoRecovery);
                if (Matches(ip, family) && !result.Contains(ip)) result.Add(ip);
            }
            token.ThrowIfCancellationRequested();
            return result.ToArray();
        }
        finally { windaot_dns_free(call); }
    }

    private static IntPtr Start(string? host, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IntPtr call = windaot_dns_create();
        if (call == IntPtr.Zero) throw new OutOfMemoryException();
        try
        {
            // Dispose joins a racing cancellation callback before the handle
            // can be freed, including when the native operation failed.
            using var registration = token.Register(() => windaot_dns_cancel(call));
            int error = windaot_dns_lookup(call, host);
            token.ThrowIfCancellationRequested();
            if (error != 0) throw new SocketException(error);
            return call;
        }
        catch
        {
            windaot_dns_free(call);
            throw;
        }
    }
}
