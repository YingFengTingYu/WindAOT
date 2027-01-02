using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
#if HOST_PROBE
using System.Runtime.InteropServices;
using Dns = Dn2Cpp.Runtime.WindowsDns;

var dll = NativeLibrary.Load(args[0]);
NativeLibrary.SetDllImportResolver(typeof(Dns).Assembly,
    (name, _, _) => name == "__Internal" ? dll : IntPtr.Zero);
#endif

// Do not log any local names or addresses.
if (string.IsNullOrWhiteSpace(Dns.GetHostName()) || Dns.GetHostAddresses("").Length == 0)
    throw new Exception("Missing local network information.");
var addresses = Dns.GetHostAddresses("localhost");
Check(addresses, AddressFamily.Unspecified);
Check(await Dns.GetHostAddressesAsync("localhost"), AddressFamily.Unspecified);
#if !HOST_PROBE
var request = Dns.BeginGetHostAddresses("localhost", null, null);
Check(Dns.EndGetHostAddresses(request), AddressFamily.Unspecified);
#endif
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
Check(await Dns.GetHostAddressesAsync("localhost", timeout.Token), AddressFamily.Unspecified);
foreach (var family in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
{
    bool present = false;
    foreach (IPAddress address in addresses)
        if (address.AddressFamily == family) present = true;
    if (present)
    {
        Check(Dns.GetHostAddresses("localhost", family), family);
        Check(await Dns.GetHostAddressesAsync("localhost", family, timeout.Token), family);
    }
}
Check(Dns.GetHostAddresses("127.0.0.1"), AddressFamily.InterNetwork);
Check(await Dns.GetHostAddressesAsync("::1"), AddressFamily.InterNetworkV6);
if (Dns.GetHostAddresses("::1", AddressFamily.InterNetwork).Length != 0 ||
    (await Dns.GetHostAddressesAsync("127.0.0.1", AddressFamily.InterNetworkV6, default)).Length != 0 ||
    Dns.GetHostAddresses("fe80::1%7")[0].ScopeId != 7)
    throw new Exception("Wrong literal family or scope.");

try { Dns.GetHostAddresses(null!); throw new Exception("Accepted null."); }
catch (ArgumentNullException) { }
try { _ = Dns.GetHostAddressesAsync("0.0.0.0"); throw new Exception("Accepted any."); }
catch (ArgumentException) { }
try { Dns.GetHostAddresses("::"); throw new Exception("Accepted IPv6 any."); }
catch (ArgumentException) { }
try { _ = Dns.GetHostAddressesAsync("a\0b"); throw new Exception("Accepted embedded NUL."); }
catch (ArgumentException) { }
try { Dns.GetHostAddresses(new string('a', 255)); throw new Exception("Accepted long name."); }
catch (ArgumentOutOfRangeException) { }
try { Dns.GetHostAddresses("unused.invalid"); throw new Exception("Accepted reserved name."); }
catch (SocketException ex) when (ex.SocketErrorCode == SocketError.HostNotFound) { }
var missing = Dns.GetHostAddressesAsync("unused.INVALID.");
try { await missing; throw new Exception("Resolved a reserved name."); }
catch (SocketException ex) when (ex.SocketErrorCode == SocketError.HostNotFound) { }

using var cancelled = new CancellationTokenSource();
cancelled.Cancel();
var stopped = Dns.GetHostAddressesAsync("127.0.0.1", cancelled.Token);
if (!stopped.IsCanceled) throw new Exception("Ignored pre-cancellation.");
try { await stopped; throw new Exception("Cancellation was lost."); }
catch (OperationCanceledException ex) when (ex.CancellationToken == cancelled.Token) { }
#if LEGACY_APP
// These methods are deliberately not forwarded to endpoint lookup.
Refused(() => Dns.GetHostEntry(IPAddress.Loopback));
Refused(() => Dns.GetHostEntry("localhost"));
Refused(() => Dns.GetHostEntryAsync(IPAddress.Loopback).GetAwaiter().GetResult());
Refused(() => Dns.GetHostEntryAsync("localhost").GetAwaiter().GetResult());
#endif
#if LEGACY_APP || UWP_APP
Refused(() => Dns.ResolvePtr(IPAddress.Loopback));
Refused(() => Dns.ResolveAddresses("localhost"));
using (var resolver = new DnsResolver())
    Refused(() => resolver.ResolveTxt("localhost"));

static void Refused(Action action)
{
    try { action(); throw new Exception("Missing platform refusal."); }
    catch (PlatformNotSupportedException) { }
}
#endif
#if HOST_PROBE
// Ensure a token cancelled after registration but before WinRT activation
// aborts the native lookup. The managed race below also exercises disposal.
IntPtr call = windaot_dns_create();
if (call == IntPtr.Zero) throw new OutOfMemoryException();
try
{
    windaot_dns_cancel(call);
    if (windaot_dns_lookup(call, "localhost") != 995)
        throw new Exception("Ignored a cancelled native operation.");
}
finally { windaot_dns_free(call); }

[DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
static extern IntPtr windaot_dns_create();
[DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
static extern void windaot_dns_free(IntPtr call);
[DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)]
static extern void windaot_dns_cancel(IntPtr call);
[DllImport("__Internal", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
static extern int windaot_dns_lookup(IntPtr call, string host);

// Race cancellation with real WinRT completions. A completed lookup may win.
for (int i = 0; i < 128; i++)
{
    using var source = new CancellationTokenSource();
    var pending = Dns.GetHostAddressesAsync("localhost", source.Token);
    Thread.SpinWait(i * 50);
    source.Cancel();
    try { Check(await pending, AddressFamily.Unspecified); }
    catch (OperationCanceledException ex) when (ex.CancellationToken == source.Token && pending.IsCanceled) { }
}
#endif
Console.WriteLine("PASS forward DNS, local names, families, validation and cancellation");
// Some older Store CRTs do not forward console output. A second desktop
// control run can verify this exact point was reached via its process status.
return args.Length == 1 && args[0] == "--verify-exit" ? 73 : 0;

static void Check(IPAddress[] values, AddressFamily family)
{
    if (values.Length == 0) throw new Exception("Missing loopback.");
    for (int i = 0; i < values.Length; i++)
    {
        IPAddress address = values[i];
        if (!IPAddress.IsLoopback(address) || (family != AddressFamily.Unspecified && address.AddressFamily != family))
            throw new Exception("Unexpected endpoint.");
        for (int j = 0; j < i; j++)
            if (values[j].Equals(address)) throw new Exception("Duplicate endpoint.");
    }
}
