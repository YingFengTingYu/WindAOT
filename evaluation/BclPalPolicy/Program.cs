using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

// Exercise the public BCL through real managed entry points. The portable
// provider can parse a certificate but has no production chain or TLS engine.
if (ChainPal.BuildChain() != 42)
    throw new InvalidOperationException("Application type mistaken for a framework PAL.");

using var wire = new MemoryStream();
using var stream = new SslStream(wire, leaveInnerStreamOpen: true);
try
{
    stream.AuthenticateAsClient("example.test");
    return 1;
}
catch (PlatformNotSupportedException error)
{
    Console.WriteLine(error.Message);
    if (!error.Message.Contains("WindAOT SslStream") || wire.Length != 0 || stream.IsAuthenticated)
        return 2;
}

if (args.Length != 0)
{
    using var certificate = X509CertificateLoader.LoadCertificate(File.ReadAllBytes(args[0]));
    using var chain = new X509Chain();
    try
    {
        _ = chain.Build(certificate);
        return 3;
    }
    catch (PlatformNotSupportedException error)
    {
        Console.WriteLine(error.Message);
        if (!error.Message.Contains("WindAOT X509Chain")) return 4;
    }
}
Console.WriteLine("PASS no authentication, no chain, no bytes sent");
return 0;

namespace System.Security.Cryptography.X509Certificates
{
    internal static class ChainPal
    {
        internal static int BuildChain() => 42;
    }
}
