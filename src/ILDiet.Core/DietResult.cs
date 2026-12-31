using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;

namespace Dn2Cpp;

public sealed record DietAssemblyResult(string Name, string Path, string Mode, string Hash, bool RegistryRewritten)
{
    /// <summary>Rewritten MethodDef token to input token for bodies still present, excluding stubs.</summary>
    public IReadOnlyDictionary<int, int>? OriginalMethodTokens { get; internal init; }
}

public sealed record DietDiagnostic(string Kind, string Scope, string Reason);

/// <summary>A published generation, detached from the scanner and its assembly readers.</summary>
public sealed class DietResult
{
    public string Input => Assemblies[0].Path;
    public string Preservation { get; }
    public string Generation { get; }
    public string Contract { get; }
    public string Fallback { get; }
    public bool CutsValidated { get; }
    public bool ConstructorRegistriesRewritten { get; }
    /// <summary>The entry assembly followed by references in request order.</summary>
    public IReadOnlyList<DietAssemblyResult> Assemblies { get; }
    public IReadOnlyDictionary<string, long> Counters { get; }
    public IReadOnlyList<DietDiagnostic> Diagnostics { get; }
    public string ManifestText { get; }
    public string? TypeMapEntryAssembly { get; }

    /// <summary>Reads selected maps with final output tokens. Dispose the returned catalog after use.</summary>
    public TypeMappingCatalog OpenTypeMappings() =>
        TypeMappingCatalog.ReadFiles(Input, Assemblies.Skip(1).Select(a => a.Path),
            TypeMapEntryAssembly ?? throw new InvalidOperationException("No type map entry assembly requested."));

    internal DietResult(IEnumerable<DietAssemblyResult> assemblies, string preservation, string generation,
        string contract, string fallback, bool cutsValidated, bool constructorRegistriesRewritten,
        IEnumerable<KeyValuePair<string, long>> counters, IEnumerable<DietDiagnostic> diagnostics,
        string? typeMapEntryAssembly)
    {
        Assemblies = Array.AsReadOnly(assemblies.ToArray());
        Preservation = preservation;
        Generation = generation;
        Contract = contract;
        Fallback = fallback;
        CutsValidated = cutsValidated;
        ConstructorRegistriesRewritten = constructorRegistriesRewritten;
        TypeMapEntryAssembly = typeMapEntryAssembly;
        // The graph's enumeration order is part of the v2 manifest.
        Counters = new ReadOnlyDictionary<string, long>(new OrderedDictionary<string, long>(counters, StringComparer.Ordinal));
        Diagnostics = Array.AsReadOnly(diagnostics.OrderBy(item => item.Scope, StringComparer.Ordinal)
            .ThenBy(item => item.Reason, StringComparer.Ordinal).ToArray());
        ManifestText = BuildManifest();
    }

    internal static string Xml(string value) => DietRequest.Escape(value)
        .Replace("\r", "&#13;").Replace("\n", "&#10;").Replace("\t", "&#9;");

    private string BuildManifest()
    {
        var text = new StringBuilder("<ildietResult version=\"2\" input=\"").Append(Xml(Input))
            .Append("\" preservation=\"").Append(Xml(Preservation))
            .Append("\" generation=\"").Append(Generation)
            .Append("\" contract=\"").Append(Contract)
            .Append("\" fallback=\"").Append(Fallback)
            .Append("\" cutsValidated=\"").Append(CutsValidated ? "true" : "false")
            .Append("\" constructorRegistriesRewritten=\"").Append(ConstructorRegistriesRewritten ? "true" : "false")
            .Append("\">\n");
        for (int i = 1; i < Assemblies.Count; i++)
            text.Append("  <reference path=\"").Append(Xml(Assemblies[i].Path)).Append("\" />\n");
        foreach (var assembly in Assemblies)
            text.Append("  <assembly name=\"").Append(Xml(assembly.Name))
                .Append("\" mode=\"").Append(assembly.Mode)
                .Append("\" hash=\"").Append(assembly.Hash).Append("\" registryRewritten=\"")
                .Append(assembly.RegistryRewritten ? "true" : "false").Append("\" />\n");
        text.Append("  <counters");
        foreach (var counter in Counters)
            text.Append(' ').Append(counter.Key).Append("=\"").Append(counter.Value.ToString(CultureInfo.InvariantCulture)).Append('"');
        text.Append(" />\n");
        foreach (var diagnostic in Diagnostics)
            text.Append("  <diagnostic kind=\"").Append(Xml(diagnostic.Kind)).Append("\" scope=\"").Append(Xml(diagnostic.Scope))
                .Append("\" reason=\"").Append(Xml(diagnostic.Reason)).Append("\" />\n");
        return text.Append("</ildietResult>\n").ToString();
    }
}
