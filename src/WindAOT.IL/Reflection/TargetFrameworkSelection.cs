using System.Collections.Frozen;
using System.Security.Cryptography;

namespace Dn2Cpp;

/// <summary>Compiler-verified provenance shared by reference resolution, ILDiet and resource lookup.
/// Only the pack resolver can attest membership. A user-supplied path list cannot grant it.</summary>
public sealed class TargetFrameworkSelection
{
    private readonly FrozenDictionary<string, string> _hashes;
    internal IReadOnlyDictionary<string, string> Paths { get; }
    internal string Identity { get; }
    internal string Platform { get; }
    internal int? PointerBits { get; init; }
    internal TargetCpu Cpu { get; init; }
    internal bool AppleSimulator { get; init; }
    internal string? WindowsAppModel { get; }
    internal bool UsePortableAppCrypto => WindowsAppModel is "store" or "phone80" or "phone81"
        && Crypto == CryptoProvider.MbedTls;
    internal CryptoProvider Crypto { get; }
    internal ManagedCryptoRoute Tls { get; }
    internal ManagedCryptoRoute Chain { get; }

    internal TargetFrameworkSelection(string platform, string identity, IReadOnlyDictionary<string, string> assemblies,
        IReadOnlyDictionary<string, string> hashes, CryptoProvider crypto, string? tlsProvider = null,
        string? windowsAppModel = null, string? chainProvider = null)
    {
        WindowsAppModel = windowsAppModel;
        Tls = crypto.TlsRoute(platform, tlsProvider, windowsAppModel);
        Chain = crypto.ChainRoute(platform, chainProvider, windowsAppModel, Tls);
        Crypto = crypto;
        Platform = platform;
        Identity = identity;
        Paths = assemblies.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _hashes = assemblies.Values.ToFrozenDictionary(Path.GetFullPath, path => hashes[path],
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    // Classify original inputs before the trimmer copies or rewrites them. Carry
    // ordinals through rewriting rather than inferring trust from a new directory.
    internal HashSet<int> Classify(IReadOnlyList<string> paths, string? platform)
    {
        if (platform != Platform)
            throw new InvalidDataException($"Expected target OS {Platform}, got '{platform}'.");
        var result = new HashSet<int>();
        for (int i = 0; i < paths.Count; i++)
        {
            string path = Path.GetFullPath(paths[i]);
            if (!_hashes.TryGetValue(path, out string? expected)) continue;
            using var stream = File.OpenRead(path);
            if (Convert.ToHexString(SHA256.HashData(stream)) != expected)
                throw new InvalidDataException($"Target assembly changed after resolution: {path}");
            result.Add(i);
        }
        return result;
    }
}
