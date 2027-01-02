using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

try
{
    var loopback = NetworkInterface.GetAllNetworkInterfaces()
        .FirstOrDefault(x => x.NetworkInterfaceType == NetworkInterfaceType.Loopback)
        ?? throw new InvalidOperationException("No loopback interface");
    var stats = loopback.GetIPStatistics();
    var properties = loopback.GetIPProperties();
    var ipv4 = properties.GetIPv4Properties();
    if (stats.BytesReceived < 0 || stats.BytesSent < 0 || ipv4.Index <= 0 ||
        ipv4.IsAutomaticPrivateAddressingActive ||
        !properties.UnicastAddresses.Any(a => a.Address.Equals(IPAddress.Loopback) && a.PrefixLength == 8))
        throw new InvalidOperationException("Missing loopback information");
    Console.WriteLine("Local loopback addresses and counters available");
    return 0;
}
catch (PlatformNotSupportedException e)
{
    Console.WriteLine("Network interface reporting unsupported: " + e.Message);
    return 77;
}
