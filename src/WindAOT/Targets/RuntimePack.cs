using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

internal sealed partial class RuntimePack
{
    private const string Package = "Microsoft.NETCore.App.Runtime.";
    private const string CoreLib = "System.Private.CoreLib.dll";
    internal const string OpenSslLibrary = "libSystem.Security.Cryptography.Native.OpenSsl.so";
    private readonly Dictionary<string, string> _hashes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (Version Version, ulong Token)> _identities = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _native;
    private readonly string? _notices;
    private const string Manifest = "windaot-runtime.json";

    internal string Root { get; }
    internal string Rid { get; }
    internal string Version { get; }
    internal string Flavor { get; }
    internal string CoreLibPath => _assemblies["System.Private.CoreLib"];
    internal string FrameworkDirectory { get; }
    internal IReadOnlyDictionary<string, string> Assemblies => _assemblies;
    internal IReadOnlyList<string> NativeLibraries => _native;
    internal string GlobalizationLibrary { get; }
    internal string GlobalizationHash => _hashes[GlobalizationLibrary];
    internal string AssetHash(string path) => _hashes[path];

    internal string AndroidCryptoAsset(string name) =>
        _native.SingleOrDefault(path => Path.GetFileName(path) == name)
        ?? throw new InvalidDataException($"The selected {Rid} pack lacks the Android cryptography PAL ({name}).");

    internal void ValidateAndroidCrypto(string directory, TargetProfile profile)
    {
        string[] imports = File.ReadAllLines(Path.Combine(directory, "android-crypto-imports.txt"));
        if (imports.Length == 0) return;
        AndroidCryptoAsset(AndroidPackPal.CryptoJar);
        AndroidPackPal.CheckCrypto(File.ReadAllBytes(AndroidCryptoAsset(AndroidPackPal.CryptoLibrary)),
            profile.PointerBits == 64, imports);
    }
    internal string Origin => External ? "external" : Flavor == "Mono" ? "legacy" : SourceBuilt ? "source" : "official";
    internal string BaseVersion { get; } = RuntimeBaseline.Version;
    internal bool External => ExternalSource != null;
    internal string? ExternalSource { get; }
    internal string? ManifestSha256 => Bundled ? _hashes[Path.Combine(Root, Manifest)] : null;
    internal string LinuxPalMode => Bundled ? (_native.Length == 0 ? "builtin" : "bundled") : "external";
    // OPENSSL resolves an optional, app-local shared library on first use.
    // Never borrow the official digest for a user-maintained external pack.
    internal string? OpenSslLibrarySha256
    {
        get
        {
            if (!Rid.StartsWith("linux-", StringComparison.Ordinal)) return null;
            if (External)
                return _native.FirstOrDefault(f => Path.GetFileName(f) == OpenSslLibrary) is { } path
                    ? _hashes[path].ToLowerInvariant() : null;
            return RuntimeBaseline.HasOfficial(Rid) &&
                RuntimeBaseline.Package(Rid).GetProperty("native").TryGetProperty(OpenSslLibrary, out var value)
                ? value.GetString() : null;
        }
    }
    internal void WritePalHashes(Utf8JsonWriter json)
    {
        if (!Bundled)
        {
            RuntimeBaseline.Package("nativeaot." + Rid).GetProperty("native").WriteTo(json);
            return;
        }
        json.WriteStartObject();
        foreach (string file in _native.Order(StringComparer.Ordinal))
            json.WriteString(Path.GetFileName(file), _hashes[file].ToLowerInvariant());
        json.WriteEndObject();
    }
    internal bool SourceBuilt { get; }
    internal bool Bundled { get; }
    internal string CoreLibSha256 => _hashes[CoreLibPath];
    internal string ManagedSha256 => Inventory(_assemblies.Values);
    internal TargetFrameworkSelection? Selection(TargetProfile profile, CryptoProvider crypto = CryptoProvider.Platform,
        string? tlsProvider = null)
    {
        if (profile.ImplementationIdentifier != Rid)
            throw new InvalidDataException($"Framework {Rid} cannot be used for target {profile.ImplementationIdentifier}.");
        if (profile.IsApple) CheckAppleDeployment(profile);
        if (crypto == CryptoProvider.OpenSsl && profile.System == TargetSystem.Linux && OpenSslLibrarySha256 == null)
            throw new InvalidDataException($"The {Rid} runtime pack lacks a declared dynamic OpenSSL PAL ({OpenSslLibrary}).");
        var tls = crypto.TlsRoute(profile.Platform, tlsProvider);
        if (profile.System == TargetSystem.Android && tls == ManagedCryptoRoute.MbedTls)
        {
            AndroidCryptoAsset(AndroidPackPal.CryptoLibrary);
            AndroidCryptoAsset(AndroidPackPal.CryptoJar);
        }
        if (Origin == "legacy" && tlsProvider != null)
            throw new InvalidDataException("Explicit TLS providers require a verified CoreCLR pack.");
        return Origin == "legacy" ? null :
            new(profile.Platform, $"{RuntimeBaseline.Contract}/{Origin}/{Rid}/{Version}/{ManagedSha256}/{crypto.NativeBackend()}/{tls.NativeTls()}",
                _assemblies, _hashes, crypto, tlsProvider)
                { PointerBits = profile.PointerBits, Cpu = profile.Cpu, AppleSimulator = profile.Apple?.Simulator == true };
    }
    internal static string? Installed => FindInstalledPack(AppContext.BaseDirectory);

    internal static string? FindInstalledPack(string toolDirectory)
    {
        string path = Path.Combine(toolDirectory, "packs");
        // Directory.Exists also returns false for a file or an inaccessible
        // installation. Only an absent installation permits thin-tool lookup.
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new InvalidDataException($"Expected a regular installed runtime pack directory at '{path}'.");
        if (!IsBundle(path)) throw new InvalidDataException($"Incomplete installed runtime bundle: {path} lacks {Manifest}.");
        return path;
    }
    internal static bool IsBundle(string? path) => path != null && File.Exists(Path.Combine(path, Manifest));

    // The SDK capture supplies XA and JNI bootstrap code tied to the exact
    // product patch. Source CoreLib has a target suffix but uses that same
    // locked Android PAL. External v1 does not yet declare an XA contract.
    internal bool MatchesAndroidSdk(string rid, string version) =>
        !External && Flavor == "CoreCLR" && Rid == rid && BaseVersion == version &&
        RuntimeBaseline.HasOfficial(rid) && rid.StartsWith("android-", StringComparison.Ordinal) &&
        GlobalizationLibrary.Length != 0 && NativeLibraries.Count != 0;

    internal static RuntimePack ResolveTarget(TargetProfile profile, string? selection, bool legacy = false,
        string? sdkVersion = null, bool invariant = false, bool external = false)
    {
        string rid = profile.ImplementationIdentifier ?? throw new ArgumentException("Select a concrete target CPU.");
        if (external && !IsBundle(selection))
            throw new InvalidDataException($"External runtime pack for {rid} requires {Manifest}. No other source will be searched.");
        selection ??= Installed;
        bool bundle = IsBundle(selection);
        bool android = profile.System == TargetSystem.Android;
        if (android && !bundle)
        {
            // Old private collections and Mono packs remain explicit compatibility inputs.
            // New targets (including x86) must not discover a Mono framework implicitly.
            if (selection == null && (profile.UsesPrivateAndroidPack || profile.Cpu == TargetCpu.X86))
                throw Missing(rid);
            if (profile.UsesPrivateAndroidPack)
                return ResolveManagedOnly(profile, selection);
            return Resolve(rid, profile.AndroidApi, selection, sdkVersion, managedOnly: legacy);
        }
        if (!bundle && !RuntimeBaseline.HasOfficial(rid))
            throw Missing(rid);
        selection ??= Find(Package + rid) ?? throw Missing(rid);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selection));
        try
        {
            var pack = external ? new RuntimePack(profile, root, legacy) : new RuntimePack(profile, root, bundle, legacy);
            if (sdkVersion != null && !pack.MatchesAndroidSdk(rid, sdkVersion))
                throw new InvalidDataException($"The Android SDK capture needs the locked {rid} CoreCLR {sdkVersion} with its SDK PAL.");
            if (android && !invariant && pack.GlobalizationLibrary.Length == 0)
                throw new InvalidDataException($"No audited globalization PAL for {rid}. Use --invariant-globalization true.");
            return pack;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
            or IOException or InvalidDataException or BadImageFormatException or OverflowException or FormatException)
        {
            throw new InvalidDataException($"Invalid runtime pack for {rid} at '{root}': {e.Message}", e);
        }
    }

    private static DirectoryNotFoundException Missing(string rid) => new(
        $"No locked {RuntimeBaseline.Version} implementation for {rid}. Supply --runtime-pack <directory> " +
        "with this target, or create one with tools/Bcl/pack.py.");

    private static string? Find(string name)
    {
        string? home = Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME");
        string? cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrEmpty(cache) && !string.IsNullOrEmpty(home))
            cache = Path.Combine(home, ".nuget", "packages");
        string version = RuntimeBaseline.Version;
        string packaged = Path.Combine(AppContext.BaseDirectory, "framework");
        string marker = Path.Combine(packaged, "windaot-rid.txt");
        if (File.Exists(marker) && Package + File.ReadAllText(marker).Trim() == name)
            return packaged;
        if (!string.IsNullOrEmpty(cache))
        {
            string path = Path.Combine(cache, name.ToLowerInvariant(), version);
            if (Directory.Exists(path)) return path;
        }
        return null;
    }

    private RuntimePack(TargetProfile profile, string root, bool bundle, bool legacy)
    {
        Root = root;
        Rid = profile.ImplementationIdentifier!;
        Bundled = bundle;
        Flavor = "CoreCLR";
        GlobalizationLibrary = string.Empty;
        _native = [];
        if (!bundle)
        {
            // Microsoft runtime pack, or our flat deployment containing exactly its managed files.
            var package = RuntimeBaseline.Package(Rid);
            FrameworkDirectory = File.Exists(Path.Combine(root, CoreLib)) ? root :
                Path.Combine(root, "runtimes", Rid, "lib", RuntimeBaseline.Tfm);
            Version = RuntimeBaseline.Version;
            if (FrameworkDirectory != root)
            {
                string stamp = Encoding.UTF8.GetString(Capture(Path.Combine(root, "Microsoft.NETCore.App.versions.txt")));
                if (!stamp.TrimStart('\ufeff').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .SequenceEqual([RuntimeBaseline.VmrCommit, Version]))
                    throw new InvalidDataException($"Expected runtime pack version {Version} and matching VMR revision.");
            }
            LoadLayer(FrameworkDirectory, package.GetProperty("managed").GetString()!, exact: false);
            RequireDigest(CoreLibSha256, package.GetProperty("coreLib"), Rid);
            if (profile.IsApple)
            {
                CaptureGroup(root, package.GetProperty("notices"), exact: false);
                var pal = RuntimeBaseline.Package("nativeaot." + Rid).GetProperty("native");
                if (FrameworkDirectory == root)
                    _native = CaptureGroup(Path.Combine(root, "native"), pal, profile);
                else
                {
                    _applePackageRoot = FindAppleNativePackage();
                    _native = CaptureGroup(Path.Combine(_applePackageRoot, Version, "runtimes", Rid, "native"),
                        pal, profile, exact: false);
                }
            }
            return;
        }

        using var doc = JsonDocument.Parse(Capture(Path.Combine(root, Manifest)),
            new JsonDocumentOptions { AllowDuplicateProperties = false });
        var selected = RuntimeBaseline.Select(doc.RootElement, Rid);
        SourceBuilt = selected.GetProperty("origin").GetString() == "source";
        Version = RuntimeBaseline.Version + (SourceBuilt ? "-windaot.coreclr." + Rid.Replace('_', '-') : "");
        string target = Path.Combine(root, "targets", Rid);
        string[] layers = selected.GetProperty("layers").EnumerateArray().Select(x => x.GetString()!).ToArray();
        foreach (string digest in layers)
            LoadLayer(Path.Combine(root, "layers", digest), digest, exact: true);
        FrameworkDirectory = SourceBuilt ? target : Path.Combine(root, "layers", layers[0]);
        if (SourceBuilt) AddAssembly(Path.Combine(target, CoreLib));
        RequireDigest(CoreLibSha256, selected.GetProperty("coreLib"), Rid);
        if (SourceBuilt) CheckSourceTarget(profile);

        _notices = Path.Combine(target, "notices");
        string donor = SourceBuilt ? RuntimeBaseline.Layer(profile.RidOS).GetProperty("source").GetString()! : Rid;
        CaptureGroup(_notices, RuntimeBaseline.Package(donor).GetProperty("notices"));
        // x86 may carry either or both independent native groups, never
        // a Mono framework or an XA host. Any member requires the entire group.
        string native = Path.Combine(target, "native");
        if (!legacy && SourceBuilt && Rid == "android-x86" && Path.Exists(native))
        {
            CheckPath(native);
            var package = RuntimeBaseline.Package("mono.android-x86");
            var files = Directory.GetFileSystemEntries(native);
            foreach (string key in new[] { "native", "globalization" })
            {
                var group = package.GetProperty(key);
                if (!group.EnumerateObject().Any(item => files.Contains(Path.Combine(native, item.Name)))) continue;
                var assets = CaptureGroup(native, group, profile, exact: false);
                if (key == "globalization") GlobalizationLibrary = assets.Single();
                _native = [.. _native, .. assets];
            }
            if (_native.Length == 0 || files.Length != _native.Length)
                throw new InvalidDataException($"Unexpected assets in {native}.");
        }
        else if (!legacy && RuntimeBaseline.HasOfficial(Rid) &&
            (profile.IsApple || profile.System is TargetSystem.Android or TargetSystem.Linux))
        {
            string key = profile.System == TargetSystem.Android ? Rid : "nativeaot." + Rid;
            _native = CaptureGroup(native, RuntimeBaseline.Package(key).GetProperty("native"), profile);
            if (profile.System == TargetSystem.Android)
                GlobalizationLibrary = Path.Combine(native, "libSystem.Globalization.Native.so");
        }
    }

    private void CheckSourceTarget(TargetProfile profile)
    {
        using var pe = new PEReader(File.OpenRead(CoreLibPath));
        var reader = pe.GetMetadataReader();
        var properties = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (!TargetFrameworkAssets.IsReflectionAttribute(reader, attribute, "AssemblyMetadataAttribute")) continue;
            var value = reader.GetBlobReader(attribute.Value);
            if (value.ReadUInt16() != 1 || value.ReadSerializedString() is not { } key ||
                !properties.TryAdd(key, value.ReadSerializedString()))
                throw new InvalidDataException("Invalid CoreLib target metadata.");
        }
        if (properties["WindAOT.Target"] != Rid || properties["WindAOT.DataModel"] != profile.DataModel ||
            properties["WindAOT.PointerBits"] != profile.PointerBits?.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            properties["WindAOT.ArchitectureCode"] != profile.ArchitectureCode.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            properties["WindAOT.ByteOrder"] != (profile.Endian == ByteOrder.Big ? "big" : "little") ||
            properties["WindAOT.RuntimeCommit"] != RuntimeBaseline.RuntimeCommit ||
            properties["WindAOT.VmrCommit"] != RuntimeBaseline.VmrCommit ||
            TargetFrameworkAssets.RuntimePackVersion(reader) != Version)
            throw new InvalidDataException($"CoreLib metadata does not match {Rid} ({profile.DataModel}, {profile.Endian}).");
    }

    private string[] CaptureGroup(string directory, JsonElement group, TargetProfile? profile = null, bool exact = true)
    {
        var paths = new List<string>();
        foreach (var entry in group.EnumerateObject())
        {
            string file = Path.Combine(directory, entry.Name);
            byte[] bytes = Capture(file);
            RequireDigest(_hashes[file], entry.Value, file);
            if (profile?.System == TargetSystem.Android)
                AndroidPackPal.Check(bytes, entry.Name, (System.Runtime.InteropServices.Architecture)profile.ArchitectureCode,
                    profile.AndroidApi);
            if (profile?.IsApple == true)
                _applePal.Add(entry.Name, ApplePackPal.Read(bytes, file, profile));
            paths.Add(file);
        }
        if (exact && Directory.GetFileSystemEntries(directory).Length != paths.Count)
            throw new InvalidDataException($"Unexpected assets in {directory}.");
        return paths.ToArray();
    }

    private void AddAssembly(string path)
    {
        CheckPath(path);
        using var stream = File.OpenRead(path);
        _hashes.Add(path, Convert.ToHexString(SHA256.HashData(stream)));
        if (!_assemblies.TryAdd(Path.GetFileNameWithoutExtension(path), path))
            throw new InvalidDataException($"Duplicate assembly in runtime pack: {path}");
    }

    private void LoadLayer(string directory, string expected, bool exact)
    {
        CheckPath(directory);
        string[] files = Directory.GetFiles(directory, "*.dll");
        if (exact && Directory.GetFileSystemEntries(directory).Length != files.Length)
            throw new InvalidDataException($"Unexpected files in {directory}.");
        foreach (string file in files) AddAssembly(file);
        if (Inventory(files) != expected)
            throw new InvalidDataException($"The {Rid} managed assembly inventory does not match {expected}.");
    }

    private string Inventory(IEnumerable<string> files) => Inventory(files, p => _hashes[p]);

    internal static string Inventory(IEnumerable<string> files, Func<string, string> hash)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in files.OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal))
        {
            digest.AppendData(Encoding.UTF8.GetBytes(Path.GetFileName(file) + "\0"));
            digest.AppendData(Convert.FromHexString(hash(file)));
        }
        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }

    private void RequireDigest(string actual, JsonElement expected, string name)
    {
        if (!actual.Equals(expected.GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Digest mismatch with {Origin} {BaseVersion} asset '{name}'.");
    }

    internal IEnumerable<string> NativeNotices()
    {
        if (External && _notices == null) yield break;
        foreach (string name in new[] { "LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT" })
        {
            string path = Path.Combine(_notices ?? Root, name);
            CheckPath(path);
            yield return path;
        }
    }

    // All file names are fixed or single validated catalogue components.
    // Refuse symlinks inside the pack, including links on a directory segment.
    private void CheckPath(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Runtime pack contains a symbolic link: {current}");
            if (current == Root || current == _applePackageRoot) return;
        }
        throw new InvalidDataException($"Runtime pack path escaped its root: {path}");
    }

    private byte[] Capture(string path)
    {
        CheckPath(path);
        byte[] bytes = File.ReadAllBytes(path);
        _hashes.Add(path, Convert.ToHexString(SHA256.HashData(bytes)));
        return bytes;
    }

    internal void Verify()
    {
        foreach (var pair in _hashes)
        {
            CheckPath(pair.Key);
            using var stream = File.OpenRead(pair.Key);
            if (Convert.ToHexString(SHA256.HashData(stream)) != pair.Value)
                throw new IOException($"Runtime pack changed during conversion: {pair.Key}");
        }
    }

    // A DLL can arrive without a runtimeconfig, or a local dependency may have
    // been compiled against a newer contract than the entry point. Check the
    // actual target AssemblyDef. A servicing number is not an assembly version.
    internal void RequireReference(string caller, string name, Version version, ulong? token, bool neutral,
        bool sdkTypeMap = false)
    {
        if (!_identities.TryGetValue(name, out var actual))
        {
            using var pe = new PEReader(File.OpenRead(_assemblies[name]));
            var md = pe.GetMetadataReader();
            var definition = md.GetAssemblyDefinition();
            actual = (definition.Version, TargetFrameworkAssets.PublicKeyToken(md, definition));
            _identities.Add(name, actual);
        }
        // Android's type-map emitter serializes omitted build and revision
        // components as unsigned -1. Do not normalize ordinary app references.
        if (sdkTypeMap && Rid.StartsWith("android-", StringComparison.Ordinal) && !token.HasValue &&
            name is "System.Runtime" or "System.Runtime.InteropServices" &&
            version is { Build: ushort.MaxValue, Revision: ushort.MaxValue } &&
            version.Major == actual.Version.Major && version.Minor == actual.Version.Minor)
            version = new Version(version.Major, version.Minor, 0, 0);
        if (!neutral || actual.Version < version || token.HasValue && actual.Token != token.Value)
            throw new InvalidDataException($"Framework reference mismatch for {caller}: {name} {version} " +
                $"(token {token:x16}, neutral {neutral}) cannot bind to {Rid} {actual.Version} (token {actual.Token:x16}).");
    }

    internal void CheckLocal(string file, string selected)
    {
        using var stream = File.OpenRead(file);
        if (Convert.ToHexString(SHA256.HashData(stream)) != _hashes[selected])
            throw new InvalidDataException($"Local runtime asset '{file}' conflicts with {Rid} implementation '{selected}'.");
    }
}
