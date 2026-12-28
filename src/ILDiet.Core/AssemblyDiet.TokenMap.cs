using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using Mono.Cecil;
using SRM = System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    // Diagnostics only. Capture a stub when its body is replaced. Abstract and
    // extern definitions can survive signature retention without an IL stub.
    private HashSet<MethodDefinition>? _mappedStubs;

    private static void ValidateTokenMapPath(string path, string physicalOutput, string? result)
    {
        string target = PhysicalPath(path);
        if (!path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(Path.GetDirectoryName(path))
            || File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null
            || PathContains(physicalOutput, target) || PathContains(target, physicalOutput)
            || result is not null && (PathContains(target, PhysicalPath(result)) || PathContains(PhysicalPath(result), target)))
            throw new NotSupportedException("--token-map requires a new .tsv file outside the ILDiet output and result paths");
    }

    private static StreamWriter CreateTokenMap(string path, out string temporary)
    {
        string candidate = Path.Combine(Path.GetDirectoryName(path)!, ".tokens-" + Guid.NewGuid().ToString("N") + ".tmp");
        var stream = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        temporary = candidate;
        var writer = new StreamWriter(stream, new UTF8Encoding(false), 65536) { NewLine = "\n" };
        writer.WriteLine("assembly\tinputMvid\toutputMvid\tkind\tinputToken\toutputToken\taction");
        return writer;
    }

    private static IEnumerable<IMemberDefinition> Definitions(ModuleDefinition module)
    {
        foreach (var type in AllTypes(module.Types))
        {
            yield return type;
            foreach (var field in type.Fields) yield return field;
            foreach (var method in type.Methods) yield return method;
            foreach (var property in type.Properties) yield return property;
            foreach (var item in type.Events) yield return item;
        }
    }

    // Cecil reassigns RIDs as it writes. Map surviving object identities to
    // the rows reread from disk and verify the association in declaration
    // order. A removed parent may take an entire nested subtree with it, so
    // enumerate the original PE tables, never just the retained definitions.
    private void WriteTokenMap(StreamWriter writer, DietAssembly assembly,
        (int Token, IMemberDefinition Member)[]? originals, ModuleDefinition written, byte[] bytes)
    {
        var input = SRM.PEReaderExtensions.GetMetadataReader(assembly.PE);
        using var output = new PEReader(new MemoryStream(bytes, writable: false));
        var reread = SRM.PEReaderExtensions.GetMetadataReader(output);
        var name = assembly.Assembly.Name.Name;
        var inputMvid = input.GetGuid(input.GetModuleDefinition().Mvid);
        var outputMvid = reread.GetGuid(reread.GetModuleDefinition().Mvid);
        if (name.IndexOfAny(['\r', '\n', '\t']) >= 0 || outputMvid != written.Mvid)
            throw new InvalidOperationException("Invalid assembly identity for token map: " + name);
        var kept = new Dictionary<int, (int Token, string Action)>(originals?.Length ?? 0);
        if (originals is null)
        {
            if (!assembly.Copy || !assembly.PE.GetMetadata().GetContent().AsSpan().SequenceEqual(output.GetMetadata().GetContent().AsSpan()))
                throw new InvalidOperationException("Copied metadata changed: " + name);
        }
        else
        {
            using var verified = Definitions(written).GetEnumerator();
            foreach (var (old, member) in originals)
            {
                if (!verified.MoveNext() || verified.Current.MetadataToken != member.MetadataToken
                    || verified.Current.DeclaringType?.MetadataToken != member.DeclaringType?.MetadataToken
                    || verified.Current.FullName != member.FullName
                    || (verified.Current as IGenericParameterProvider)?.GenericParameters.Count
                        != (member as IGenericParameterProvider)?.GenericParameters.Count)
                    throw new InvalidOperationException($"Cannot verify {name} input token {old:x8}");
                int token = verified.Current.MetadataToken.ToInt32();
                if (token >> 24 != old >> 24 || (token & 0xffffff) == 0)
                    throw new InvalidOperationException($"Wrong mapped token {name} {old:x8} -> {token:x8}");
                bool stub = member is MethodDefinition m && _mappedStubs?.Contains(m) == true;
                kept.Add(old, (token, stub ? "stub" : "kept"));
            }
            if (verified.MoveNext()) throw new InvalidOperationException("Extra definitions in " + name);
        }

        string prefix = $"{name}\t{inputMvid:D}\t{outputMvid:D}\t";
        foreach (var table in new[] { TableIndex.TypeDef, TableIndex.Field, TableIndex.MethodDef,
                                      TableIndex.Property, TableIndex.Event })
        {
            string head = prefix + table + "\t";
            int count = input.GetTableRowCount(table), found = 0;
            for (int rid = 1; rid <= count; rid++)
            {
                int old = ((int)table << 24) | rid;
                var (token, action) = assembly.Copy ? (old, "copied")
                    : kept.Remove(old, out var pair) ? pair : (0, "removed");
                if (token != 0) found++;
                writer.Write(head);
                writer.WriteLine($"{old:x8}\t{token:x8}\t{action}");
            }
            if (found != reread.GetTableRowCount(table))
                throw new InvalidOperationException($"Incomplete {table} token map for {name}");
        }
        if (kept.Count != 0) throw new InvalidOperationException("Unmapped original definitions in " + name);
    }
}
