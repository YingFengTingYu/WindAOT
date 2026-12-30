using Mono.Cecil;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private string? _typeMapEntry;
    internal bool TypeMappingEnabled => _typeMapEntry is not null;
    private readonly HashSet<(string Group, bool External)> _typeMapRequests = new();
    private readonly HashSet<string> _typeMapUsed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _typeMapConstructed = new(StringComparer.Ordinal);
    private int _mapAllocationCursor;
    private bool _mapDirty;
    private readonly List<TypeMappingEntry> _mapCandidates = new();
    private readonly HashSet<(string Group, bool External)> _importedMapRequests = new();
    internal sealed record TypeMappingEntry(TypeDesc Group, string? Name, TypeDesc? Condition, TypeDesc Target)
    {
        internal bool Active;
    }

    internal IEnumerable<TypeMappingEntry> ActiveTypeMappings =>
        _mapCandidates.Where(row => row.Active);
    internal bool HasTypeMapRequests => _typeMapRequests.Count != 0;

    private void ConfigureTypeMappings(IReadOnlyList<string> _, TranspileOptions options)
    {
        _typeMapEntry = options.TypeMapEntryAssembly;
    }

    private void NoteTypeMappingRequest(MethodInfo method)
    {
        if (!TypeMappingEnabled || method.Module.AssemblyName != "System.Private.CoreLib"
            || method.DeclaringClass.FullName != "System.Runtime.InteropServices.TypeMapping"
            || method.Context.MethodArgs is not [var group]
            || ContainsGenericVar(group) || ContainsCanonPlaceholder(group)) return;
        _mapDirty |= _typeMapRequests.Add((MangleArg(group), method.Name == "GetOrCreateExternalTypeMapping"));
    }

    private void NoteTypeMappingUse(TypeDesc? type, bool newArray = false)
    {
        if (!TypeMappingEnabled || type is null || ContainsGenericVar(type) || ContainsCanonPlaceholder(type)) return;
        if (newArray)
        {
            string array = MangleArg(TypeDesc.MakeSZArray(type));
            _mapDirty |= _typeMapConstructed.Add(array);
            _mapDirty |= _typeMapUsed.Add(array);
        }
        _mapDirty |= _typeMapUsed.Add(MangleArg(type));
        if (type.Element is { } element) NoteTypeMappingUse(element);
    }

    private void ImportTypeMappings()
    {
        if (_typeMapRequests.Count == _importedMapRequests.Count) return;
        var requests = _typeMapRequests.Except(_importedMapRequests).ToHashSet();
        // ILDiet may have renumbered rows. Resolve with the final load set,
        // then translate the defining module and token into this compilation's
        // ordinary instantiation cache before disposing all Cecil readers.
        using var catalog = TypeMappingCatalog.ReadFiles(AppModule.Path, Modules.Skip(1).Select(m => m.Path), _typeMapEntry);
        var modules = Modules.ToDictionary(m =>
            (m.AssemblyName, m.Reader.GetGuid(m.Reader.GetModuleDefinition().Mvid)));
        TypeDesc Import(TypeReference type)
        {
            if (type is ArrayType array)
                return array.IsVector ? TypeDesc.MakeSZArray(Import(array.ElementType))
                    : TypeDesc.MakeMDArray(Import(array.ElementType), array.Rank);
            if (type is PointerType pointer) return TypeDesc.MakePointer(Import(pointer.ElementType));
            if (type is ByReferenceType reference) return TypeDesc.MakeByRef(Import(reference.ElementType));
            var definition = type.Resolve() ?? throw new TypeLoadException(type.FullName);
            var assembly = definition.Module;
            if (!modules.TryGetValue((assembly.Assembly.Name.Name, assembly.Mvid), out var module))
                throw new TypeLoadException($"Type map module missing from compilation: {assembly.Name} ({assembly.Mvid})");
            var handle = SRME.TypeDefinitionHandle((int)definition.MetadataToken.RID);
            return type is GenericInstanceType generic
                ? TypeDesc.MakeClass(Instantiate(module, handle, generic.GenericArguments.Select(Import).ToArray()))
                : GetTypeDescForDefinition(module, handle);
        }
        foreach (var map in catalog.Groups.Values)
        {
            var group = Import(map.Group);
            var nameKey = MangleArg(group);
            // Invalid metadata affects only its queried direction. A later
            // reachability pass can discover another group via a live proxy.
            if (requests.Contains((nameKey, false)))
                foreach (var (source, proxy) in map.Proxies)
                    _mapCandidates.Add(new(group, null, Import(source), Import(proxy)));
            if (!requests.Contains((nameKey, true))) continue;
            foreach (var (name, entry) in map.External)
            {
                var trim = entry.TrimTarget;
                while (trim is PointerType or ByReferenceType or ArrayType)
                {
                    if (trim is ArrayType { IsVector: true } vector && vector.ElementType.IsValueType) break;
                    trim = ((TypeSpecification)trim).ElementType;
                }
                _mapCandidates.Add(new(group, name, trim is null ? null : Import(trim), Import(entry.Target)));
            }
        }
        _importedMapRequests.UnionWith(requests);
    }

    private bool ReachPendingTypeMappings()
    {
        if (!HasTypeMapRequests || !_mapDirty && _mapAllocationCursor == _allocatedTypeOrder.Count) return false;
        ImportTypeMappings();
        while (_mapAllocationCursor < _allocatedTypeOrder.Count)
        {
            // Constructed EETypes require their closed base chain as well.
            for (var cls = _allocatedTypeOrder[_mapAllocationCursor++]; cls is not null; cls = cls.BaseClass)
            {
                var type = WellKnownPrimitive(cls.FullName) ?? TypeDesc.MakeClass(cls);
                var key = MangleArg(type);
                if (!_typeMapConstructed.Add(key)) break;
                _typeMapUsed.Add(key);
                _mapDirty = true;
            }
        }
        if (!_mapDirty) return false;
        _mapDirty = false;
        bool changed = false;
        foreach (var row in _mapCandidates)
        {
            bool external = row.Name is not null;
            if (row.Active) continue;
            if (row.Condition is { } source
                && !(external ? _typeMapUsed : _typeMapConstructed).Contains(MangleArg(source))) continue;
            row.Active = true;
            changed = true;
            NoteTypeIdentityClosure(row.Group);
            if (!external) NoteTypeIdentityClosure(row.Condition!);
            NoteTypeIdentityClosure(row.Target);
            NoteTypeMappingUse(row.Target);
            // This is a Type-based Activator call. A direct constructor edge
            // alone would keep the IL but omit its reflection invoker.
            if (row.Target.Class is { IsAbstract: false, IsInterface: false } owner
                && PublicParameterlessCtor(owner) is { Rva: not 0 } ctor)
                ConstructSelected(ctor);
        }
        return changed;
    }
}
