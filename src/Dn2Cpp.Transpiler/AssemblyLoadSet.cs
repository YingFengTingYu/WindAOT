using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Dn2Cpp;

/// <summary>Resolves metadata references before any transpiler model is constructed.</summary>
internal sealed class AssemblyLoadSet
{
    internal readonly List<string> Paths = new();
    internal string? CoreLibPath { get; private set; }
    internal bool HasEntryPointTypeMaps { get; private set; }
    internal string? RuntimePackVersion { get; private set; }
    internal HashSet<int> TargetFrameworkIndexes { get; private set; } = new();
    internal readonly Dictionary<string, Compilation.DefaultRefOutcome> DefaultRefStatus =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed class AssemblyReferences
    {
        internal string Name = "";
        internal bool HasDefaultPrincipalAccessor;
        internal readonly List<string> References = new();
        internal readonly HashSet<string> NamedAccessorReferences = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly List<AssemblyReferences> _assemblies = new();
    internal string AssemblyName(int index) => _assemblies[index].Name;

    private AssemblyReferences Add(string path, bool checkTypeMaps = false)
    {
        using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(File.ReadAllBytes(path)));
        var reader = pe.GetMetadataReader();
        if (checkTypeMaps && pe.PEHeaders.CorHeader is { EntryPointTokenOrRelativeVirtualAddress: not 0 })
        {
            // Only declarations can contribute rows. Check for their generic
            // attribute definitions on the first input while its PE is open.
            foreach (var handle in reader.TypeReferences)
            {
                var type = reader.GetTypeReference(handle);
                if (reader.StringComparer.Equals(type.Namespace, "System.Runtime.InteropServices")
                    && reader.GetString(type.Name) is "TypeMapAttribute`1" or "TypeMapAssociationAttribute`1"
                        or "TypeMapAssemblyTargetAttribute`1")
                {
                    HasEntryPointTypeMaps = true;
                    break;
                }
            }
        }
        var assembly = new AssemblyReferences
        {
            Name = reader.GetString(reader.GetAssemblyDefinition().Name),
            HasDefaultPrincipalAccessor = DefaultPrincipalContract.HasAccessor(reader),
        };
        foreach (var handle in reader.AssemblyReferences)
            assembly.References.Add(reader.GetString(reader.GetAssemblyReference(handle).Name));
        if (assembly.HasDefaultPrincipalAccessor)
            assembly.References.Add(DefaultPrincipalContract.TargetAssembly);
        assembly.NamedAccessorReferences.UnionWith(NamedAccessorDependencies.Read(reader));
        assembly.References.AddRange(assembly.NamedAccessorReferences.OrderBy(name => name, StringComparer.Ordinal));
        Paths.Add(path);
        _assemblies.Add(assembly);
        if (assembly.Name == "System.Private.CoreLib" && CoreLibPath is null)
        {
            CoreLibPath = path;
            RuntimePackVersion = TargetFrameworkAssets.RuntimePackVersion(reader);
        }
        return assembly;
    }

    internal static AssemblyLoadSet Resolve(IReadOnlyList<string> paths, TranspileOptions options,
        bool allowHostCoreLib = false)
    {
        var result = new AssemblyLoadSet();
        var framework = options.TargetFrameworkPaths;
        foreach (string path in paths)
        {
            var assembly = result.Add(path, result.Paths.Count == 0 && options.UseEntryPointTypeMaps);
            if (framework != null && framework.TryGetValue(assembly.Name, out string? expected) &&
                !string.Equals(Path.GetFullPath(path), Path.GetFullPath(expected),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidDataException($"'{path}' conflicts with target framework assembly '{expected}'.");
        }
        string? frameworkDirectory = null;
        if (options.AutoRef)
        {
            if (framework != null)
            {
                if (!framework.TryGetValue("System.Private.CoreLib", out string? targetCore))
                    throw new InvalidDataException("Missing System.Private.CoreLib in the selected target pack.");
                if (result.CoreLibPath == null && result.Add(targetCore).Name != "System.Private.CoreLib")
                    throw new BadImageFormatException($"Expected System.Private.CoreLib in '{targetCore}'.");
            }
            else if (allowHostCoreLib && result.CoreLibPath is null)
            {
                string corePath = DefaultCoreLibrary();
                if (File.Exists(corePath))
                {
                    result.Add(corePath);
                    if (result.CoreLibPath is null)
                        throw new BadImageFormatException($"Expected System.Private.CoreLib in '{corePath}'.");
                }
            }
            if (result.CoreLibPath is { } coreLib)
                frameworkDirectory = Path.GetDirectoryName(Path.GetFullPath(coreLib));
        }
        if (frameworkDirectory is not null)
            result.LoadReferenceClosure(frameworkDirectory, framework);
        if (options.DefaultRefDir is { } dir)
        {
            bool injected = result.InjectDefaultRefs(dir, options);
            if (injected && frameworkDirectory is not null)
                result.LoadReferenceClosure(frameworkDirectory, framework);
        }
        if (options.VerifiedFramework is { } selected)
            result.TargetFrameworkIndexes = selected.Classify(result.Paths, options.TargetOS);
        else if (options.StrippingLevel.UsesTypeWideRetention())
            result.TargetFrameworkIndexes = TargetFrameworkAssets.Classify(result.Paths);
        return result;
    }

    // An explicit target CoreLib always wins. The managed CLI reads its own
    // runtime. Native hosts have no file for typeof(object) and ship a separate
    // set of framework IL files, which are only read as compilation inputs.
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile", "IL3000",
        Justification = "An empty assembly location selects the packaged framework IL.")]
    private static string DefaultCoreLibrary()
    {
        string location = typeof(object).Assembly.Location;
        return string.IsNullOrEmpty(location)
            ? Path.Combine(AppContext.BaseDirectory, "framework", "System.Private.CoreLib.dll")
            : location;
    }

    /// <summary>Only requested implementation assemblies join the closure.
    /// Explicit references keep their existing module positions.</summary>
    private void LoadReferenceClosure(string frameworkDirectory, IReadOnlyDictionary<string, string>? framework)
    {
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in _assemblies)
            loaded.Add(assembly.Name);
        var queue = new Queue<AssemblyReferences>(_assemblies);
        while (queue.Count != 0)
        {
            var assembly = queue.Dequeue();
            foreach (string name in assembly.References)
            {
                if (!loaded.Add(name))
                    continue;
                string path;
                if (framework != null)
                {
                    if (!framework.TryGetValue(name, out string? resolved)) continue;
                    path = resolved;
                }
                else
                {
                    path = Path.Combine(frameworkDirectory, name + ".dll");
                    if (!File.Exists(path)) continue;
                }
                if (name == DefaultPrincipalContract.TargetAssembly)
                {
                    using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(File.ReadAllBytes(path)));
                    var reader = pe.GetMetadataReader();
                    if (!reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, name))
                        throw new NotSupportedException("default principal dependency has an unexpected assembly identity");
                }
                var added = Add(path);
                if ((framework != null || assembly.NamedAccessorReferences.Contains(name)) &&
                    !added.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    throw new BadImageFormatException($"'{path}' defines '{added.Name}', expected '{name}'.");
                loaded.Add(added.Name);
                queue.Enqueue(added);
            }
        }
    }

    private bool InjectDefaultRefs(string directory, TranspileOptions options)
    {
        var loaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in _assemblies)
            loaded.Add(assembly.Name);
        var off = new HashSet<string>(options.NoDefaultRefs ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        if (options.UseFrameworkHttp)
            off.Add("DnHttp");
        bool any = false;
        foreach (var (shim, trigger) in Compilation.DefaultReferences)
        {
            Compilation.DefaultRefOutcome outcome;
            if (!loaded.Contains(trigger))
                outcome = Compilation.DefaultRefOutcome.TriggerAbsent;
            else if (off.Contains(shim))
                outcome = Compilation.DefaultRefOutcome.Suppressed;
            else if (loaded.Contains(shim))
                outcome = Compilation.DefaultRefOutcome.AlreadyLoaded;
            else
            {
                string path = Path.Combine(directory, shim + ".dll");
                if (!File.Exists(path))
                    outcome = Compilation.DefaultRefOutcome.NotFound;
                else
                {
                    var assembly = Add(path);
                    if (!string.Equals(assembly.Name, shim, StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException(
                            $"default reference {path}: assembly name is '{assembly.Name}', expected '{shim}'");
                    loaded.Add(assembly.Name);
                    outcome = Compilation.DefaultRefOutcome.Injected;
                    any = true;
                }
            }
            DefaultRefStatus[shim] = outcome;
        }
        return any;
    }
}
