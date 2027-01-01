using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

// An external manifest is an explicit trust decision. Its own digests protect
// against drift. It has no authority to add entries to the compiler's lock.
internal sealed partial class RuntimePack
{
    internal const string ExternalFormat = "windaot-external-v1";
    internal const string ExternalCoreIdentity =
        "System.Private.CoreLib, Version=11.0.0.0, Culture=neutral, PublicKeyToken=7cec85d7bea7798e";

    private RuntimePack(TargetProfile profile, string root, bool legacy)
    {
        Root = root;
        Rid = profile.ImplementationIdentifier!;
        Bundled = true;
        Flavor = "CoreCLR";
        GlobalizationLibrary = string.Empty;
        using var doc = JsonDocument.Parse(Capture(Path.Combine(root, Manifest)),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var header = doc.RootElement;
        if (header.GetPropertyCount() != 6 || header.GetProperty("format").GetString() != ExternalFormat ||
            header.GetProperty("tfm").GetString() != RuntimeBaseline.Tfm ||
            header.GetProperty("contract").GetString() != RuntimeBaseline.Contract)
            throw new InvalidDataException($"Expected {ExternalFormat} for {RuntimeBaseline.Tfm} and {RuntimeBaseline.Contract}.");
        ExternalSource = header.GetProperty("source").GetString();
        BaseVersion = header.GetProperty("version").GetString()!;
        if (string.IsNullOrWhiteSpace(ExternalSource) || ExternalSource.Length > 160 || ExternalSource.Any(char.IsControl)
            || !System.Version.TryParse(BaseVersion, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0
            || parsed.ToString() != BaseVersion || $"net{parsed.Major}.{parsed.Minor}" != RuntimeBaseline.Tfm)
            throw new InvalidDataException("Expected an external source identifier and matching major.minor.patch version.");

        var targets = header.GetProperty("targets");
        if (!targets.TryGetProperty(Rid, out var entry))
            throw new InvalidDataException($"The external runtime pack has no target '{Rid}'.");
        foreach (var member in targets.EnumerateObject())
        {
            var p = ExternalProfile(member.Name);
            CheckExternalProfile(p, member.Value);
        }
        Version = entry.GetProperty("implementationVersion").GetString()!;
        // Implementation versions are also a single path component for notices.
        if (Version == null || Version.Length > 160 || Version.EndsWith('.') ||
            Version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')) ||
            (Version != BaseVersion && (!Version.StartsWith(BaseVersion + "-", StringComparison.Ordinal) ||
                Version.Length == BaseVersion.Length + 1)))
            throw new InvalidDataException($"CoreLib implementation version must match external base {BaseVersion}.");

        string target = Path.Combine(root, "targets", Rid);
        FrameworkDirectory = Path.Combine(target, "managed");
        LoadLayer(FrameworkDirectory, entry.GetProperty("managedSha256").GetString()!, exact: true);
        if (!Assemblies.ContainsKey("System.Private.CoreLib") || !Assemblies.ContainsKey("System.Runtime"))
            throw new InvalidDataException("External pack requires System.Private.CoreLib and System.Runtime.");
        RequireDigest(CoreLibSha256, entry.GetProperty("coreLibSha256"), CoreLib);
        // IsIOS and the Darwin ReadyToRun marker are identical for device
        // and simulator arm64. Do not permit re-labelling a known vendor DLL.
        if (profile.IsApple && RuntimeBaseline.OfficialCoreTarget(CoreLibSha256) is { } vendor && vendor != Rid)
            throw new InvalidDataException($"External CoreLib for {vendor} cannot be used as {Rid}.");
        ExternalManagedAssets.Check(profile, Version, _assemblies);

        var notices = entry.GetProperty("notices");
        string noticeDir = Path.Combine(target, "notices");
        if (notices.GetPropertyCount() != 0)
        {
            if (notices.GetPropertyCount() != 2 || !notices.TryGetProperty("LICENSE.TXT", out _) ||
                !notices.TryGetProperty("THIRD-PARTY-NOTICES.TXT", out _))
                throw new InvalidDataException("Invalid external runtime notices.");
            _notices = noticeDir;
            CaptureGroup(_notices, notices);
        }
        else if (Directory.Exists(noticeDir)) throw new InvalidDataException("Undeclared external notices.");

        var native = entry.GetProperty("native");
        string directory = Path.Combine(target, "native");
        if (native.GetPropertyCount() == 0)
        {
            if (Directory.Exists(directory)) throw new InvalidDataException($"Undeclared external PAL files for {Rid}.");
            _native = [];
        }
        else
        {
            var files = CaptureGroup(directory, native, profile.IsApple ? profile : null);
            foreach (string file in files)
            {
                if (profile.System == TargetSystem.Linux)
                    ExternalLinuxPal.Check(file, profile);
                else if (profile.System == TargetSystem.Android)
                    AndroidPackPal.Check(File.ReadAllBytes(file), Path.GetFileName(file),
                        (System.Runtime.InteropServices.Architecture)profile.ArchitectureCode, legacy ? null : profile.AndroidApi);
            }
            // The r16b deployment uses only the built-in Bionic PAL.
            _native = legacy ? [] : files;
            if (!legacy && profile.System == TargetSystem.Android)
                GlobalizationLibrary = Path.Combine(directory, "libSystem.Globalization.Native.so");
        }
    }

    internal static TargetProfile ExternalProfile(string rid)
    {
        const string experimental = "windaot-experimental-android-";
        TargetProfile profile;
        if (rid.StartsWith(experimental, StringComparison.Ordinal))
            profile = TargetProfile.Resolve("android", null, rid[experimental.Length..], null);
        else
        {
            string? libc = rid.StartsWith("linux-musl-", StringComparison.Ordinal) ? "musl" :
                rid.StartsWith("linux-bionic-", StringComparison.Ordinal) ? "bionic" : null;
            int dash = libc != null ? "linux-".Length + libc.Length : rid.IndexOf('-');
            if (dash <= 0) throw new InvalidDataException($"Invalid external target '{rid}'.");
            string cpu = rid[(dash + 1)..];
            string os = rid[..dash];
            profile = TargetProfile.Resolve(os == "win" ? "windows" : libc != null ? "linux" : os,
                cpu == "arm" ? "arm32" : cpu, null, null, linuxLibc: libc);
        }
        if (profile.ImplementationIdentifier != rid) throw new InvalidDataException($"Invalid external target '{rid}'.");
        return profile;
    }

    internal static string[] ExternalCapabilities(TargetProfile profile, IEnumerable<string> names)
    {
        var files = names.Order(StringComparer.Ordinal).ToArray();
        var capabilities = new List<string> { profile.Libc };
        if (files.Length == 0) return capabilities.ToArray();
        if (profile.IsApple) return [profile.Libc, .. files.Select(ApplePackPal.Capability)];
        if (profile.System == TargetSystem.Android && !profile.UsesPrivateAndroidPack)
        {
            string[] basic = ["libSystem.Globalization.Native.so", "libSystem.Native.so"];
            if (files.SequenceEqual(basic)) return [profile.Libc, "globalization", "system"];
            if (files.SequenceEqual([.. basic, AndroidPackPal.CryptoJar, AndroidPackPal.CryptoLibrary]))
                return [profile.Libc, "globalization", "system", "android-crypto"];
        }
        if (profile.System != TargetSystem.Linux)
            throw new InvalidDataException($"Unsupported external PAL for {profile.ImplementationIdentifier}.");
        foreach (string file in files)
            capabilities.Add(file switch
            {
                "libSystem.Native.a" => "system",
                "libSystem.Globalization.Native.a" => "globalization",
                "libSystem.Security.Cryptography.Native.OpenSsl.a" => "openssl-static",
                OpenSslLibrary => "openssl-dynamic",
                _ => throw new InvalidDataException($"Unknown external PAL file '{file}'.")
            });
        return capabilities.ToArray();
    }

    private static void CheckExternalProfile(TargetProfile p, JsonElement t)
    {
        string? Text(string key) => t.GetProperty(key).GetString();
        int Number(string key) => t.GetProperty(key).GetInt32();
        if (t.GetPropertyCount() != 19 || Text("platform") != p.Platform || Text("cpu") != p.Architecture ||
            Text("abi") != p.Abi || Text("instructionSet") != p.InstructionSet || Text("libc") != p.Libc ||
            Text("dataModel") != p.DataModel || Number("architectureCode") != p.ArchitectureCode ||
            Number("pointerBits") != p.PointerBits || Number("cLongBits") != p.CLongBits || Number("nFloatBits") != p.NFloatBits ||
            Text("byteOrder") != (p.Endian == ByteOrder.Big ? "big" : "little") ||
            Text("flavor") != "CoreCLR" || Text("coreLibIdentity") != ExternalCoreIdentity)
            throw new InvalidDataException($"External target ABI or CoreLib identity mismatch for {p.ImplementationIdentifier}.");
        string[] capabilities = ExternalCapabilities(p, t.GetProperty("native").EnumerateObject().Select(item => item.Name));
        if (!capabilities.SequenceEqual(t.GetProperty("capabilities").EnumerateArray().Select(x => x.GetString())))
            throw new InvalidDataException($"External PAL capabilities mismatch for {p.ImplementationIdentifier}.");
    }
}
