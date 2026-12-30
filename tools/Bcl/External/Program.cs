using System.Reflection.PortableExecutable;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dn2Cpp;
using WindAOT;

// A producer-side tool. Sealing records the supplied files and checks their
// contract. It does not authenticate the publisher or modify the built-in lock.
try
{
    switch (args)
    {
        case ["stage", var input, var output, _, ..]:
            Stage(Path.GetFullPath(input), Path.GetFullPath(output), args[3..]);
            break;
        case ["seal", var directory, var source, var version]:
            Seal(Path.GetFullPath(directory), source, version);
            break;
        case ["verify", var path]:
            Verify(Path.GetFullPath(path));
            break;
        default:
            Console.Error.WriteLine("""
                External stage <locked-bundle> <new-directory> <rid> [rid ...]
                External seal <directory> <source-id> <major.minor.patch>
                External verify <directory>
                """);
            return 2;
    }
    return 0;
}
catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or InvalidDataException
    or BadImageFormatException or JsonException or KeyNotFoundException or UnauthorizedAccessException or NotSupportedException)
{
    Console.Error.WriteLine($"external: {e.Message}");
    return 2;
}

static string Hash(string path)
{
    using var file = File.OpenRead(path);
    return Convert.ToHexStringLower(SHA256.HashData(file));
}

static void Stage(string input, string output, string[] ids)
{
    if (!RuntimePack.IsBundle(input) || Directory.Exists(output) || ids.Distinct().Count() != ids.Length)
        throw new ArgumentException("Use a locked bundle, a new output directory and unique targets.");
    foreach (string id in ids)
    {
        var pack = RuntimePack.ResolveTarget(RuntimePack.ExternalProfile(id), input, invariant: true);
        string target = Path.Combine(output, "targets", id);
        void Copy(string name, IEnumerable<string> paths)
        {
            foreach (string file in paths)
            {
                string folder = Directory.CreateDirectory(Path.Combine(target, name)).FullName;
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
        }
        Copy("managed", pack.Assemblies.Values);
        Copy("notices", pack.NativeNotices());
        Copy("native", pack.NativeLibraries);
        pack.Verify();
        Console.WriteLine($"Staged {id} from {pack.Origin} {pack.Version}.");
    }
}

static void Seal(string root, string source, string version)
{
    var targets = new JsonObject();
    foreach (string target in Directory.EnumerateDirectories(Path.Combine(root, "targets")).Order(StringComparer.Ordinal))
    {
        string rid = Path.GetFileName(target);
        var p = RuntimePack.ExternalProfile(rid);
        string managed = Path.Combine(target, "managed");
        string core = Path.Combine(managed, "System.Private.CoreLib.dll");
        using var pe = new PEReader(File.OpenRead(core));
        string implementation = TargetFrameworkAssets.RuntimePackVersion(pe.GetMetadataReader())
            ?? throw new InvalidDataException($"Missing implementation version in {core}.");
        JsonObject Files(string group)
        {
            var result = new JsonObject();
            string folder = Path.Combine(target, group);
            if (Directory.Exists(folder))
                foreach (string file in Directory.EnumerateFiles(folder).Order(StringComparer.Ordinal))
                    result.Add(Path.GetFileName(file), Hash(file));
            return result;
        }
        var native = Files("native");
        var caps = new JsonArray();
        foreach (string cap in RuntimePack.ExternalCapabilities(p, native.Select(kv => kv.Key))) caps.Add(cap);
        targets.Add(rid, new JsonObject
        {
            ["platform"] = p.Platform, ["cpu"] = p.Architecture, ["abi"] = p.Abi,
            ["instructionSet"] = p.InstructionSet, ["libc"] = p.Libc, ["architectureCode"] = p.ArchitectureCode,
            ["dataModel"] = p.DataModel, ["pointerBits"] = p.PointerBits, ["cLongBits"] = p.CLongBits,
            ["nFloatBits"] = p.NFloatBits, ["byteOrder"] = p.Endian == ByteOrder.Big ? "big" : "little",
            ["flavor"] = "CoreCLR", ["coreLibIdentity"] = RuntimePack.ExternalCoreIdentity,
            ["implementationVersion"] = implementation, ["coreLibSha256"] = Hash(core),
            ["managedSha256"] = RuntimePack.Inventory(Directory.GetFiles(managed, "*.dll"), Hash),
            ["native"] = native, ["capabilities"] = caps, ["notices"] = Files("notices")
        });
    }
    var doc = new JsonObject
    {
        ["format"] = RuntimePack.ExternalFormat, ["source"] = source, ["version"] = version,
        ["tfm"] = RuntimeBaseline.Tfm, ["contract"] = RuntimeBaseline.Contract, ["targets"] = targets
    };
    string path = Path.Combine(root, "windaot-runtime.json");
    using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
    using (var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }))
        doc.WriteTo(writer);
    try { Verify(root); }
    catch
    {
        File.Delete(path);
        throw;
    }
}

static void Verify(string root)
{
    using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "windaot-runtime.json")),
        new JsonDocumentOptions { AllowDuplicateProperties = false });
    var targets = doc.RootElement.GetProperty("targets");
    if (targets.GetPropertyCount() == 0) throw new InvalidDataException("Empty external target catalogue.");
    foreach (var entry in targets.EnumerateObject())
    {
        var pack = RuntimePack.ResolveTarget(RuntimePack.ExternalProfile(entry.Name), root, invariant: true, external: true);
        pack.Verify();
        Console.WriteLine($"PASS {pack.ExternalSource} {pack.Rid} {pack.Version} {pack.ManagedSha256}");
    }
}
