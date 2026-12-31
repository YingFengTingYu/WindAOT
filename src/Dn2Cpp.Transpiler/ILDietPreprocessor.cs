using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;

namespace Dn2Cpp;

internal static class ILDietPreprocessor
{
    internal static List<string> Run(AssemblyLoadSet loadSet, TranspileOptions options,
        IEmitBackend backend, out string preservation, out bool cutsValidated, out ILDietResultState state)
    {
        IReadOnlyList<string> paths = loadSet.Paths;
        foreach (string argument in options.ILDietArguments)
            if (argument is "--request" or "--result")
                throw new NotSupportedException("--ildiet-arg cannot override reserved ILDiet option: " + argument);
        string cppDirectory = Path.GetFullPath(options.OutDir);
        string output = Path.GetFullPath(options.ILDietOutput ?? Path.Combine(cppDirectory, "ildiet"));
        if (IsWithin(cppDirectory, output))
            throw new NotSupportedException("--ildiet-output must not contain the C++ output directory");
        Directory.CreateDirectory(cppDirectory);
        var request = new DietRequest
        {
            Input = Path.GetFullPath(paths[0]),
            Output = output,
            CopyAll = options.HotupdateBase,
            TypeMapEntryAssembly = options.TypeMapEntryAssembly,
            UseEntryPointTypeMaps = loadSet.HasEntryPointTypeMaps,
            StrippingLevel = options.StrippingLevel,
            VerifiedFramework = options.VerifiedFramework,
            TargetOS = string.IsNullOrEmpty(options.TargetOS) ? null : options.TargetOS,
            InvariantGlobalization = options.InvariantGlobalization,
            PredefinedCulturesOnly = options.PredefinedCulturesOnly,
            TokenMap = options.ILDietTokenMap,
            MapMethodBodies = options.StackTraceLineNumbers || options.MethodOrder is not null,
            RootNamedMethods = options.ReflectionMembers != ReflectionMemberPolicy.Default,
            WorkBudget = options.ILDietWorkBudget,
            ShowOutputPath = options.ShowILDietOutputPath,
        };
        if (options.StrippingLevel.UsesTypeWideRetention())
            request.FrameworkAssets = ILDietProtocol.FrameworkAssetsDigest(paths.Count, loadSet.TargetFrameworkIndexes);
        for (int i = 1; i < paths.Count; i++)
            request.References.Add(Path.GetFullPath(paths[i]));
        request.UnmanagedEntryPointAssemblies.AddRange(options.UnmanagedEntryPointAssemblies);
        var rootAssemblies = options.RootAssemblies.Concat(options.RuntimeDirectives
            .SelectMany(file => file.Assemblies).Where(a => a.Dynamic).Select(a => a.Name)).ToArray();
        if (rootAssemblies.Length != 0)
        {
            var remaining = new HashSet<string>(rootAssemblies, StringComparer.OrdinalIgnoreCase);
            foreach (string path in paths)
            {
                using var pe = new PEReader(File.OpenRead(path));
                var reader = pe.GetMetadataReader();
                string assembly = reader.GetString(reader.GetAssemblyDefinition().Name);
                if (!remaining.Remove(assembly)) continue;
                foreach (var handle in reader.TypeDefinitions)
                {
                    var type = reader.GetTypeDefinition(handle);
                    if (reader.StringComparer.Equals(type.Name, "<Module>")) continue;
                    request.Roots.Add(RawTypeIdentity.FromType(reader, handle, assembly));
                }
                if (remaining.Count == 0) break;
            }
            if (remaining.Count != 0)
                throw new NotSupportedException("Root assembly is not loaded: " + string.Join(", ", remaining));
        }
        request.SkipAssemblies.AddRange(options.ILDietSkipAssemblies);
        foreach (string path in options.LinkXmlFiles)
            request.LinkXml.Add(Path.GetFullPath(path));
        request.TrimmerRootDescriptors.AddRange(options.TrimmerRootDescriptors);
        foreach (string path in options.ProjectRoots)
            request.ProjectRoots.Add(Path.GetFullPath(path));
        request.Features.AddRange(options.LinkFeatures);
        foreach (var (name, value) in options.FeatureSwitches)
            request.FeatureSwitches.Add(name, value);
        if (options.ReflectionRoots is { } roots) request.ReflectionRoots.AddRange(roots);
        if (options.CutMethods is { } cuts) request.Cuts.AddRange(cuts);
        var policy = new ILDietRootPolicy();
        backend.ConfigureILDiet(policy, paths, options);
        request.RewriteAssemblies.AddRange(policy.RewriteAssemblies);
        request.TypeRoots.AddRange(policy.TypeRoots);
        request.Roots.AddRange(policy.FullTypeRoots);
        request.MethodRoots.AddRange(policy.MethodRoots);
        request.ConditionalMembers.AddRange(policy.ConditionalMembers);
        request.ConditionalNestedMethods.AddRange(policy.ConditionalNestedMethods);
        request.SuppressedSeedTypes.AddRange(policy.SuppressedSeedTypes);
        request.RegistrationAttributes.AddRange(policy.RegistrationAttributes);
        request.ConstructorRegistries.AddRange(policy.ConstructorRegistries);
        request.Roots.AddRange(policy.Resolve(paths, options.RuntimeDirectives, request).ToArray());

        DietResult result;
        try
        {
            if (options.ILDietArguments.Count != 0)
                request.ApplyArguments(options.ILDietArguments);
            result = DietRunner.Run(request, log: Console.Out, error: Console.Error);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
        {
            throw new NotSupportedException("ILDiet: " + ex.Message, ex);
        }
        if (result.Contract != request.GetContractDigest())
            throw new NotSupportedException("ILDiet returned a different retention contract");
        if (!result.Counters.Keys.SequenceEqual(ILDietProtocol.CounterNames)
            || result.Counters.Values.Any(value => value < 0))
            throw new NotSupportedException("ILDiet returned invalid counters");
        foreach (var diagnostic in result.Diagnostics)
            if (string.IsNullOrEmpty(diagnostic.Kind) || string.IsNullOrEmpty(diagnostic.Scope)
                || string.IsNullOrEmpty(diagnostic.Reason))
                throw new NotSupportedException("ILDiet returned an incomplete diagnostic");

        // The result object carries metadata only. Check the actual files that
        // the compiler will open, including order, copied bytes and the pointer.
        var assemblies = result.Assemblies;
        if (assemblies.Count != paths.Count)
            throw new NotSupportedException("ILDiet changed the number of assemblies");
        var stripped = assemblies.Select(assembly => assembly.Path).ToList();
        string generation = result.Generation;
        if (!generation.StartsWith("g-", StringComparison.Ordinal) || !StableHash.IsHex(generation.Substring(2)))
            throw new NotSupportedException("ILDiet returned an invalid generation");
        string generationDirectory = Path.Combine(output, generation);
        RequireDirectory(generationDirectory);
        RequireDirectory(output);
        cutsValidated = result.CutsValidated;
        bool registries = result.ConstructorRegistriesRewritten;
        string fallback = result.Fallback;
        if (fallback is not ("none" or "hot-update" or "generic-cut" or "budget"))
            throw new NotSupportedException("ILDiet returned an invalid fallback state");
        preservation = result.Preservation;
        if (options.HotupdateBase && fallback != "hot-update"
            || !options.HotupdateBase && fallback == "hot-update"
            || fallback == "generic-cut" && cutsValidated
            || !cutsValidated && fallback is not ("hot-update" or "generic-cut"))
            throw new NotSupportedException("ILDiet returned an inconsistent fallback reason");
        RequireOutput(preservation, generationDirectory);
        if (Path.GetFileName(preservation) != "preservation.xml")
            throw new NotSupportedException("ILDiet returned an invalid preservation descriptor path");
        var modes = new List<ILDietAssemblyMode>();
        var generationHash = new StableHash();
        bool anyRegistry = false;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < stripped.Count; i++)
        {
            RequireOutput(stripped[i], generationDirectory);
            string identity = AssemblyIdentity(paths[i]);
            if (identity != AssemblyIdentity(stripped[i]))
                throw new NotSupportedException("ILDiet changed assembly identity or load order: " + paths[i]);
            var assembly = assemblies[i];
            string name = assembly.Name;
            string filename = name + ".dll";
            if (name != identity.Substring(0, identity.IndexOf(',')) || !names.Add(name)
                || Path.GetFileName(stripped[i]) != filename)
                throw new NotSupportedException("ILDiet returned an invalid assembly name or load order");
            string mode = assembly.Mode;
            if (mode is not ("copied" or "rewritten"))
                throw new NotSupportedException("ILDiet returned an invalid assembly mode");
            bool rewritten = assembly.RegistryRewritten;
            if (rewritten && mode != "rewritten" || fallback != "none" && (mode != "copied" || rewritten)
                || options.ILDietSkipAssemblies.Contains(name) && mode != "copied")
                throw new NotSupportedException("ILDiet returned an inconsistent assembly rewrite state");
            string hash = assembly.Hash;
            byte[] bytes = File.ReadAllBytes(stripped[i]);
            var actual = new StableHash();
            actual.AddBytes(bytes);
            if (!StableHash.IsHex(hash) || hash != actual.Hex())
                throw new NotSupportedException("ILDiet returned an invalid assembly hash: " + name);
            if (mode == "copied" && !bytes.SequenceEqual(File.ReadAllBytes(paths[i])))
                throw new NotSupportedException("ILDiet changed an assembly marked copied: " + name);
            generationHash.AddText(filename);
            generationHash.AddFrame(bytes);
            modes.Add(new ILDietAssemblyMode(name, mode, rewritten, assembly.OriginalMethodTokens));
            anyRegistry |= rewritten;
        }
        generationHash.AddText("preservation.xml");
        generationHash.AddFrame(File.ReadAllBytes(preservation));
        if (generation != "g-" + generationHash.Hex() || anyRegistry != registries)
            throw new NotSupportedException("ILDiet returned an inconsistent generation or registry state");
        if (Directory.EnumerateFileSystemEntries(generationDirectory).Count() != stripped.Count + 1)
            throw new NotSupportedException("ILDiet returned an incomplete or modified generation");
        string pointer = Path.Combine(output, "ildiet-result.xml");
        if (!File.Exists(pointer) || File.ReadAllText(pointer) != result.ManifestText)
            throw new NotSupportedException("ILDiet result does not match its published generation pointer");
        if (result.Counters["fallback"] != (fallback == "none" ? 0 : 1)
            || result.Counters["fallback.assemblies"] != (fallback == "none" ? 0 : paths.Count))
            throw new NotSupportedException("ILDiet returned inconsistent fallback counters");
        state = new ILDietResultState(registries, modes, fallback);
        if (fallback != "none")
            Console.Error.WriteLine("[dn2cpp] ILDiet used copy-all fallback; original assembly bytes were preserved.");
        return stripped;
    }

    private static string AssemblyIdentity(string path)
    {
        using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(File.ReadAllBytes(path)));
        var reader = pe.GetMetadataReader();
        var assembly = reader.GetAssemblyDefinition();
        var identity = new StringBuilder(reader.GetString(assembly.Name));
        var version = assembly.Version;
        identity.Append(',').Append(version.Major).Append('.').Append(version.Minor)
            .Append('.').Append(version.Build).Append('.').Append(version.Revision)
            .Append(',').Append(reader.GetString(assembly.Culture)).Append(',');
        foreach (byte value in reader.GetBlobBytes(assembly.PublicKey))
        {
            identity.Append("0123456789abcdef"[value >> 4]);
            identity.Append("0123456789abcdef"[value & 15]);
        }
        return identity.ToString();
    }

    private static void RequireOutput(string path, string directory)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) != Path.GetFullPath(directory)
            || !File.Exists(path) || new FileInfo(path).LinkTarget is not null)
            throw new NotSupportedException("ILDiet result is missing or outside its output directory: " + path);
    }

    private static void RequireDirectory(string directory)
    {
        if (!Directory.Exists(directory) || new DirectoryInfo(directory).LinkTarget is not null)
            throw new NotSupportedException("ILDiet generation is missing or a symbolic link");
    }

    private static bool IsWithin(string path, string directory)
    {
        string root = directory.TrimEnd(new[] { '/', '\\' });
        var comparison = Path.DirectorySeparatorChar == '\\'
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(path, root, comparison)
            || path.StartsWith(root + Path.DirectorySeparatorChar, comparison);
    }
}

internal sealed record ILDietAssemblyMode(string Name, string Mode, bool RegistryRewritten,
    IReadOnlyDictionary<int, int>? OriginalMethodTokens);

internal sealed record ILDietResultState(bool RegistriesRewritten, IReadOnlyList<ILDietAssemblyMode> Assemblies, string Fallback);
