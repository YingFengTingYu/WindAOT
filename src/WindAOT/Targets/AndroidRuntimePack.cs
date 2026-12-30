using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WindAOT;

// A target pack is one versioned installation. Never complete a partial pack
// with the compiler's own framework, a desktop RID, or a second installation.
internal sealed partial class AndroidRuntimePack
{
    private const string Package = "Microsoft.NETCore.App.Runtime.";
    private const string CoreLib = "System.Private.CoreLib.dll";
    private readonly Dictionary<string, string> _hashes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _native;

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

    internal IEnumerable<string> NativeNotices()
    {
        foreach (string name in new[] { "LICENSE.TXT", "THIRD-PARTY-NOTICES.TXT" })
        {
            string path = Path.Combine(Root, name);
            CheckPath(path);
            yield return path;
        }
    }

    internal static AndroidRuntimePack Resolve(string rid, int minApi, string? explicitPack, string? sdkVersion = null,
        bool managedOnly = false)
    {
        var arch = rid switch
        {
            "android-arm" => Architecture.Arm,
            "android-arm64" => Architecture.Arm64,
            "android-x86" => Architecture.X86,
            "android-x64" => Architecture.X64,
            _ => throw new NotSupportedException($"No .NET 11 Android runtime pack for '{rid}'.")
        };
        if (minApi <= 0) throw new ArgumentOutOfRangeException(nameof(minApi));
        if (managedOnly && sdkVersion != null)
            throw new ArgumentException("The Android SDK capture requires a complete runtime pack.");
        string? flavor = managedOnly ? "Mono" : null;
        if (explicitPack is null)
        {
            // .NET 11 ships Android CoreCLR for Arm, Arm64 and x64, but not x86.
            if (!managedOnly && arch != Architecture.X86)
            {
                explicitPack = Find(Package + rid, sdkVersion);
                flavor = "CoreCLR";
            }
            if (explicitPack is null && sdkVersion != null)
                throw new DirectoryNotFoundException($"The SDK capture needs {Package}{rid} {sdkVersion} (CoreCLR). " +
                    "Install the matching pack or specify its version directory with --runtime-pack.");
            if (explicitPack is null)
            {
                explicitPack = Find(Package + "Mono." + rid);
                flavor = "Mono";
            }
            if (explicitPack is null)
                throw new DirectoryNotFoundException($"No .NET 11 implementation pack for {rid}. " +
                    "Specify the version directory containing runtimes/ or install the matching Android runtime pack.");
        }
        if (string.IsNullOrWhiteSpace(explicitPack)) throw new ArgumentException("Empty Android pack directory.");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(explicitPack));
        try
        {
            return new AndroidRuntimePack(root, rid, arch, minApi, flavor, managedOnly);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
            or IOException or BadImageFormatException or InvalidDataException or OverflowException)
        {
            throw new InvalidDataException($"Invalid Android pack for {rid} at '{root}': {e.Message}", e);
        }
    }

    private static string? Find(string name, string? exactVersion = null)
    {
        string? bestPath = null;
        System.Version? bestVersion = null;
        void Search(string? parent, string suffix)
        {
            if (string.IsNullOrEmpty(parent)) return;
            string path = Path.Combine(parent, suffix);
            if (!Directory.Exists(path)) return;
            foreach (string dir in Directory.GetDirectories(path))
            {
                string leaf = Path.GetFileName(dir);
                if (exactVersion != null && exactVersion != leaf) continue;
                if (System.Version.TryParse(leaf, out var v) && v.Major == 11 && v.Minor == 0 &&
                    v.Build >= 0 && v.Revision < 0 && v.ToString() == leaf && (bestVersion is null || v > bestVersion))
                {
                    bestPath = dir;
                    bestVersion = v;
                }
            }
        }
        string pack = Path.Combine("packs", name);
        Search(Environment.GetEnvironmentVariable("DOTNET_ROOT"), pack);
        string? home = Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME");
        Search(home, Path.Combine(".dotnet", pack));
        if (OperatingSystem.IsWindows())
            Search(Environment.GetEnvironmentVariable("ProgramFiles"), Path.Combine("dotnet", pack));
        else
        {
            Search("/usr/share/dotnet", pack);
            Search("/usr/local/share/dotnet", pack);
        }
        string? nuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
        if (string.IsNullOrEmpty(nuget)) Search(home, Path.Combine(".nuget", "packages", name.ToLowerInvariant()));
        else Search(nuget, name.ToLowerInvariant());
        return bestPath;
    }

    private AndroidRuntimePack(string root, string rid, Architecture arch, int minApi, string? expectedFlavor, bool managedOnly)
    {
        Root = root;
        Rid = rid;
        string target = ".NETCoreApp,Version=v11.0/" + rid;
        string runtime = Path.Combine(root, "runtimes", rid);
        string native = Path.Combine(runtime, "native");
        FrameworkDirectory = Path.Combine(runtime, "lib", "net11.0");
        string versions = Encoding.UTF8.GetString(Capture(Path.Combine(root, "Microsoft.NETCore.App.versions.txt")));
        var lines = versions.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length != 2 || !lines[1].StartsWith("11.0.", StringComparison.Ordinal))
            throw new InvalidDataException("Expected a .NET 11.0 runtime pack version.");
        Version = lines[1];
        string leaf = Path.GetFileName(root);
        if (leaf.Length > 0 && char.IsAsciiDigit(leaf[0]) && leaf != Version)
            throw new InvalidDataException($"Pack directory '{leaf}' disagrees with version '{Version}'.");
        string deps = Path.Combine(FrameworkDirectory, "Microsoft.NETCore.App.deps.json");
        using var doc = JsonDocument.Parse(Capture(deps), new JsonDocumentOptions { AllowDuplicateProperties = false });
        var manifest = doc.RootElement;
        if (manifest.GetProperty("runtimeTarget").GetProperty("name").GetString() != target)
            throw new InvalidDataException($"Expected runtimeTarget '{target}' in {deps}.");
        var packages = manifest.GetProperty("targets").GetProperty(target);
        var libraries = manifest.GetProperty("libraries");
        string id = Package + rid;
        if (packages.TryGetProperty(Package + "Mono." + rid + "/" + Version, out _))
        {
            id = Package + "Mono." + rid;
            Flavor = "Mono";
        }
        else Flavor = "CoreCLR";
        string key = id + "/" + Version;
        string? parent = Path.GetFileName(Path.GetDirectoryName(root));
        if (expectedFlavor is not null && Flavor != expectedFlavor || arch == Architecture.X86 && Flavor != "Mono"
            || parent?.StartsWith(Package, StringComparison.OrdinalIgnoreCase) == true &&
                !parent.Equals(id, StringComparison.OrdinalIgnoreCase)
            || packages.GetPropertyCount() != 1 || libraries.GetPropertyCount() != 1
            || !packages.TryGetProperty(key, out var assets) || !libraries.TryGetProperty(key, out var library)
            || library.GetProperty("type").GetString() != "package" || !library.GetProperty("serviceable").GetBoolean()
            || !key.Equals(library.GetProperty("path").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Expected matching runtime package '{key}' in {deps}.");

        foreach (var asset in assets.GetProperty("runtime").EnumerateObject())
        {
            string file = asset.Name;
            if (file.Length <= 4 || !file.EndsWith(".dll", StringComparison.Ordinal) || !char.IsAsciiLetterOrDigit(file[0]))
                throw new InvalidDataException($"Invalid managed asset '{file}'.");
            foreach (char c in file)
                if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
                    throw new InvalidDataException($"Invalid managed asset '{file}'.");
            string dir = file == CoreLib && Flavor == "Mono" ? native : FrameworkDirectory;
            string path = Path.Combine(dir, file);
            if (!_assemblies.TryAdd(file[..^4], path))
                throw new InvalidDataException($"Duplicate managed asset '{file}'.");
            AndroidPackMetadata.Check(Capture(path), file, asset.Value, arch, Flavor, Version);
        }
        if (!_assemblies.ContainsKey("System.Private.CoreLib") || !_assemblies.ContainsKey("System.Runtime")
            || Directory.GetFiles(FrameworkDirectory, "*.dll").Length != _assemblies.Count - (Flavor == "Mono" ? 1 : 0)
            || File.Exists(Path.Combine(Flavor == "Mono" ? FrameworkDirectory : native, CoreLib)))
            throw new InvalidDataException("The managed files do not match the Android runtime catalogue.");

        if (managedOnly)
        {
            // The r16b path builds its own Bionic PAL. No modern native
            // counterpart of this IL may enter the older deployment.
            GlobalizationLibrary = string.Empty;
            _native = [];
            return;
        }
        GlobalizationLibrary = Path.Combine(native, "libSystem.Globalization.Native.so");
        _native = [Path.Combine(native, "libSystem.Native.so"), GlobalizationLibrary];
        foreach (string file in _native)
        {
            string name = Path.GetFileName(file);
            if (!assets.GetProperty("native").TryGetProperty(name, out var entry) || entry.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Missing Android PAL entry '{name}' in {deps}.");
            AndroidPackPal.Check(Capture(file), name, arch, minApi);
        }
    }

    // All file names are fixed or single validated catalogue components.
    // Refuse symlinks inside the pack, including links on a directory segment.
    private void CheckPath(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"Android pack contains a symbolic link: {current}");
            if (current == Root) return;
        }
        throw new InvalidDataException($"Android pack path escaped its root: {path}");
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
                throw new IOException($"Android pack changed during conversion: {pair.Key}");
        }
    }
}
