namespace Dn2Cpp;

// A managed provider decision belongs to the target image. Support for
// certificate parsing or curl transport grants neither of these operations.
internal enum CryptoProvider { Platform, OpenSsl, MbedTls, Disabled }
internal enum ManagedCryptoOperation { CertificateChain, StreamTls }
internal enum ManagedCryptoRoute { Framework, OpenSsl, MbedTls, Unavailable, Disabled }

internal static class CryptoPolicy
{
    internal static CryptoProvider Parse(string option) => option.ToLowerInvariant() switch
    {
        "auto" or "system" => CryptoProvider.Platform,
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

    // Primitive/key storage and the chain/stream PAL have different platform
    // boundaries. Windows and Apple key handles stay in their system PALs.
    internal static ManagedCryptoRoute TlsRoute(this CryptoProvider provider, string platform, string? choice)
    {
        if (platform != "linux" && provider != CryptoProvider.Platform)
            throw new ArgumentException($"Alternate --crypto-backend providers require a Linux target. Use auto or system for {platform}.");
        bool platformKeys = platform is "windows" or "android" || AppleTarget.SystemFor(platform) != null;
        return (provider, choice?.ToLowerInvariant()) switch
        {
            (_, "disabled") or (CryptoProvider.Disabled, null) => ManagedCryptoRoute.Disabled,
            (CryptoProvider.Platform, null or "system") => ManagedCryptoRoute.Framework,
            (CryptoProvider.OpenSsl, null or "openssl") => ManagedCryptoRoute.OpenSsl,
            (CryptoProvider.Platform, "mbedtls") when platformKeys => ManagedCryptoRoute.MbedTls,
            (CryptoProvider.MbedTls, "mbedtls") => ManagedCryptoRoute.MbedTls,
            // Existing portable primitive builds did not opt into a managed TLS PAL.
            (CryptoProvider.MbedTls, null) => ManagedCryptoRoute.Unavailable,
            _ => throw new ArgumentException($"Unsupported --tls-provider '{choice}' for {platform} with --crypto-backend {provider.NativeBackend()}. " +
                (platform switch
                {
                    "linux" => "Use auto with system, openssl with openssl, portable with mbedtls, or disable TLS.",
                    _ when platformKeys => "Use system, mbedtls or disabled.",
                    _ => "Use system or disabled. --portable-http selects only the HTTP transport."
                }))
        };
    }

    internal static string NativeTls(this ManagedCryptoRoute route) => route switch
    {
        ManagedCryptoRoute.Framework => "SYSTEM",
        ManagedCryptoRoute.OpenSsl => "OPENSSL",
        ManagedCryptoRoute.MbedTls => "MBEDTLS",
        ManagedCryptoRoute.Unavailable => "UNAVAILABLE",
        ManagedCryptoRoute.Disabled => "DISABLED",
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };
}
