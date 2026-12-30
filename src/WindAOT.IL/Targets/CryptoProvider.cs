namespace Dn2Cpp;

// A managed provider decision belongs to the target image. Support for
// certificate parsing or curl transport grants neither of these operations.
internal enum CryptoProvider { Platform, OpenSsl, MbedTls, Disabled }
internal enum ManagedCryptoOperation { CertificateChain, StreamTls }
internal enum ManagedCryptoRoute { Framework, OpenSsl, Unavailable }

internal static class CryptoPolicy
{
    internal static CryptoProvider Parse(string option) => option.ToLowerInvariant() switch
    {
        "auto" => CryptoProvider.Platform,
        "openssl" => CryptoProvider.OpenSsl,
        "portable" or "mbedtls" => CryptoProvider.MbedTls,
        "disabled" => CryptoProvider.Disabled,
        _ => throw new ArgumentException("Use --crypto-backend auto, openssl, portable (mbedtls) or disabled.")
    };

    internal static string NativeBackend(this CryptoProvider provider) => provider switch
    {
        CryptoProvider.Platform => "AUTO",
        CryptoProvider.OpenSsl => "OPENSSL",
        CryptoProvider.MbedTls => "PORTABLE",
        CryptoProvider.Disabled => "DISABLED",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };

    internal static ManagedCryptoRoute Route(this CryptoProvider provider, ManagedCryptoOperation operation) =>
        (provider, operation) switch
        {
            (CryptoProvider.Platform, _) => ManagedCryptoRoute.Framework,
            (CryptoProvider.OpenSsl, ManagedCryptoOperation.CertificateChain or ManagedCryptoOperation.StreamTls) =>
                ManagedCryptoRoute.OpenSsl,
            // A future provider must opt in separately for each managed contract.
            _ => ManagedCryptoRoute.Unavailable
        };
}
