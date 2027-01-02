using System.Net.NetworkInformation;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

try
{
    var addresses = IPGlobalProperties.GetIPGlobalProperties().GetUnicastAddresses();
    if (addresses.Count == 0) throw new InvalidOperationException("No local unicast addresses");
    Console.WriteLine("Stable address query completed");
    return 0;
}
catch (PlatformNotSupportedException e)
{
    Console.WriteLine("Stable address notification unsupported: " + e.Message);
    return 77;
}
