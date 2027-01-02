using System.Net;
using System.Net.Sockets;

if (!Dns.GetHostAddresses("localhost").Any(IPAddress.IsLoopback))
    throw new InvalidOperationException("Local name resolution failed");
Console.WriteLine("Localhost resolved");
try
{
    var answer = Dns.ResolveAddresses("localhost", AddressFamily.InterNetwork);
    if (!answer.Records.Any(record => IPAddress.IsLoopback(record.Address)))
        throw new InvalidOperationException("No loopback A record");
    Console.WriteLine("Localhost DNS record returned");
    return 0;
}
catch (PlatformNotSupportedException e)
{
    Console.WriteLine("DNS record queries unsupported: " + e.Message);
    return 77;
}
