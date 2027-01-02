using Dn2Cpp;

namespace WindAOT;

internal sealed partial class RuntimePack
{
    private readonly Dictionary<string, ApplePackPal> _applePal = new(StringComparer.Ordinal);
    private readonly string? _applePackageRoot;

    // Thin tools may resolve a Microsoft CoreCLR package directly in a NuGet
    // cache. Only take the locked PAL from the same cache, RID and version.
    private string FindAppleNativePackage()
    {
        string? core = Path.GetDirectoryName(Root);
        const string prefix = "microsoft.netcore.app.runtime.";
        if (Path.GetFileName(Root) == Version && Path.GetFileName(core) == prefix + Rid &&
            Path.GetDirectoryName(core) is { } cache)
        {
            string package = Path.Combine(cache, prefix + "nativeaot." + Rid);
            if (Directory.Exists(Path.Combine(package, Version, "runtimes", Rid, "native"))) return package;
        }
        throw new InvalidDataException($"Missing companion NativeAOT PAL for {Rid} {Version}. " +
            $"Use tools/Bcl/pack.py create --target {Rid} to assemble a complete --runtime-pack.");
    }

    private void CheckAppleDeployment(TargetProfile profile, IEnumerable<string>? linked = null)
    {
        // Before IL analysis only System.Native and a supplied minipal are
        // unconditional links. Check optional PALs once the imports are known.
        linked ??= ["libSystem.Native.a", "libaotminipal.a"];
        var minimum = AppleTarget.VersionNumber(profile.MinOS!, "--min-os");
        foreach (string file in linked)
            if (_applePal.TryGetValue(file, out var pal) && pal.Minimum > minimum)
                throw new InvalidDataException($"The {Rid} PAL {file} requires --min-os " +
                    $"{pal.Minimum.ToString(pal.Minimum.Build == 0 ? 2 : 3)} or later, got {profile.MinOS}. " +
                    "For an older deployment supply an --external-runtime-pack built for that OS.");
    }

    internal void ValidateApplePal(string directory, TargetProfile profile)
    {
        if (!profile.IsApple || Rid != profile.ImplementationIdentifier)
            throw new InvalidDataException($"Expected a matching Apple target for {Rid}.");
        var linked = new HashSet<string>(StringComparer.Ordinal);
        void Require(string library, string symbol)
        {
            if (!_applePal.TryGetValue(library, out var pal))
            {
                // The per-app adapter in dn2cpp_apple_pal.cmake calls the
                // mandatory System.Native CSPRNG checked below. Never mask
                // missing exports in an actual Apple crypto archive.
                string adapters = Path.Combine(directory, "apple-pal-adapters.txt");
                if (library == "libSystem.Security.Cryptography.Native.Apple.a" &&
                    symbol == "AppleCryptoNative_GetRandomBytes" && File.Exists(adapters) &&
                    File.ReadAllLines(adapters) is ["AppleCryptoNative_GetRandomBytes"]) return;
                throw new InvalidDataException($"The selected {Rid} pack lacks {library} required by {symbol}.");
            }
            if (!pal.Symbols.Contains(symbol))
                throw new InvalidDataException($"Missing Apple PAL export '{symbol}' in {Rid}/{library}.");
            linked.Add(library);
        }

        // The native runtime also uses these without an IL call site.
        Require("libSystem.Native.a", "SystemNative_GetCryptographicallySecureRandomBytes");
        Require("libSystem.Native.a", "SystemNative_CreateAutoreleasePool");
        Require("libSystem.Native.a", "SystemNative_DrainAutoreleasePool");
        foreach (string line in File.ReadLines(Path.Combine(directory, "apple-pal-imports.txt")))
        {
            if (line.Split('\t') is not [var library, var symbol] || symbol.Length == 0)
                throw new InvalidDataException($"Malformed Apple PAL import '{line}'.");
            Require(library + ".a", symbol);
        }
        // A custom PAL may include minipal in the same archive. Otherwise
        // the link must supply the referenced functions and TLS variables.
        if (_applePal.ContainsKey("libaotminipal.a")) linked.Add("libaotminipal.a");
        CheckAppleDeployment(profile, linked);
        foreach (string name in linked)
            foreach (string symbol in _applePal[name].MinipalImports)
                if (!linked.Any(file => _applePal[file].Symbols.Contains(symbol)))
                    throw new InvalidDataException($"The {Rid} PAL {name} requires '{symbol}'. " +
                        "Supply a matching libaotminipal.a or a self-contained PAL.");
    }
}
