using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

// Inspect implementation bytes without loading any target assembly into the host.
static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

static object Inspect(string file)
{
    var bytes = File.ReadAllBytes(file);
    using var pe = new PEReader(new MemoryStream(bytes, writable: false));
    var cor = pe.PEHeaders.CorHeader!;
    var md = pe.GetMetadataReader();
    var name = Path.GetFileName(file);
    if (pe.PEHeaders.CoffHeader.Machine != Machine.I386 ||
        cor.Flags != (CorFlags.ILOnly | CorFlags.StrongNameSigned) ||
        cor.ManagedNativeHeaderDirectory.Size != 0 || !md.IsAssembly ||
        md.GetString(md.GetAssemblyDefinition().Name) + ".dll" != name)
        throw new InvalidDataException("Unexpected Android Mono implementation: " + file);

    // GUID heap handles are one-based indices, not byte offsets. Mask only the module's MVID.
    var metadata = pe.GetMetadata().GetContent().ToArray();
    var id = md.GetModuleDefinition().Mvid;
    int offset = md.GetHeapMetadataOffset(HeapIndex.Guid) + 16 * (MetadataTokens.GetHeapOffset(id) - 1);
    var slot = metadata.AsSpan(offset, 16);
    if (id.IsNil || new Guid(slot) != md.GetGuid(id)) throw new InvalidDataException(file);
    slot.Clear();

    int imports = 0, internalCalls = 0, bodies = 0;
    using var code = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var handle in md.MethodDefinitions)
    {
        var method = md.GetMethodDefinition(handle);
        if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) imports++;
        if ((method.ImplAttributes & MethodImplAttributes.InternalCall) != 0) internalCalls++;
        int rva = method.RelativeVirtualAddress;
        if (rva == 0) continue;
        // Include the method header, local signature and exception sections, in MethodDef order.
        code.AppendData(pe.GetSectionData(rva).GetContent(0, pe.GetMethodBody(rva).Size).AsSpan());
        bodies++;
    }
    var resources = cor.ResourcesDirectory;
    var fields = md.FieldDefinitions.Select(h => md.GetFieldDefinition(h).GetRelativeVirtualAddress())
        .Where(rva => rva != 0).ToArray();
    // Read to the end of the section so field data with implicit layout is included too.
    if (fields.Select(pe.PEHeaders.GetContainingSectionIndex).Distinct().Count() > 1)
        throw new InvalidDataException("Unexpected split FieldRVA sections: " + file);
    return new
    {
        name, sha256 = Hash(bytes), mvid = md.GetGuid(id),
        metadata = Hash(metadata), il = Convert.ToHexStringLower(code.GetHashAndReset()),
        resources = resources.Size == 0 ? null :
            Hash(pe.GetSectionData(resources.RelativeVirtualAddress).GetContent(0, resources.Size).AsSpan()),
        fieldData = fields.Length == 0 ? null : Hash(pe.GetSectionData(fields.Min()).GetContent().AsSpan()),
        bodies, imports, internalCalls,
        references = md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name) + ".dll")
            .Order(StringComparer.Ordinal).ToArray()
    };
}

var results = new Dictionary<string, object[]>();
foreach (string dir in args)
{
    var paths = Directory.EnumerateFiles(Path.Combine(dir, "lib", "net11.0"), "*.dll")
        .Append(Path.Combine(dir, "native", "System.Private.CoreLib.dll"));
    results.Add(Path.GetFileName(dir), paths.Order(StringComparer.Ordinal).Select(Inspect).ToArray());
}
Console.WriteLine(JsonSerializer.Serialize(results));
