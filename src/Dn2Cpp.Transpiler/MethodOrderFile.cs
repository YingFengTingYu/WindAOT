using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

/// <summary>A snapshot of the NativeAOT symbol order for non-generic application methods.</summary>
public sealed class MethodOrderFile
{
    private readonly Dictionary<string, int> _ranks = new(StringComparer.Ordinal);
    public string FileName { get; }
    public string Sha256 { get; }
    public int SymbolCount => _ranks.Count;

    public MethodOrderFile(string path)
    {
        FileName = Path.GetFileName(path);
        var bytes = File.ReadAllBytes(path);
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var reader = new StreamReader(new MemoryStream(bytes));
        // FileLayoutOptimizer uses exact lines. Unknown symbols have no
        // effect on the relative order and the last occurrence wins.
        int rank = 0;
        while (reader.ReadLine() is { } line)
            if (line.Length != 0)
                _ranks[line] = rank++;
    }

    internal void Apply(Compilation compilation, IReadOnlyList<ILDietAssemblyMode> modes)
    {
        if (_ranks.Count == 0) return;
        var assemblies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in compilation.Modules.OrderByDescending(m => IsPrivate(m.AssemblyName))
                     .ThenBy(m => m.AssemblyName, StringComparer.Ordinal))
        {
            string name = module.AssemblyName;
            string prefix = Unique(Sanitize(IsPrivate(name) ? "S.P." + name[15..] : name), assemblies) + "_";
            if (module.IsTargetFramework || !_ranks.Keys.Any(s => s.StartsWith(prefix, StringComparison.Ordinal)))
                continue;

            // Overload suffixes depend on all original definitions, including
            // siblings removed by ILDiet. Never use the rewritten row order.
            using var original = module.IsILDietRewritten
                ? new PEReader(File.OpenRead(compilation.OriginalAssemblyPaths[module.Index])) : null;
            var source = original?.GetMetadataReader() ?? module.Reader;
            var ranks = Match(source, prefix);
            if (ranks.Count == 0) continue;
            if (!module.IsILDietRewritten)
                module.MethodOrder = ranks;
            else if (modes[module.Index].OriginalMethodTokens is { } tokens)
                foreach (var (current, prior) in tokens)
                    if (ranks.TryGetValue((MethodDefinitionHandle)SRME.EntityHandle(prior), out int rank))
                        (module.MethodOrder ??= new()).Add((MethodDefinitionHandle)SRME.EntityHandle(current), rank);
        }

        static bool IsPrivate(string name) => name.StartsWith("System.Private.", StringComparison.Ordinal);
    }

    // Follow NativeAotNameMangler's identifier and collision rules. Looking up
    // an order must not create any reflection roots or materialize unused IL.
    private Dictionary<MethodDefinitionHandle, int> Match(MetadataReader reader, string prefix)
    {
        var result = new Dictionary<MethodDefinitionHandle, int>();
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            string owner = Unique(prefix + TypeName(type), types);
            if (type.GetGenericParameters().Count != 0) continue;
            var methods = new HashSet<string>(StringComparer.Ordinal);
            foreach (var method in type.GetMethods())
            {
                var definition = reader.GetMethodDefinition(method);
                string name = Unique(Sanitize(reader.GetString(definition.Name)), methods);
                if (definition.GetGenericParameters().Count == 0 && _ranks.TryGetValue(owner + "__" + name, out int rank))
                    result.Add(method, rank);
            }
        }
        return result;

        string TypeName(TypeDefinition type)
        {
            var names = new Stack<string>();
            while (true)
            {
                names.Push(Sanitize(reader.GetString(type.Name)));
                var parent = type.GetDeclaringType();
                if (parent.IsNil) break;
                if (names.Count > reader.TypeDefinitions.Count) throw new BadImageFormatException("Cyclic nested type.");
                type = reader.GetTypeDefinition(parent);
            }
            if (!type.Namespace.IsNil) names.Push(Sanitize(reader.GetString(type.Namespace)));
            return string.Join('_', names);
        }
    }

    private static string Unique(string name, HashSet<string> used)
    {
        string candidate = name;
        for (int i = 0; !used.Add(candidate); ++i)
            candidate = name + "_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return candidate;
    }

    private static string Sanitize(string name)
    {
        var result = new StringBuilder(name.Length);
        if (name.Length != 0 && char.IsAsciiDigit(name[0])) result.Append('_');
        foreach (var rune in name.EnumerateRunes())
            result.Append(rune.IsAscii && char.IsAsciiLetterOrDigit((char)rune.Value) ? (char)rune.Value : '_');
        return result.ToString();
    }
}
