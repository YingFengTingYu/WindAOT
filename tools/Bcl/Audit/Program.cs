using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

// Inspect implementation PEs without loading target code. Use --out with one
// or more named directories so the report is independent of host path layout.
if (args is not ["--out", var output, _, ..])
{
    Console.Error.WriteLine("Usage: Audit --out <new.json> <name>=<managed directory> ...");
    return 2;
}
var packs = new SortedDictionary<string, SortedDictionary<string, Asset>>(StringComparer.Ordinal);
foreach (string input in args.Skip(2))
{
    int sep = input.IndexOf('=');
    if (sep < 1 || sep == input.Length - 1) throw new ArgumentException("Expected name=directory.");
    var assets = new SortedDictionary<string, Asset>(StringComparer.Ordinal);
    packs.Add(input[..sep], assets);
    foreach (string file in Directory.EnumerateFiles(input[(sep + 1)..], "*.dll"))
        assets.Add(Path.GetFileName(file), Inspect(file));
    if (assets.Count == 0) throw new InvalidDataException($"No assemblies in {input}.");
}

var candidates = new List<string>();
var identical = new List<string>();
var different = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
foreach (string name in packs.Values.SelectMany(p => p.Keys).Distinct().Order(StringComparer.Ordinal))
{
    if (packs.Values.Any(p => !p.ContainsKey(name)))
    {
        different[name] = ["missing"];
        continue;
    }
    var rows = packs.Values.Select(p => p[name]).ToArray();
    var first = rows[0];
    if (rows.All(r => r.Sha256 == first.Sha256)) identical.Add(name);
    var reasons = new List<string>();
    if (rows.Any(r => r.Metadata != first.Metadata)) reasons.Add("metadata");
    if (rows.Any(r => r.IL != first.IL)) reasons.Add("il");
    if (rows.Any(r => r.Resources != first.Resources)) reasons.Add("resources");
    if (rows.Any(r => r.FieldData != first.FieldData)) reasons.Add("fields");
    if (rows.Any(r => !r.Portable)) reasons.Add("targetPE");
    if (reasons.Count == 0) candidates.Add(name);
    else different.Add(name, reasons.ToArray());
}
using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
JsonSerializer.Serialize(stream, new { identical, candidates, different, packs },
    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true });
stream.WriteByte(10);
Console.WriteLine($"Inspected {packs.Count} sets, {identical.Count} identical files, {candidates.Count} portable IL candidates, {different.Count} other names.");
return 0;

static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

static Asset Inspect(string file)
{
    byte[] bytes = File.ReadAllBytes(file);
    using var pe = new PEReader(new MemoryStream(bytes, writable: false));
    var cor = pe.PEHeaders.CorHeader ?? throw new BadImageFormatException(file);
    var md = pe.GetMetadataReader();
    if (!md.IsAssembly || md.GetString(md.GetAssemblyDefinition().Name) + ".dll" != Path.GetFileName(file))
        throw new BadImageFormatException(file);
    bool portable = pe.PEHeaders.CoffHeader.Machine == Machine.I386 &&
        (cor.Flags & (CorFlags.Requires32Bit | CorFlags.Prefers32Bit | CorFlags.ILOnly)) == CorFlags.ILOnly &&
        cor.ManagedNativeHeaderDirectory.Size == 0;
    var metadata = pe.GetMetadata().GetContent().ToArray();
    var mvid = md.GetModuleDefinition().Mvid;
    int pos = md.GetHeapMetadataOffset(HeapIndex.Guid) + 16 * (MetadataTokens.GetHeapOffset(mvid) - 1);
    if (mvid.IsNil || new Guid(metadata.AsSpan(pos, 16)) != md.GetGuid(mvid))
        throw new BadImageFormatException(file);
    metadata.AsSpan(pos, 16).Clear();

    using var code = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    int bodies = 0, internalCalls = 0;
    var imports = new List<string>();
    foreach (var handle in md.MethodDefinitions)
    {
        var m = md.GetMethodDefinition(handle);
        if ((m.Attributes & MethodAttributes.PinvokeImpl) != 0)
        {
            var import = m.GetImport();
            imports.Add(md.GetString(md.GetModuleReference(import.Module).Name) + "!" + md.GetString(import.Name));
        }
        if ((m.ImplAttributes & MethodImplAttributes.InternalCall) != 0) internalCalls++;
        int rva = m.RelativeVirtualAddress;
        if (rva == 0) continue;
        // Keep headers, locals signatures, padding and exception sections.
        code.AppendData(pe.GetSectionData(rva).GetContent(0, pe.GetMethodBody(rva).Size).AsSpan());
        bodies++;
    }
    imports.Sort(StringComparer.Ordinal);
    var resource = cor.ResourcesDirectory;
    // Include the entire section tail for implicit-size FieldRVA entries. A
    // difference calls for inspection, it is not proof of different values.
    var fields = md.FieldDefinitions.Select(h => md.GetFieldDefinition(h).GetRelativeVirtualAddress())
        .Where(r => r != 0).GroupBy(pe.PEHeaders.GetContainingSectionIndex).OrderBy(g => g.Key);
    return new Asset(Hash(bytes), bytes.Length, md.GetGuid(mvid), portable,
        Hash(metadata), Convert.ToHexStringLower(code.GetHashAndReset()),
        resource.Size == 0 ? null : Hash(pe.GetSectionData(resource.RelativeVirtualAddress).GetContent(0, resource.Size).AsSpan()),
        string.Join(",", fields.Select(g => Hash(pe.GetSectionData(g.Min()).GetContent().AsSpan()))),
        bodies, internalCalls, imports, md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name))
            .Order(StringComparer.Ordinal).ToArray());
}

sealed record Asset(string Sha256, int Bytes, Guid Mvid, bool Portable, string Metadata, string IL,
    string? Resources, string FieldData, int Bodies, int InternalCalls, List<string> Imports, string[] References);
