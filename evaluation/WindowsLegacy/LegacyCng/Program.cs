using System.Security.Cryptography;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

byte[] hash = SHA256.HashData("WindAOT"u8);
Console.WriteLine("Portable SHA-256 completed");
try
{
    // A transient provider operation. No key container, credentials or store.
    using var algorithm = new ECDsaCng(256);
    byte[] signature = algorithm.SignHash(hash);
    if (!algorithm.VerifyHash(hash, signature))
        throw new InvalidOperationException("Signature verification failed");
    Console.WriteLine("CNG signature round trip passed");
    return 0;
}
catch (PlatformNotSupportedException e)
{
    Console.WriteLine("CNG signature provider unsupported: " + e.Message);
    return 77;
}
