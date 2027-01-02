using System.Collections.Frozen;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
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
    internal bool OfficialWindowsApp { get; init; }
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

    // The two official Windows 11.0.1 security libraries retain complete IL
    // alongside ReadyToRun code. Recheck the precise bytes given to the IL
    // reader against the locked inventory, without admitting mixed-mode input
    // from an application, an external runtime or a different target.
    internal void CheckSecurityReadyToRun(string name, byte[] image)
    {
        if (!OfficialWindowsApp || Platform != "windows" || WindowsAppModel == null ||
            name is not ("System.Security.Cryptography" or "System.Net.Security") ||
            !Paths.TryGetValue(name, out var file) ||
            Convert.ToHexString(SHA256.HashData(image)) != _hashes[Path.GetFullPath(file)])
            throw new InvalidDataException($"Expected the locked Windows app implementation of {name}.");

        var machine = Cpu switch
        {
            TargetCpu.X86 => Machine.I386,
            TargetCpu.X64 => Machine.Amd64,
            TargetCpu.Arm64 => Machine.Arm64,
            _ => throw new InvalidDataException("No official Windows app ReadyToRun pack for " + Cpu)
        };
        using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
        var headers = pe.PEHeaders;
        var cor = headers.CorHeader;
        if (headers.CoffHeader.Machine != machine || cor == null ||
            cor.Flags != (CorFlags.ILLibrary | CorFlags.StrongNameSigned) ||
            cor.VtableFixupsDirectory.Size != 0 || cor.ExportAddressTableJumpsDirectory.Size != 0 ||
            cor.EntryPointTokenOrRelativeVirtualAddress != 0 || cor.ManagedNativeHeaderDirectory.Size < 16)
            throw new InvalidDataException($"Unexpected ReadyToRun target or CLR header in {name}.");

        // READYTORUN_HEADER from dotnet/runtime src/coreclr/inc/readytorun.h.
        // Lock 26.1 and the flags observed in the audited standalone libraries
        // (platform-neutral IL, skip type validation, nonshared P/Invokes,
        // multimodule version bubble). No composite or stripped-IL images.
        var native = cor.ManagedNativeHeaderDirectory;
        var reader = pe.GetSectionData(native.RelativeVirtualAddress).GetReader();
        if (reader.RemainingBytes < native.Size || reader.ReadUInt32() != 0x00525452 ||
            reader.ReadUInt16() != 26 || reader.ReadUInt16() != 1 || reader.ReadUInt32() != 0x4b ||
            16L + 12L * reader.ReadUInt32() != native.Size)
            throw new InvalidDataException($"Unexpected ReadyToRun IL layout in {name}.");
    }
}
