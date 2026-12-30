using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace WindAOT;

// One SDK inner build represents one RID. Use the SDK's actual ILC inputs
// and resource IDs. Only the framework implementation is replaced by the
// validated target pack used by this backend.
internal sealed class AndroidSdkInput
{
    internal required string DirectoryPath { get; init; }
    internal required string Abi { get; init; }
    internal required string Rid { get; init; }
    internal required string BclVersion { get; init; }
    internal required string Module { get; init; }
    internal required string Assembly { get; init; }
    internal required string Package { get; init; }
    internal required int MinSdk { get; init; }
    internal required int TargetSdk { get; init; }
    internal required int CompileSdk { get; init; }
    internal required string TypeMapEntry { get; init; }
    internal required string[] Exports { get; init; }
    internal required string[] RootAssemblies { get; init; }
    internal required Dictionary<string, bool> Features { get; init; }
    internal required Dictionary<string, string> RuntimeProperties { get; init; }
    internal required string[] Objects { get; init; }
    internal required string[] Archives { get; init; }
    // The XA startup table references the crypto PAL even when managed code
    // has no imports. Direct calls must bind to that same initialized archive.
    private const string CryptoPal = "System.Security.Cryptography.Native.Android";
    internal static readonly string[] DirectPInvokes = ["xa-internal-api", CryptoPal, "lib" + CryptoPal];
    private readonly Dictionary<string, (Guid Mvid, string Hash)> _assemblies = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _typeMaps = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    internal string Input => FileAt($"managed/{Assembly}.dll");
    internal IEnumerable<string> References =>
        _assemblies.Keys.Where(a => a != Assembly).Select(a => FileAt($"managed/{a}.dll"));

    internal static AndroidSdkInput Read(string directory, bool check)
    {
        try
        {
            return Import(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)), check);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
            or FormatException or OverflowException)
        {
            throw new InvalidDataException("Invalid Android SDK capture: " + e.Message, e);
        }
    }

    private static void Require(bool test, string detail)
    {
        if (!test) throw new InvalidDataException("Invalid Android SDK capture: " + detail);
    }

    private static bool Portable(string value) => value.Length > 0 && value is not ("." or "..") &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    private static string String(JsonElement element) =>
        element.GetString() ?? throw new InvalidDataException("Expected an SDK string.");
    private static string String(JsonElement obj, string key) => String(obj.GetProperty(key));
    private static string[] Strings(JsonElement obj, string key) =>
        obj.GetProperty(key).EnumerateArray().Select(String).ToArray();

    private static AndroidSdkInput Import(string directory, bool check)
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "capture.json")));
        var data = json.RootElement;
        Require(String(data, "format") == "windaot-android-sdk-v1", "unsupported format");
        bool live = String(data, "source") == "sdk";
        Require(live || check && String(data, "source") == "reference",
            "use the SDK inner-build capture for native export");
        string abi = String(data, "abi");
        string module = String(data, "module");
        Require(Portable(module) && String(data, "soname") == $"lib{module}.so" &&
                String(data, "assembly") == module, "invalid shared object name");
        int minimum = data.GetProperty("minSdk").GetInt32();
        int target = data.GetProperty("targetSdk").GetInt32();
        bool hasLink = data.TryGetProperty("nativeLink", out var link);
        Require(hasLink || check, "missing SDK native inputs");
        var input = new AndroidSdkInput
        {
            DirectoryPath = directory, Abi = abi, Rid = String(data, "rid"), BclVersion = String(data, "bclVersion"),
            Module = module, Assembly = String(data, "assembly"), Package = String(data, "packageName"),
            MinSdk = minimum, TargetSdk = target, CompileSdk = hasLink ? link.GetProperty("compileSdk").GetInt32() : target,
            TypeMapEntry = String(data, "typeMapEntryAssembly"),
            Exports = Strings(data, "unmanagedEntrypoints"),
            RootAssemblies = Strings(data, "roots"),
            Features = data.GetProperty("features").EnumerateObject()
                .ToDictionary(x => x.Name, x => bool.Parse(String(x.Value)), StringComparer.Ordinal),
            RuntimeProperties = data.GetProperty("runtimeKnobs").EnumerateObject()
                .ToDictionary(x => x.Name, x => String(x.Value), StringComparer.Ordinal),
            Objects = hasLink ? Strings(link, "objects") : [],
            Archives = hasLink ? Strings(link, "archives") : []
        };
        // The managed SDK and the BCL depend on the same JNI runtime flavor.
        Require(abi is "arm64-v8a" or "armeabi-v7a" or "x86_64" &&
                Dn2Cpp.TargetProfile.Resolve("android", null, abi, minimum.ToString(CultureInfo.InvariantCulture))
                    .RuntimeIdentifier == input.Rid, "unsupported or mismatched SDK RID and ABI");
        Require(minimum <= target && target <= input.CompileSdk, "inconsistent SDK levels");
        Require(input.RuntimeProperties.GetValueOrDefault("RUNTIME_IDENTIFIER") == input.Rid &&
                input.RuntimeProperties.GetValueOrDefault("System.Runtime.InteropServices.TypeMappingEntryAssembly") == input.TypeMapEntry,
                "SDK runtime properties disagree with the compile-time mapping or RID");
        Require(input.RuntimeProperties.All(p => Portable(p.Key) && !p.Value.Contains('\0')), "invalid runtime property");
        // The NativeAOT runtime's own hidden exports are supplied by the host
        // runtime. They must never be exported from the CoreCLR BCL by name.
        Require(Strings(data, "hiddenUnmanagedEntrypoints").All(a => a == "System.Private.CoreLib"),
            "unsupported hidden application export assembly");
        string[] direct = Strings(data, "directPInvokes");
        Require(direct.Contains("xa-internal-api") && direct.Contains(CryptoPal), "missing SDK native import policy");
        // NativeAOT's bootstrap assemblies are not loadable into this runtime.
        // A new initializer needs an explicit contract, not silent omission.
        foreach (string assembly in Strings(data, "initAssemblies"))
            Require(assembly is "System.Private.CoreLib" or "System.Private.StackTraceMetadata"
                or "System.Private.TypeLoader" or "System.Private.Reflection.Execution",
                "unsupported NativeAOT initializer " + assembly);
        Require(input.Features.GetValueOrDefault("Microsoft.Android.Runtime.RuntimeFeature.IsNativeAotRuntime") &&
            input.Features.GetValueOrDefault("Microsoft.Android.Runtime.RuntimeFeature.TrimmableTypeMap"),
            "expected the SDK's NativeAOT host and trimmable type maps");

        foreach (string row in File.ReadLines(Path.Combine(directory, "SHA256SUMS")))
        {
            Require(row.Length > 66 && row[64..66] == "  " && row[..64].All(char.IsAsciiHexDigit), "invalid file inventory");
            string name = row[66..];
            Require(!name.Contains('\\') && !name.Contains(':') && !name.Contains('\0') &&
                name.Split('/').All(part => part is not ("" or "." or "..")) &&
                !Path.IsPathRooted(name) && name != "SHA256SUMS" && input._files.TryAdd(name, row[..64]),
                "invalid or duplicate path " + name);
        }
        Require(input._files.ContainsKey("capture.json"), "missing capture.json checksum");
        input.VerifyFiles(directory, includeManaged: true);
        foreach (var item in data.GetProperty("assemblies").EnumerateArray())
        {
            string name = String(item, "name");
            if (String(item, "kind") == "typeMap")
            {
                Require(name != input.Assembly && (name == input.TypeMapEntry ||
                    name.StartsWith('_') && name.EndsWith(".TypeMap", StringComparison.Ordinal)),
                    "unexpected SDK type map " + name);
                input._typeMaps.Add(name);
            }
            if (String(item, "kind") == "bcl")
            {
                Require(!item.TryGetProperty("path", out _), "cannot bundle the ILC framework implementation");
                continue;
            }
            string path = String(item, "path");
            string hash = String(item, "sha256");
            Require(path == "managed/" + name + ".dll" && input._files.GetValueOrDefault(path) == hash &&
                    input._assemblies.TryAdd(name, (Guid.Parse(String(item, "mvid")), hash)),
                    "missing or ambiguous assembly " + name);
        }
        foreach (string name in input.Exports.Concat(input.RootAssemblies).Append(input.TypeMapEntry).Append(input.Assembly))
            Require(input._assemblies.ContainsKey(name), "unresolved assembly " + name);
        Require(input._typeMaps.Contains(input.TypeMapEntry), "missing SDK type map entry");
        if (hasLink)
        {
            int nativeApi = link.GetProperty("nativeApi").GetInt32();
            Require(String(link, "androidCodegenTarget") == "XAJavaInterop1" &&
                    nativeApi > 0 && nativeApi <= minimum, "wrong SDK native profile");
            Require(input.Objects.Length > 0 && input.Archives.Length > 0, "missing Android host objects or archives");
            string prefix = "native/" + abi + "/";
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void VerifyLinkInputs(IEnumerable<string> paths, string extension)
            {
                foreach (string path in paths)
                    Require(input._files.ContainsKey(path) && path.StartsWith(prefix, StringComparison.Ordinal) &&
                        Portable(path[prefix.Length..]) && path.EndsWith(extension, StringComparison.Ordinal) &&
                        unique.Add(path), "invalid or duplicate native link input " + path);
            }
            VerifyLinkInputs(input.Objects, ".o");
            VerifyLinkInputs(input.Archives, ".a");
            Require(input.Archives.Contains(prefix + "lib" + CryptoPal + ".a") &&
                input.Archives.Contains(prefix + "libnaot-android.release-static-release.a"), "missing SDK native archive");
            string cryptoArchive = "lib" + CryptoPal + ".a";
            string[] cryptoJars = Strings(data, "jars").Where(p => Path.GetFileName(p) == AndroidPackPal.CryptoJar).ToArray();
            Require(string.Equals(input._files[prefix + cryptoArchive], RuntimeBaseline.Package("nativeaot." + input.Rid)
                .GetProperty("native").GetProperty(cryptoArchive).GetString(), StringComparison.OrdinalIgnoreCase),
                "cryptography archive does not match the locked Android NativeAOT host");
            Require(cryptoJars is [var cryptoJar] && input._files.TryGetValue(cryptoJar, out string? jarHash) &&
                string.Equals(jarHash, RuntimeBaseline.Package(input.Rid).GetProperty("native")
                    .GetProperty(AndroidPackPal.CryptoJar).GetString(), StringComparison.OrdinalIgnoreCase),
                "cryptography Java classes do not match the locked Android host");
            // Older captures could include a previous publish's main ELF
            // in FrameworkNativeLibrary. It cannot coexist with our output.
            var libraryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { $"lib{module}.so" };
            foreach (string path in Strings(data, "nativeLibraries"))
            {
                string file = Path.GetFileName(path);
                Require(path.StartsWith("nativeLibraries/", StringComparison.Ordinal) && file.EndsWith(".so", StringComparison.Ordinal),
                    "invalid SDK native library " + path);
                Require(libraryNames.Add(file), "duplicate APK library " + file + ". Recapture the SDK project.");
            }
            foreach (string path in Strings(link, "licenses").Concat(Strings(link, "sources"))
                         .Concat(Strings(data, "nativeLibraries")).Concat(Strings(data, "jars"))
                         .Concat(Strings(data, "referenceJars")).Append(String(data, "resourcePackage")))
                Require(!path.StartsWith("managed/", StringComparison.OrdinalIgnoreCase) && input._files.ContainsKey(path),
                    "missing SDK package input " + path);
        }
        return input;
    }

    internal bool IsTypeMap(ImageInfo image) =>
        _typeMaps.Contains(image.Name) && _assemblies.TryGetValue(image.Name, out var expected) &&
        image.Mvid == expected.Mvid && string.Equals(image.Sha256, expected.Hash, StringComparison.OrdinalIgnoreCase);

    internal void Validate(Inputs inputs)
    {
        Require(inputs.Framework.MatchesAndroidSdk(Rid, BclVersion),
            $"expected {Rid} CoreCLR implementation pack {BclVersion} for --runtime-pack");
        Require(inputs.Main.Name == Assembly && inputs.Libraries.Length + 1 == _assemblies.Count,
            "the captured application load set changed");
        foreach (var image in inputs.Libraries.Prepend(inputs.Main))
            Require(_assemblies.TryGetValue(image.Name, out var expected) && expected.Mvid == image.Mvid &&
                string.Equals(expected.Hash, image.Sha256, StringComparison.OrdinalIgnoreCase),
                "assembly identity mismatch for " + image.Name);
    }

    private string FileAt(string name) => Path.Combine(DirectoryPath, name);

    private void VerifyFiles(string directory, bool includeManaged)
    {
        foreach (var (path, expected) in _files)
        {
            if (!includeManaged && path.StartsWith("managed/", StringComparison.Ordinal)) continue;
            string file = directory;
            foreach (string part in path.Split('/'))
            {
                file = Path.Combine(file, part);
                Require((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0, "unexpected link " + path);
            }
            using var stream = File.OpenRead(file);
            Require(Convert.ToHexStringLower(SHA256.HashData(stream)) == expected, "changed file " + path);
        }
    }

    internal void WriteNativeLink(string folder)
    {
        // Paths were restricted to native/<ABI>/<portable basename>. Resolve
        // relative to the generated project so it can be moved between hosts.
        using var text = File.CreateText(Path.Combine(folder, "AndroidSdk.cmake"));
        text.WriteLine("set(DN2CPP_JAVA_MARSHAL ON)");
        text.WriteLine("set(_wind_sdk_root \"${CMAKE_CURRENT_SOURCE_DIR}/../../capture\")");
        text.WriteLine("set(_wind_xa_objects");
        foreach (string path in Objects)
            text.WriteLine("    \"${_wind_sdk_root}/" + path + "\"");
        text.WriteLine(")");
        // Also expose the normalized link token emitted by pinvoke-libs.txt.
        string crypto = Archives.Single(p => Path.GetFileName(p) == "lib" + CryptoPal + ".a");
        text.WriteLine($"add_library({CryptoPal} STATIC IMPORTED)");
        text.WriteLine($"set_target_properties({CryptoPal} PROPERTIES IMPORTED_LOCATION \"${{_wind_sdk_root}}/{crypto}\")");
        text.WriteLine("add_library(xa-internal-api INTERFACE)");
        text.WriteLine("target_link_libraries(xa-internal-api INTERFACE");
        foreach (string path in Archives)
            text.WriteLine(path == crypto ? "    " + CryptoPal : "    \"${_wind_sdk_root}/" + path + "\"");
        text.WriteLine("    log dl z)");
    }

    internal void WriteCapture(string destination)
    {
        var files = new ProjectFiles();
        foreach (string name in _files.Keys)
            if (!name.StartsWith("managed/", StringComparison.Ordinal))
                files.Add(FileAt(name), name);
        Directory.CreateDirectory(destination);
        files.Write(destination, null);
        VerifyFiles(destination, includeManaged: false);
    }
}
