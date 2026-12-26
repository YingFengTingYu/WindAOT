using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

internal static class WindowsImageAudit
{
    internal static string[] CheckNativeImage(string path, string target, string? subsystem = null)
    {
        using var file = File.OpenRead(path);
        using var image = new PEReader(file);
        var header = image.PEHeaders.PEHeader ?? throw new InvalidDataException("Missing PE header.");
        var expected = target switch
        {
            "x86" => (Machine.I386, PEMagic.PE32),
            "x64" => (Machine.Amd64, PEMagic.PE32Plus),
            _ => throw new InvalidDataException("Expected an x86 or x64 Windows project.")
        };
        if (image.HasMetadata || header.CorHeaderTableDirectory.Size != 0 ||
            header.CorHeaderTableDirectory.RelativeVirtualAddress != 0 ||
            (image.PEHeaders.CoffHeader.Machine, header.Magic) != expected ||
            (image.PEHeaders.CoffHeader.Characteristics & Characteristics.Dll) != 0)
            throw new InvalidDataException($"Expected a native {target} executable with no CLR header.");
        if (subsystem != null &&
            (header.Subsystem == Subsystem.WindowsGui ? "windows" : header.Subsystem == Subsystem.WindowsCui ? "console" : "") != subsystem)
            throw new InvalidDataException("Unexpected executable subsystem.");

        var names = new List<string>();
        var table = header.ImportTableDirectory;
        if (table.RelativeVirtualAddress <= 0 || table.Size < 20)
            throw new InvalidDataException("Missing PE import table.");
        var section = image.GetSectionData(table.RelativeVirtualAddress);
        if (section.Length < table.Size) throw new InvalidDataException("Truncated PE import table.");
        var descriptors = section.GetReader(0, table.Size);
        while (descriptors.RemainingBytes >= 20)
        {
            descriptors.Offset += 12;
            int name = descriptors.ReadInt32();
            if (name == 0) break;
            descriptors.Offset += 4;
            var bytes = image.GetSectionData(name).GetReader();
            int length = bytes.IndexOf(0);
            if (length <= 0) throw new InvalidDataException("Invalid import library name.");
            string module = bytes.ReadUTF8(length);
            if (Path.GetFileName(module).ToLowerInvariant() is "mscoree.dll" or "coreclr.dll" or "hostfxr.dll" or
                "hostpolicy.dll" or "clr.dll" or "clrjit.dll")
                throw new InvalidDataException($"Unexpected .NET import {module}.");
            names.Add(module);
        }
        if (names.Count == 0) throw new InvalidDataException("No native PE imports found.");
        return names.ToArray();
    }

    // Inspect an ordinary CMake output without asking the program to run.
    internal static string Inspect(string projectDirectory, string executable)
    {
        static string Hash(string path)
        {
            using var input = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(input));
        }

        string path = Path.Combine(projectDirectory, "windaot.json");
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream);
        var manifest = doc.RootElement;
        if (manifest.GetProperty("schema").GetInt32() != 1 ||
            manifest.GetProperty("platform").GetString() != "windows" ||
            manifest.GetProperty("standard").GetString() != "c++11" ||
            manifest.GetProperty("interpreter").GetBoolean())
            throw new InvalidDataException("Expected a WindAOT Windows application project.");
        var target = manifest.GetProperty("target").GetProperty("name").GetString()!;
        var subsystem = manifest.GetProperty("subsystem").GetString();
        var imports = CheckNativeImage(executable, target, subsystem);
        int count = 0;
        if (manifest.GetProperty("files").TryGetProperty(WindAOT.WindowsResources.FileName, out var hash))
        {
            var data = WindAOT.WindowsResources.Read(executable);
            var resource = Path.Combine(projectDirectory, WindAOT.WindowsResources.FileName);
            if (data == null || Hash(resource) != hash.GetString() ||
                !data.Data.AsSpan().SequenceEqual(File.ReadAllBytes(resource)))
                throw new InvalidDataException("Executable resources differ from the project.");
            count = data.Count;
        }
        return JsonSerializer.Serialize(new
        {
            target, subsystem, inputModule = manifest.GetProperty("inputModule").GetGuid(),
            manifest = Hash(path), file = Path.GetFileName(executable), bytes = new FileInfo(executable).Length,
            sha256 = Hash(executable), resources = count, libraries = imports
        }, new JsonSerializerOptions { WriteIndented = true });
    }
}
