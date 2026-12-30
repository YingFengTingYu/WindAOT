using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

internal sealed partial class RuntimePack
{
    // Version 1 is the exact input set audited by evaluation/AndroidHistorical/Pack.
    // A servicing update needs another cross-RID audit. A locally built CoreLib
    // varies by compiler, so check its platform IL and build metadata separately.
    private const string LegacyManifest = "windaot-pack.json";
    private const string RuntimeRevision = "ee358105ac01d75539f3b08a5afd8230664af4ff";
    private const string VmrRevision = "d203efbcc95e6e682202de9bfe890a1bfd20a3f9";
    private const string CommonIL = "9FEAC219B5682523A70A97D88E26EAE89E00E980805EDF7706C1C11CF8721786";

    // Frozen .NET 11.0.1 compatibility data, shared with evaluation/AndroidHistorical/Pack.
    // These packs can only be selected explicitly and are never donors for new bundles.
    private static string LegacyInventory(string rid) => rid switch
    {
        "android-arm" => "efd63eff184a91981bffd4ccb21990883d0542a267881d821ba8951b91a6d365",
        "android-arm64" => "5c486fb2f4166dcd1dd2219bf4500543301d10c448f44f0ab8234d76fdb2f00e",
        "android-x86" => "e40cff0c1d100824ef7c5fb9c033ac5796ffa8a7f3c8677982676b403f3cebb9",
        "android-x64" => "044915512256ce2f5c4f0a3d510820f6175caa1e022ee1cf8e67d71813c1fe2b",
        _ => throw new InvalidDataException($"Unknown legacy Android runtime {rid}.")
    };

    private static string LegacyX86Pal(string name) => name switch
    {
        "libSystem.Native.so" => "A44E5181145F256958FCE1A447A76C7E063B8D97B92A5BF10745BA53445320BE",
        "libSystem.Globalization.Native.so" => "208CBCA3FC96312564A3CA9168BDC18EF27C32E1ED8690DA872BE1CDC0917862",
        _ => throw new InvalidDataException($"Unknown legacy Android native library {name}.")
    };

    internal static RuntimePack ResolveManagedOnly(TargetProfile profile, string? selection)
    {
        if (profile.System != TargetSystem.Android)
            throw new ArgumentException("An Android implementation pack requires an Android target.");
        if (!profile.UsesPrivateAndroidPack)
            throw new ArgumentException($"Expected a private Android target, got {profile.RuntimeIdentifier}.");
        if (string.IsNullOrWhiteSpace(selection))
            throw new ArgumentException($"Use --runtime-pack with a private pack collection for {profile.Abi}.");
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selection));
        if (!File.Exists(Path.Combine(path, LegacyManifest)))
            path = Path.Combine(path, profile.Abi, "framework");
        try
        {
            return new RuntimePack(path, profile);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
            or IOException or BadImageFormatException or InvalidDataException or OverflowException or FormatException)
        {
            throw new InvalidDataException($"Invalid experimental Android pack for {profile.Abi} at '{path}': {e.Message}", e);
        }
    }

    private RuntimePack(string framework, TargetProfile profile)
    {
        Root = Path.GetDirectoryName(framework) ?? throw new InvalidDataException("Expected a framework directory.");
        FrameworkDirectory = framework;
        Rid = profile.ImplementationIdentifier!;
        Flavor = "Mono";
        Version = "11.0.1-windaot.experimental." + profile.Abi;
        GlobalizationLibrary = string.Empty;
        _native = [];

        var (code, name, isa, fp) = profile.Cpu switch
        {
            TargetCpu.Armv5 => (100, "WindArmV5TE", "ARMv5TE AAPCS", "soft"),
            TargetCpu.Mips => (101, "WindMipsO32", "MIPS32r1 O32", "hard"),
            TargetCpu.Mips64 => (102, "WindMipsN64", "MIPS64r6 N64 NaN2008", "hard"),
            TargetCpu.RiscV64 => ((int)Architecture.RiscV64, nameof(Architecture.RiscV64), "RV64GC LP64D", "hard"),
            _ => throw new ArgumentException("Expected an experimental Android ABI.")
        };
        int bits = profile.PointerBits!.Value;
        using var doc = JsonDocument.Parse(Capture(Path.Combine(framework, LegacyManifest)),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var m = doc.RootElement;
        int schema = m.GetProperty("schemaVersion").GetInt32();
        if (schema is not (1 or 2) || (schema == 2 && !m.GetProperty("numericsDelaySigned").GetBoolean()) ||
            m.GetProperty("version").GetString() != "11.0.1" ||
            m.GetProperty("targetOS").GetString() != "android" || m.GetProperty("abi").GetString() != profile.Abi ||
            m.GetProperty("runtimeIdentifier").GetString() != Rid || m.GetProperty("pointerBits").GetInt32() != bits ||
            m.GetProperty("byteOrder").GetString() != "little" || m.GetProperty("architectureCode").GetInt32() != code ||
            m.GetProperty("isa").GetString() != isa || m.GetProperty("floatAbi").GetString() != fp ||
            m.GetProperty("runtimeCommit").GetString() != RuntimeRevision ||
            m.GetProperty("vmrCommit").GetString() != VmrRevision || !m.GetProperty("coreLibDelaySigned").GetBoolean())
            throw new InvalidDataException($"Expected the audited Android {profile.Abi} pack for {isa}.");
        const string numerics = "System.Runtime.Numerics";
        byte[]? numbers = null;
        using var common = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var asset in m.GetProperty("files").EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            string file = asset.Name;
            if (file.Length <= 4 || !file.EndsWith(".dll", StringComparison.Ordinal) ||
                !char.IsAsciiLetterOrDigit(file[0]) || file.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_')))
                throw new InvalidDataException($"Invalid assembly file name '{file}'.");
            string path = Path.Combine(framework, file);
            byte[] bytes = Capture(path);
            if (!_assemblies.TryAdd(file[..^4], path) ||
                !string.Equals(_hashes[path], asset.Value.GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Duplicate or changed assembly '{file}'.");
            if (file == CoreLib)
            {
                CheckPrivateAssembly(bytes, code, bits, name, isa, fp, profile.Abi, coreHash: null);
                continue;
            }
            if (schema == 2 && file == numerics + ".dll")
            {
                numbers = bytes;
                continue;
            }
            common.AppendData(Encoding.UTF8.GetBytes(file + "\0"));
            common.AppendData(Convert.FromHexString(_hashes[path]));
        }
        if (!_assemblies.ContainsKey("System.Private.CoreLib") || (numbers != null) != (schema == 2) ||
            _assemblies.Count != (schema == 2 ? 180 : 179) ||
            Directory.GetFileSystemEntries(framework).Length != _assemblies.Count + 1 ||
            Convert.ToHexString(common.GetHashAndReset()) != CommonIL)
            throw new InvalidDataException("Expected the verified .NET 11 Android common IL subset and a matching CoreLib.");
        if (numbers != null)
            CheckPrivateAssembly(numbers, code, bits, name, isa, fp, profile.Abi, _hashes[CoreLibPath]);
    }

    private void CheckPrivateAssembly(byte[] bytes, int code, int bits, string name, string isa, string fp,
        string abi, string? coreHash)
    {
        bool core = coreHash == null;
        string assembly = core ? "System.Private.CoreLib" : "System.Runtime.Numerics";
        ulong token = core ? 0x7cec85d7bea7798eUL : 0xb03f5f7f11d50a3aUL;
        using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(bytes));
        if (!pe.HasMetadata || pe.PEHeaders.CoffHeader.Machine != Machine.I386 ||
            pe.PEHeaders.CorHeader is not { } cor || cor.Flags != CorFlags.ILOnly ||
            cor.ManagedNativeHeaderDirectory.Size != 0 || cor.StrongNameSignatureDirectory.Size <= 0)
            throw new BadImageFormatException($"Expected an IL-only, delay-signed Android Mono {assembly}.");
        var md = pe.GetMetadataReader();
        var def = md.GetAssemblyDefinition();
        if (!md.StringComparer.Equals(def.Name, assembly) || !def.Culture.IsNil ||
            (def.Flags & AssemblyFlags.PublicKey) == 0 || TargetFrameworkAssets.PublicKeyToken(md, def) != token ||
            def.Version.ToString() != "11.0.0.0" || TargetFrameworkAssets.FileVersion(md, def) != "11.0.1.0" ||
            (core && TargetFrameworkAssets.RuntimePackVersion(md) != Version))
            throw new BadImageFormatException($"Unexpected {assembly} identity for {Version}.");
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WindAOT.Experimental"] = "true", ["WindAOT.RuntimeIdentifier"] = Rid, ["WindAOT.AndroidABI"] = abi,
            ["WindAOT.PointerBits"] = bits == 32 ? "32" : "64", ["WindAOT.ByteOrder"] = "little",
            ["WindAOT.ISA"] = isa, ["WindAOT.FloatABI"] = fp, ["WindAOT.Architecture"] = name,
            ["WindAOT.ArchitectureCode"] = code.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["WindAOT.RuntimeCommit"] = RuntimeRevision, ["WindAOT.VmrCommit"] = VmrRevision
        };
        if (coreHash != null)
        {
            expected.Add("WindAOT.CoreLibSHA256", coreHash.ToLowerInvariant());
            if (md.AssemblyReferences.Count != 1 ||
                !TargetFrameworkAssets.IsCoreLibReference(md, md.AssemblyReferences.Single()))
                throw new BadImageFormatException($"Unexpected dependencies for {assembly}.");
        }
        foreach (var handle in def.GetCustomAttributes())
        {
            var attribute = md.GetCustomAttribute(handle);
            if (!TargetFrameworkAssets.IsReflectionAttribute(md, attribute, "AssemblyMetadataAttribute")) continue;
            var value = md.GetBlobReader(attribute.Value);
            if (value.ReadUInt16() != 1 || value.ReadSerializedString() is not { } key)
                throw new BadImageFormatException($"Malformed {assembly} metadata.");
            if (!key.StartsWith("WindAOT.", StringComparison.Ordinal)) continue;
            if (!expected.Remove(key, out string? required) || value.ReadSerializedString() != required ||
                value.RemainingBytes != 2 || value.ReadUInt16() != 0)
                throw new BadImageFormatException($"{assembly} metadata mismatch for {key}.");
        }
        if (expected.Count != 0) throw new BadImageFormatException($"Missing experimental {assembly} metadata.");
        if (core) AndroidPackMetadata.CheckCoreLib(pe, md, code, bits / 8, mono: true);
    }
}
