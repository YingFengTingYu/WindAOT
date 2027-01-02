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
    // boundaries. Desktop Windows and UWP key handles stay in the system PAL.
    internal static ManagedCryptoRoute TlsRoute(this CryptoProvider provider, string platform, string? choice,
        string? windowsModel = null)
    {
        if (platform == "windows" && windowsModel is "uwp" or "store" or "phone80" or "phone81")
        {
            if (provider != CryptoProvider.Platform && !(provider == CryptoProvider.MbedTls && windowsModel != "uwp"))
                throw new ArgumentException($"Unsupported --crypto-backend for {windowsModel}. " +
                    "Use auto or system, or select portable on Store and Phone 8.x.");
            return choice?.ToLowerInvariant() switch
            {
                null or "disabled" => ManagedCryptoRoute.Disabled,
                "mbedtls" when windowsModel == "uwp" || provider == CryptoProvider.MbedTls => ManagedCryptoRoute.MbedTls,
                _ => throw new ArgumentException($"Unsupported --tls-provider '{choice}' for {windowsModel}. " +
                    "The Windows app SDK does not expose Schannel's SSPI stream API. " +
                    "Use disabled or explicitly select mbedtls. Store and Phone 8.x also require --crypto-backend portable.")
            };
        }
        if (platform != "linux" && provider != CryptoProvider.Platform)
            throw new ArgumentException($"Use --crypto-backend auto or system for {platform}.");
        return (provider, choice?.ToLowerInvariant()) switch
        {
            (_, "disabled") or (CryptoProvider.Disabled, null) => ManagedCryptoRoute.Disabled,
            (CryptoProvider.Platform, null or "system") => ManagedCryptoRoute.Framework,
            (CryptoProvider.OpenSsl, null or "openssl") => ManagedCryptoRoute.OpenSsl,
            (CryptoProvider.Platform, "mbedtls") when platform is "windows" or "android" => ManagedCryptoRoute.MbedTls,
            (CryptoProvider.MbedTls, "mbedtls") => ManagedCryptoRoute.MbedTls,
            // Existing portable primitive builds did not opt into a managed TLS PAL.
            (CryptoProvider.MbedTls, null) => ManagedCryptoRoute.Unavailable,
            _ => throw new ArgumentException($"Unsupported --tls-provider '{choice}' for {platform} with --crypto-backend {provider.NativeBackend()}. " +
                (platform switch
                {
                    "linux" => "Use auto with system, openssl with openssl, portable with mbedtls, or disable TLS.",
                    "windows" or "android" => "Use system, mbedtls or disabled.",
                    _ => "Use system or disabled. --portable-http selects only the HTTP transport."
                }))
        };
    }

    // --tls-provider remains the default for both APIs. Packaged Windows
    // exposes certificate validation and stream security in different API
    // partitions. An override changes public X509Chain, never TLS peer trust.
    internal static ManagedCryptoRoute ChainRoute(this CryptoProvider provider, string platform, string? choice,
        string? windowsModel, ManagedCryptoRoute tls)
    {
        if (choice == null) return tls;
        if (platform != "windows" || windowsModel is not ("uwp" or "store" or "phone80" or "phone81"))
            throw new ArgumentException("--chain-provider requires a packaged Windows target.");
        return choice.ToLowerInvariant() switch
        {
            "disabled" => ManagedCryptoRoute.Disabled,
            "system" when windowsModel == "uwp" => ManagedCryptoRoute.Framework,
            "mbedtls" when windowsModel == "uwp" || provider == CryptoProvider.MbedTls => ManagedCryptoRoute.MbedTls,
            _ => throw new ArgumentException($"Unsupported --chain-provider '{choice}' for {windowsModel}. " +
                "Use disabled, system on UWP, or mbedtls (requires --crypto-backend portable on Store and Phone 8.x).")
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
