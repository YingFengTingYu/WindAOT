using Mono.Cecil;
using AssemblyNameInfo = System.Reflection.Metadata.AssemblyNameInfo;

namespace Dn2Cpp;

/// <summary>
/// An external entry is unconditional within a requested map when TrimTarget is null.
/// </summary>
public sealed record ExternalTypeMapping(TypeReference Target, TypeReference? TrimTarget);

public sealed class TypeMappingGroup
{
    private readonly Dictionary<string, ExternalTypeMapping> _external = new(StringComparer.Ordinal);
    private readonly Dictionary<TypeReference, TypeReference> _proxies = new(TypeMappingCatalog.TypeIdentity);

    internal TypeMappingGroup(TypeReference group) => Group = group;
    public TypeReference Group { get; }

    // ILC emits an invalid map with a throwing stub for the affected direction.
    // Don't fail unrelated requests or let a consumer silently use a partial map.
    public Exception? ExternalError { get; private set; }
    public Exception? ProxyError { get; private set; }
    public IReadOnlyDictionary<string, ExternalTypeMapping> External =>
        ExternalError is null ? _external : throw ExternalError;
    /// <summary>Each proxy depends on the constructability of its source key.</summary>
    public IReadOnlyDictionary<TypeReference, TypeReference> Proxies =>
        ProxyError is null ? _proxies : throw ProxyError;

    internal void AddExternal(string key, TypeReference target, TypeReference? trimTarget)
    {
        if (!_external.TryAdd(key, new(target, trimTarget)))
            throw new BadImageFormatException($"Duplicate external type map key '{key}' in {Group}.");
    }

    internal void AddProxy(TypeReference source, TypeReference proxy)
    {
        if (!_proxies.TryAdd(source, proxy))
            throw new BadImageFormatException($"Duplicate proxy type map source '{source}' in {Group}.");
    }

    internal void Invalidate(Exception error, bool external, bool proxy)
    {
        if (external) ExternalError ??= error;
        if (proxy) ProxyError ??= error;
    }
}

/// <summary>
/// Cecil adaptation of dotnet/runtime 11.0.1 Common/Compiler/TypeMapMetadata.cs
/// (Traverse mode). Use the same closed input set as ILDiet. References are
/// eligible for resolution, but only the entry assembly supplies initial groups.
/// </summary>
public sealed class TypeMappingCatalog : IDisposable
{
    private const string Target = "TypeMapAssemblyTargetAttribute`1";
    private const string External = "TypeMapAttribute`1";
    private const string Association = "TypeMapAssociationAttribute`1";
    private const string Interop = "System.Runtime.InteropServices";
    internal static readonly IEqualityComparer<TypeReference> TypeIdentity = new ResolvedTypeComparer();
    private readonly Dictionary<TypeReference, TypeMappingGroup> _groups = new(TypeIdentity);
    private List<AssemblyDefinition>? _owned;

    private TypeMappingCatalog(AssemblyDefinition? entry) => EntryAssembly = entry;

    public AssemblyDefinition? EntryAssembly { get; }
    public IReadOnlyDictionary<TypeReference, TypeMappingGroup> Groups => _groups;

    /// <summary>Absent groups have valid empty maps in NativeAOT.</summary>
    public TypeMappingGroup GetGroup(TypeReference group) =>
        _groups.TryGetValue(group, out var found) ? found : new TypeMappingGroup(group);

    /// <summary>
    /// Borrows Cecil assemblies. An explicit --typemap-entry-assembly overrides the
    /// executable, including for native libraries with no managed entry point.
    /// </summary>
    public static TypeMappingCatalog Read(AssemblyDefinition? entry, IAssemblyResolver resolver,
        string? typeMapEntryAssembly = null) => ReadCore(entry, resolver, typeMapEntryAssembly, null);

    internal static TypeMappingCatalog ReadCore(AssemblyDefinition? entry, IAssemblyResolver resolver,
        string? typeMapEntryAssembly, Action<TypeMappingGroup, CustomAttribute>? onRow)
    {
        if (typeMapEntryAssembly is not null)
            entry = ResolveAssembly(resolver, typeMapEntryAssembly);
        var result = new TypeMappingCatalog(entry);
        if (entry is null) return result;

        // Index assembly attributes once. Looking up only the requested group is
        // equivalent to retaining pending groups until another edge requests them.
        var index = new Dictionary<AssemblyDefinition, ILookup<TypeReference, CustomAttribute>>();
        var work = new Queue<(AssemblyDefinition Assembly, TypeMappingGroup? Group)>();
        var visited = new HashSet<(AssemblyDefinition, TypeMappingGroup)>();
        work.Enqueue((entry, null));
        while (work.TryDequeue(out var item))
        {
            if (!index.TryGetValue(item.Assembly, out var attributes))
            {
                attributes = item.Assembly.CustomAttributes.Where(IsMapAttribute)
                    .ToLookup(a => ((GenericInstanceType)a.AttributeType).GenericArguments[0], TypeIdentity);
                index.Add(item.Assembly, attributes);
            }
            if (item.Group is not null)
                Visit(item.Assembly, item.Group, attributes[item.Group.Group]);
            else
                foreach (var group in attributes)
                {
                    var map = new TypeMappingGroup(group.Key);
                    result._groups.Add(group.Key, map);
                    Visit(item.Assembly, map, group);
                }
        }
        return result;

        void Visit(AssemblyDefinition assembly, TypeMappingGroup group, IEnumerable<CustomAttribute> attributes)
        {
            if (!visited.Add((assembly, group))) return;
            foreach (var attribute in attributes)
            {
                onRow?.Invoke(group, attribute);
                string kind = attribute.AttributeType.Name;
                // ILC resolves serialized System.Type arguments during decoding.
                // Cecil leaves them as references, including types nested within
                // a constructed generic. Never hand an unresolved target to ILDiet.
                var args = attribute.ConstructorArguments;
                foreach (var arg in args)
                    if (arg.Value is TypeReference type && !IsResolvable(type))
                        throw new TypeLoadException($"Unresolved type map argument '{type}' in {assembly.Name.Name}.");
                try
                {
                    switch (kind, args)
                    {
                        case (Target, [{ Value: string name }]):
                            work.Enqueue((ResolveAssembly(resolver, name), group));
                            break;
                        case (External, [{ Value: string key }, { Value: TypeReference target }]):
                            group.AddExternal(key, target, null);
                            break;
                        case (External, [{ Value: string key }, { Value: TypeReference target },
                                        { Value: TypeReference trimTarget }]):
                            group.AddExternal(key, target, trimTarget);
                            break;
                        case (Association, [{ Value: TypeReference source }, { Value: TypeReference proxy }]):
                            group.AddProxy(source, proxy);
                            break;
                        default:
                            throw new BadImageFormatException($"Invalid {kind} in {assembly.Name.Name}.");
                    }
                }
                catch (Exception e) when (e is BadImageFormatException or FileNotFoundException or TypeLoadException)
                {
                    group.Invalidate(e, kind != Association, kind != External);
                }
            }
        }
    }

    internal static bool IsMapAttribute(CustomAttribute attribute)
    {
        if (attribute.AttributeType is not GenericInstanceType { GenericArguments.Count: 1 } type
            || type.ElementType.Namespace != Interop
            || type.ElementType.Name is not (Target or External or Association))
            return false;
        // ILC looks up the attribute type with NotFoundBehavior.ReturnNull.
        // A provider may have groups whose dependencies aren't in this input.
        try
        {
            return type.Resolve() is not null && IsResolvable(type.GenericArguments[0]);
        }
        catch (AssemblyResolutionException) { return false; }
    }

    private static bool IsResolvable(TypeReference type) => type switch
    {
        GenericInstanceType g => IsResolvable(g.ElementType) && g.GenericArguments.All(IsResolvable),
        TypeSpecification s => IsResolvable(s.ElementType),
        _ => type.Resolve() is not null
    };

    private static AssemblyDefinition ResolveAssembly(IAssemblyResolver resolver, string name)
    {
        if (!AssemblyNameInfo.TryParse(name, out var identity))
            throw new BadImageFormatException($"Invalid type map assembly name '{name}'.");
        try
        {
            return resolver.Resolve(AssemblyNameReference.Parse(identity.FullName));
        }
        catch (AssemblyResolutionException e)
        {
            throw new FileNotFoundException($"Type map assembly '{name}' was not supplied.", name, e);
        }
    }

    /// <summary>Owns the supplied file set until disposal. Never probes the host runtime.</summary>
    public static TypeMappingCatalog ReadFiles(string entryPath, IEnumerable<string> references,
        string? typeMapEntryAssembly = null)
    {
        var resolver = new ClosedResolver();
        var metadata = new ClosedMetadataResolver(resolver, static _ => { });
        var assemblies = new List<AssemblyDefinition>();
        try
        {
            var paths = references.Prepend(entryPath).Select(Path.GetFullPath)
                .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (string path in paths)
            {
                var assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters
                {
                    AssemblyResolver = resolver, MetadataResolver = metadata,
                    ReadingMode = ReadingMode.Deferred, ReadSymbols = false
                });
                assemblies.Add(assembly);
                resolver.Add(assembly);
            }
            resolver.Complete();
            var result = Read(assemblies[0], resolver, typeMapEntryAssembly);
            result._owned = assemblies;
            return result;
        }
        catch
        {
            foreach (var assembly in assemblies) assembly.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (_owned is null) return;
        foreach (var assembly in _owned) assembly.Dispose();
        _owned = null;
    }

    // Cecil's FullName loses the defining assembly (also inside generic arguments).
    // Resolve forwarders before comparing definitions in the same closed universe.
    private sealed class ResolvedTypeComparer : IEqualityComparer<TypeReference>
    {
        public bool Equals(TypeReference? x, TypeReference? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            if (x is GenericInstanceType a && y is GenericInstanceType b)
                return Equals(a.ElementType, b.ElementType) && a.GenericArguments.SequenceEqual(b.GenericArguments, this);
            if (x is ArrayType ax && y is ArrayType ay)
                return ax.IsVector == ay.IsVector && ax.Rank == ay.Rank && Equals(ax.ElementType, ay.ElementType);
            if (x is TypeSpecification || y is TypeSpecification)
                return x is TypeSpecification sx && y is TypeSpecification sy
                    && sx.MetadataType == sy.MetadataType && Equals(sx.ElementType, sy.ElementType);
            return Definition(x) == Definition(y);
        }

        public int GetHashCode(TypeReference type)
        {
            if (type is not TypeSpecification shape) return Definition(type).GetHashCode();
            int hash = HashCode.Combine(shape.MetadataType, GetHashCode(shape.ElementType));
            if (shape is ArrayType array) return HashCode.Combine(hash, array.IsVector, array.Rank);
            if (shape is GenericInstanceType generic)
                foreach (var argument in generic.GenericArguments)
                    hash = HashCode.Combine(hash, GetHashCode(argument));
            return hash;
        }

        private static TypeDefinition Definition(TypeReference type) =>
            type.Resolve() ?? throw new TypeLoadException($"Unresolved type map type '{type}' in '{type.Scope}'.");
    }
}
