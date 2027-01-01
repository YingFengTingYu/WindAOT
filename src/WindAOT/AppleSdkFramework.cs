using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Dn2Cpp;

namespace WindAOT;

// Keep an ordinary-file project tree (including ZIP exports). Only the build
// step creates the standard, relative links in a versioned macOS framework.
internal sealed class AppleSdkFramework
{
    internal sealed record Layout(string Name, string Directory, string? Revision)
    {
        internal string Executable => Path.Combine(Directory, Name);

        internal static Layout? Resolve(string file, TargetProfile profile)
        {
            var root = new DirectoryInfo(Path.GetDirectoryName(file)!);
            if (!root.Name.EndsWith(".framework", StringComparison.OrdinalIgnoreCase))
            {
                if (new FileInfo(file).LinkTarget != null)
                    throw new InvalidDataException($"Unexpected native library link: {file}.");
                return null;
            }
            string name = Path.GetFileNameWithoutExtension(root.Name);
            if (root.LinkTarget != null || !ValidName(name) || Path.GetFileName(file) != name ||
                name is "Info.plist" or "Resources" or "Versions")
                throw new InvalidDataException($"Invalid Apple framework layout: {file}.");
            string? revision = null;
            var storage = root;
            var versions = new DirectoryInfo(Path.Combine(root.FullName, "Versions"));
            if (versions.LinkTarget != null)
                throw new InvalidDataException($"Unexpected Versions link: {file}.");
            if (versions.Exists)
            {
                revision = new DirectoryInfo(Path.Combine(versions.FullName, "Current")).LinkTarget;
                if (!profile.Apple!.MacBundle || revision == null || !ValidName(revision) || revision == "Current")
                    throw new InvalidDataException($"Expected Versions/Current to name one local macOS framework version: {file}.");
                storage = new DirectoryInfo(Path.Combine(versions.FullName, revision));
                if (!storage.Exists || storage.LinkTarget != null ||
                    versions.EnumerateFileSystemInfos().Any(item => item.Name != revision && item.Name != "Current"))
                    throw new InvalidDataException($"Expected one concrete framework version: {file}.");
                foreach (var item in root.EnumerateFileSystemInfos())
                {
                    if (item.Name is "Versions" or ".DS_Store") continue;
                    if ((item.Name != name && item.Name is not ("Resources" or "Headers" or "Modules" or "PrivateHeaders"))
                        || item.LinkTarget != "Versions/Current/" + item.Name)
                        throw new InvalidDataException($"Unexpected framework entry or link: {item.FullName}.");
                }
                if (new FileInfo(file).LinkTarget != "Versions/Current/" + name)
                    throw new InvalidDataException($"Missing framework executable link: {file}.");
            }
            var result = new Layout(name, storage.FullName, revision);
            if (!File.Exists(result.Executable) || new FileInfo(result.Executable).LinkTarget != null)
                throw new InvalidDataException($"Framework binary must be a regular file: {result.Executable}.");
            return result;
        }

        private static bool ValidName(string value) =>
            value.Length != 0 && char.IsAsciiLetterOrDigit(value[0]) &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');
    }

    private readonly Layout layout;
    private readonly string binary;
    private readonly Image image;
    private readonly List<string> resources = new();
    internal string Name => layout.Name;
    internal string Identifier { get; }
    internal Version Minimum { get; }
    private string ShortId => $"@rpath/{Name}.framework/{Name}";
    private string InstallId => layout.Revision is { } version
        ? $"@rpath/{Name}.framework/Versions/{version}/{Name}" : ShortId;

    private AppleSdkFramework(Layout layout, Image image, string binary, string identifier, Version minimum)
    {
        this.layout = layout;
        this.image = image;
        this.binary = binary;
        Identifier = identifier;
        Minimum = minimum;
    }

    internal static AppleSdkFramework Capture(Layout layout, ReadOnlySpan<byte> bytes, string scratch, TargetProfile profile, string sdkRoot)
    {
        var image = Image.Read(bytes, layout.Executable, profile);
        string work = Directory.CreateDirectory(Path.Combine(scratch, "framework-" + Guid.NewGuid().ToString("N"))).FullName;
        string binary = Path.Combine(work, layout.Name + ".dylib");
        File.WriteAllBytes(binary, bytes);
        string info = Path.Combine(layout.Directory, layout.Revision == null ? "Info.plist" : "Resources/Info.plist");
        if (new DirectoryInfo(Path.GetDirectoryName(info)!).LinkTarget != null || new FileInfo(info).LinkTarget != null)
            throw new InvalidDataException($"Unexpected framework manifest link: {info}.");
        var manifest = AppleSdkProject.ReadPlist(info, Path.Combine(work, "Info.plist"));
        var model = AppleApplicationModel.For(profile);
        System.Xml.Linq.XElement? Field(string name) => manifest.Elements("key").FirstOrDefault(k => k.Value == name)
            ?.ElementsAfterSelf().FirstOrDefault();
        string? Key(string name) => Field(name)?.Value;
        string? identifier = Key("CFBundleIdentifier");
        if (Key("CFBundleExecutable") != layout.Name || Key("CFBundlePackageType") != "FMWK" ||
            string.IsNullOrWhiteSpace(identifier))
            throw new InvalidDataException($"Expected a matching FMWK executable and bundle identifier: {info}.");
        AppleExport.ValidateIdentifier(identifier);
        if (Key("DTPlatformName") is { Length: > 0 } platform &&
            !platform.Equals(profile.Apple!.SdkName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Framework targets {platform} instead of {profile.Apple!.SdkName}: {info}.");
        if (Field("CFBundleSupportedPlatforms") is { } platforms &&
            !platforms.Elements("string").Any(item => item.Value == model.PlatformName))
            throw new InvalidDataException($"Framework does not support {model.PlatformName}: {info}.");
        Version minimum = image.Minimum;
        if (Key(model.MinimumKey) is { Length: > 0 } floor)
        {
            Version declared = AppleTarget.VersionNumber(floor, info);
            if (profile.System == TargetSystem.MacCatalyst)
            {
                // The framework plist describes macOS, LC_BUILD_VERSION uses
                // Catalyst. Invert the same deployment map as Apple.cmake.
                // Normalize both sides: Version("14.0") sorts below 14.0.0,
                // even though they are identical deployment targets.
                using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(sdkRoot, "SDKSettings.json")));
                declared = settings.RootElement.GetProperty("VersionMap").GetProperty("iOSMac_macOS")
                    .EnumerateObject().Where(map => AppleTarget.VersionNumber(map.Value.GetString()!, "macOS SDK mapping") >= declared)
                    .Select(map => AppleTarget.VersionNumber(map.Name, "Mac Catalyst SDK mapping")).Min()
                    ?? throw new InvalidDataException($"No Mac Catalyst target for macOS {floor}: {info}.");
            }
            if (declared > minimum) minimum = declared;
        }
        var result = new AppleSdkFramework(layout, image, binary, identifier, minimum);
        result.CollectResources(new DirectoryInfo(layout.Directory), true);
        return result;
    }

    private void CollectResources(DirectoryInfo directory, bool root)
    {
        foreach (var item in directory.EnumerateFileSystemInfos())
        {
            if (root && (item.Name == Name || item.Name is "Headers" or "PrivateHeaders" or "Modules" or "_CodeSignature" or "CodeResources"))
                continue;
            if (item.Name == ".DS_Store") continue;
            if (item.LinkTarget != null || item.Name.IndexOfAny(['$', ';', '\\', '\n', '\r', '"']) >= 0 ||
                item.Extension.ToLowerInvariant() is ".framework" or ".dylib" or ".appex" or ".xpc" or ".app" or ".a")
                throw new InvalidDataException($"Unsupported nested code or link in framework: {item.FullName}.");
            if (item is DirectoryInfo sub)
            {
                CollectResources(sub, false);
                continue;
            }
            if (ContainsCode(item.FullName))
                throw new InvalidDataException($"Unexpected Mach-O binary in framework resources: {item.FullName}.");
            resources.Add(Path.GetRelativePath(layout.Directory, item.FullName));
        }
    }

    private static bool ContainsCode(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> magic = stackalloc byte[4];
        if (stream.Read(magic) < 4) return false;
        return BinaryPrimitives.ReadUInt32BigEndian(magic) is 0xfeedface or 0xfeedfacf or 0xcefaedfe or 0xcffaedfe
            or 0xcafebabe or 0xcafebabf or 0xbebafeca or 0xbfbafeca;
    }

    internal static void Prepare(List<AppleSdkFramework> frameworks, TargetProfile profile)
    {
        var imports = new Dictionary<string, string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var framework in frameworks)
        {
            if (!names.Add(framework.Name))
                throw new InvalidDataException($"Duplicate embedded framework: {framework.Name}.");
            foreach (string alias in new[] { framework.InstallId, framework.ShortId, framework.image.Id! })
            {
                if (imports.TryGetValue(alias, out var other) && other != framework.InstallId)
                    throw new InvalidDataException($"Ambiguous framework install name: {alias}.");
                imports[alias] = framework.InstallId;
            }
        }
        foreach (var framework in frameworks)
            framework.Relocate(imports, profile);
    }

    // Adjust an isolated copy before linking, so ld records the final install
    // name in the application. Never edit a vendor's original signed binary.
    private void Relocate(Dictionary<string, string> imports, TargetProfile profile)
    {
        var tool = new ProcessStartInfo("/usr/bin/xcrun") { UseShellExecute = false, ArgumentList = { "install_name_tool" } };
        var args = tool.ArgumentList;
        if (image.Id != InstallId)
        {
            args.Add("-id");
            args.Add(InstallId);
        }
        foreach (string path in image.Rpaths)
        {
            if (path == "/usr/lib/swift") continue;
            args.Add("-delete_rpath");
            args.Add(path);
        }
        foreach (string old in image.Dependencies)
        {
            if (IsSystemLibrary(old)) continue;
            if (!imports.TryGetValue(old, out var replacement))
                throw new NotSupportedException($"Unresolved dependency of {Name}.framework: {old}.");
            if (old == replacement) continue;
            args.Add("-change");
            args.Add(old);
            args.Add(replacement);
        }
        if (args.Count > 1)
        {
            args.Add(binary);
            AppleSdkProject.Execute(tool, $"Cannot relocate {Name}.framework. Check install names and linker header padding.");
        }
        // An SDK framework may already be signed. Its original signature
        // cannot describe the new bundle. Xcode or Ninja signs nested code.
        var updated = Image.Read(File.ReadAllBytes(binary), binary, profile);
        if (updated.Signed)
        {
            AppleSdkProject.Execute(new ProcessStartInfo("/usr/bin/codesign")
            {
                UseShellExecute = false, ArgumentList = { "--remove-signature", binary }
            }, $"Cannot remove the previous signature from {Name}.framework.");
            updated = Image.Read(File.ReadAllBytes(binary), binary, profile);
        }
        if (updated.Id != InstallId || updated.Signed || updated.Minimum != image.Minimum ||
            updated.Rpaths.Any(p => p != "/usr/lib/swift") ||
            updated.Dependencies.Any(d => !IsSystemLibrary(d) && !imports.ContainsValue(d)))
            throw new InvalidDataException($"Inconsistent relocated image: {Name}.framework.");
    }

    private static bool IsSystemLibrary(string path) =>
        (path.StartsWith("/usr/lib/", StringComparison.Ordinal) || path.StartsWith("/System/Library/", StringComparison.Ordinal))
        && !path.Split('/').Any(part => part is "." or "..");

    internal string Write(string sdk)
    {
        string root = Directory.CreateDirectory(Path.Combine(sdk, "embedded", Name)).FullName;
        File.Copy(binary, Path.Combine(root, Name));
        foreach (var file in resources)
        {
            string output = Path.Combine(root, file);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(Path.Combine(layout.Directory, file), output);
        }
        string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(binary)));
        return $"{Name}|{layout.Revision}|{hash}";
    }

    // The .NET Apple SDK capture path is 64-bit only. Reject truncated or
    // malformed images before calling install_name_tool or the native linker.
    private sealed class Image(int length)
    {
        internal string? Id;
        internal bool Signed;
        private bool hasText;
        private bool hasLinkEdit;
        internal readonly HashSet<string> Dependencies = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Rpaths = new(StringComparer.Ordinal);
        internal Version Minimum = null!;

        internal static Image Read(ReadOnlySpan<byte> data, string path, TargetProfile profile)
        {
            var image = new Image(data.Length);
            image.Minimum = AppleStaticArchive.InspectDylib(data, path, profile, image.ReadCommand);
            if (image.Id == null) throw new InvalidDataException($"Missing LC_ID_DYLIB: {path}.");
            if (!image.hasText || !image.hasLinkEdit) throw new InvalidDataException($"Incomplete dylib segments: {path}.");
            return image;
        }

        private void ReadCommand(uint kind, ReadOnlySpan<byte> command)
        {
            switch (kind)
            {
                case 0x19: // LC_SEGMENT_64
                    if (command.Length < 72 || BinaryPrimitives.ReadUInt32LittleEndian(command[64..]) * 80L != command.Length - 72)
                        throw new InvalidDataException("Invalid framework segment command.");
                    ulong offset = BinaryPrimitives.ReadUInt64LittleEndian(command[40..]);
                    ulong size = BinaryPrimitives.ReadUInt64LittleEndian(command[48..]);
                    if (offset > (ulong)length || size > (ulong)length - offset)
                        throw new InvalidDataException("Truncated framework segment.");
                    hasText |= command[8..].StartsWith("__TEXT\0"u8) && offset == 0 && size > 0;
                    hasLinkEdit |= command[8..].StartsWith("__LINKEDIT\0"u8) && size > 0;
                    break;
                case 0x0d: // LC_ID_DYLIB
                    if (Id != null) throw new InvalidDataException("Duplicate LC_ID_DYLIB.");
                    Id = Text(command, 24);
                    break;
                case 0x0c: case 0x80000018: case 0x8000001f: case 0x20: case 0x80000023:
                    Dependencies.Add(Text(command, 24));
                    break;
                case 0x8000001c: // LC_RPATH
                    Rpaths.Add(Text(command, 12));
                    break;
                case 0x1d: // LC_CODE_SIGNATURE
                    if (Signed || command.Length != 16 ||
                        (long)BinaryPrimitives.ReadUInt32LittleEndian(command[8..]) +
                        BinaryPrimitives.ReadUInt32LittleEndian(command[12..]) > length)
                        throw new InvalidDataException("Invalid framework signature command.");
                    Signed = true;
                    break;
                case 0x21: case 0x2c: // LC_ENCRYPTION_INFO[_64]
                    if (command.Length < 20 || BinaryPrimitives.ReadUInt32LittleEndian(command[16..]) != 0)
                        throw new InvalidDataException("Encrypted framework images cannot be embedded.");
                    break;
            }
        }

        private static string Text(ReadOnlySpan<byte> command, int header)
        {
            if (command.Length >= header)
            {
                uint offset = BinaryPrimitives.ReadUInt32LittleEndian(command[8..]);
                if (offset >= header && offset < command.Length)
                {
                    var value = command[(int)offset..];
                    int end = value.IndexOf((byte)0);
                    if (end > 0) return new UTF8Encoding(false, true).GetString(value[..end]);
                }
            }
            throw new InvalidDataException("Invalid Mach-O load command string.");
        }
    }
}
