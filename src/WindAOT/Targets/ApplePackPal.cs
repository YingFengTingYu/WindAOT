using Dn2Cpp;

namespace WindAOT;

// Each PAL must be a single-slice BSD ar archive. A CPU match cannot distinguish
// arm64 macOS, iOS and the simulator. Check each object, including members
// without symbols, and read actual definitions rather than scanning strings.
internal sealed record ApplePackPal(Version Minimum, HashSet<string> Symbols, HashSet<string> MinipalImports)
{
    private static (string Capability, string Prefix) Describe(string archive) => archive switch
    {
        "libSystem.Native.a" => ("system", "SystemNative_"),
        "libaotminipal.a" => ("minipal", "minipal_"),
        "libSystem.Globalization.Native.a" => ("globalization", "GlobalizationNative_"),
        "libSystem.Net.Security.Native.a" => ("net-security", "NetSecurityNative_"),
        "libSystem.Security.Cryptography.Native.Apple.a" => ("apple-crypto", "AppleCryptoNative_"),
        _ => throw new InvalidDataException($"Unknown Apple PAL file '{archive}'.")
    };
    internal static string Capability(string archive) => Describe(archive).Capability;

    internal static ApplePackPal Read(ReadOnlySpan<byte> data, string file, TargetProfile profile)
    {
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        var imports = new HashSet<string>(StringComparer.Ordinal);
        Version minimum = AppleStaticArchive.ReadSlice(data, file, profile, symbols, imports);
        string prefix = Describe(Path.GetFileName(file)).Prefix;
        if (!symbols.Any(s => s.StartsWith(prefix, StringComparison.Ordinal)))
            throw new InvalidDataException($"Missing {prefix} exports in Apple PAL {file}.");
        imports.ExceptWith(symbols);
        return new(minimum, symbols, imports);
    }
}
