using System.Net;
using System.Net.NetworkInformation;

internal static partial class Program
{
    private static void LoopbackInterface()
    {
        NetworkInterface loopback = NetworkInterface.GetAllNetworkInterfaces()
            .First(adapter => adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback);
        var properties = loopback.GetIPProperties();
        var ipv4 = properties.GetIPv4Properties();
        Check(ipv4.Index == NetworkInterface.LoopbackInterfaceIndex && ipv4.Index > 0 && ipv4.Mtu > 0,
            "loopback index and MTU");
        Check(properties.UnicastAddresses.Any(a => a.Address.Equals(IPAddress.Loopback) && a.PrefixLength == 8),
            "loopback address and prefix");
        var counters = loopback.GetIPStatistics();
        Check(counters.BytesReceived >= 0 && counters.BytesSent >= 0, "loopback byte counters");
#pragma warning disable CA1416 // The BSD implementation cannot report these fields.
        Unsupported(() => _ = ipv4.IsDhcpEnabled, "per-interface DHCP status");
        Unsupported(() => _ = counters.OutgoingPacketsDiscarded, "outgoing discard count");
#pragma warning restore CA1416
        Console.WriteLine("PASS loopback interface counters and properties");
    }
}
