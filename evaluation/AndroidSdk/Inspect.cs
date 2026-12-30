#:property PublishAot=false
#:property NuGetAudit=false
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;

// Inspect metadata only. Loading Android assemblies into the host would resolve
// references against the wrong implementation of System.Private.CoreLib.
using var json = new Utf8JsonWriter(File.Create(args[1]));
json.WriteStartObject();
foreach (var path in File.ReadLines(args[0]))
{
    using var input = File.OpenRead(path);
    using var pe = new PEReader(input);
    var reader = pe.GetMetadataReader();
    var assembly = reader.GetAssemblyDefinition();
    var name = reader.GetString(assembly.Name);
    if (name != Path.GetFileNameWithoutExtension(path))
        throw new InvalidDataException($"Assembly name mismatch: {path} contains {name}");
    json.WriteStartObject(name);
    json.WriteString("version", assembly.Version.ToString());
    json.WriteString("mvid", reader.GetGuid(reader.GetModuleDefinition().Mvid));
    json.WriteStartObject("imports");
    var imports = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
    foreach (var handle in reader.MethodDefinitions)
    {
        var method = reader.GetMethodDefinition(handle);
        if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
        var import = method.GetImport();
        string module = reader.GetString(reader.GetModuleReference(import.Module).Name);
        if (!imports.TryGetValue(module, out var names))
            imports.Add(module, names = new(StringComparer.Ordinal));
        names.Add(reader.GetString(import.Name));
    }
    foreach (var (module, names) in imports)
    {
        json.WriteStartArray(module);
        foreach (var symbol in names) json.WriteStringValue(symbol);
        json.WriteEndArray();
    }
    json.WriteEndObject();
    json.WriteEndObject();
}
json.WriteEndObject();
