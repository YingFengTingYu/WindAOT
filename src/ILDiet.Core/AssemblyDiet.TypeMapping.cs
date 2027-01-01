using Mono.Cecil;

namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    private sealed class MapState
    {
        internal readonly HashSet<string> ExportAssemblies = new(StringComparer.OrdinalIgnoreCase);
        internal readonly List<(MethodDefinition Method, TypeReference Source)> ConditionalExports = new();
        internal readonly Dictionary<AssemblyDefinition, CustomAttribute[]> Original = new();
        internal readonly HashSet<CustomAttribute> Pending = new();
        internal readonly HashSet<TypeDefinition> Targets = new();
        internal readonly Dictionary<TypeMappingGroup, List<CustomAttribute>> Rows = new();
        internal readonly HashSet<(TypeReference Group, bool External)> Requests = new();
        internal readonly HashSet<TypeReference> Necessary = new(TypeMappingCatalog.TypeIdentity);
        internal readonly HashSet<TypeReference> Metadata = new(TypeMappingCatalog.TypeIdentity);
        internal readonly HashSet<TypeReference> Constructed = new(TypeMappingCatalog.TypeIdentity);
        internal readonly HashSet<GenericParameter> UsedParameters = new();
        internal readonly HashSet<GenericParameter> MetadataParameters = new();
        internal readonly Dictionary<TypeDefinition, HashSet<TypeReference>> OpenUses = new();
        internal readonly Dictionary<TypeDefinition, HashSet<TypeReference>> OpenMetadata = new();
        internal readonly Dictionary<TypeDefinition, HashSet<TypeReference>> OpenAllocations = new();
        internal readonly Dictionary<IGenericParameterProvider, HashSet<IList<TypeReference>>> Bindings = new();
    }

    private MapState? _maps;
    private bool HasExplicitExportPolicy =>
        _request.TypeMapEntryAssembly is not null || _request.UnmanagedEntryPointAssemblies.Count != 0;

    private void InitializeTypeMappings()
    {
        var app = _assemblies[0].Assembly;
        // NativeAOT defaults to the executable assembly. Skip the graph and
        // catalog entirely for ordinary applications without assembly maps.
        bool implicitEntry = _request.TypeMapEntryAssembly is null && _request.UseEntryPointTypeMaps
            && app.MainModule.EntryPoint is not null && app.HasCustomAttributes
            && app.CustomAttributes.Any(TypeMappingCatalog.IsMapAttribute);
        if (!HasExplicitExportPolicy && !implicitEntry) return;
        var state = _maps = new MapState();
        state.ExportAssemblies.Add(_assemblies[0].Assembly.Name.Name);
        foreach (string name in _request.UnmanagedEntryPointAssemblies)
        {
            if (!_assemblies.Any(a => string.Equals(a.Assembly.Name.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new NotSupportedException("Unmanaged entry point assembly is not loaded: " + name);
            state.ExportAssemblies.Add(name);
        }
        if (_request.TypeMapEntryAssembly is null && !implicitEntry) return;

        using var catalog = TypeMappingCatalog.ReadCore(app, _resolver, _request.TypeMapEntryAssembly,
            (group, attribute) =>
            {
                if (!state.Rows.TryGetValue(group, out var rows)) state.Rows.Add(group, rows = new());
                rows.Add(attribute);
                if (attribute.ConstructorArguments.Count > 1
                    && attribute.ConstructorArguments[1].Value is TypeReference value
                    && value.Resolve() is { } target)
                    state.Targets.Add(target);
            });
        // Ordinary attribute analysis treats every Type argument as live. Keep
        // map rows out of that inventory and republish selected rows in order.
        foreach (var item in _assemblies)
        {
            var assembly = item.Assembly;
            if (!assembly.HasCustomAttributes || !assembly.CustomAttributes.Any(TypeMappingCatalog.IsMapAttribute))
                continue;
            if (item.Copy)
                throw new NotSupportedException("Type map provider requires rewriting: " + assembly.Name.Name);
            var original = assembly.CustomAttributes.ToArray();
            state.Original.Add(assembly, original);
            assembly.CustomAttributes.Clear();
            foreach (var attribute in original)
                if (TypeMappingCatalog.IsMapAttribute(attribute)) state.Pending.Add(attribute);
                else assembly.CustomAttributes.Add(attribute);
        }
    }

    private void FinishTypeMappings()
    {
        if (_maps is not { } state || _request.TypeMapEntryAssembly is null && state.Original.Count == 0) return;
        if (_fallback != "none")
            throw new NotSupportedException("Cannot publish filtered type maps under ILDiet fallback: " + _fallback);
        foreach (var (assembly, original) in state.Original)
        {
            if (_byModule[assembly.MainModule].Copy)
                throw new NotSupportedException("Type map provider requires rewriting: " + assembly.Name.Name);
            assembly.CustomAttributes.Clear();
            foreach (var attribute in original)
                if (!state.Pending.Contains(attribute)) assembly.CustomAttributes.Add(attribute);
        }
    }

    private bool IsUnmanagedEntryPointSeed(MethodDefinition method)
    {
        const string name = "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute";
        bool explicitPolicy = _maps is not null && HasExplicitExportPolicy;
        if (!method.HasCustomAttributes ||
            explicitPolicy && !_maps!.ExportAssemblies.Contains(method.Module.Assembly.Name.Name))
            return false;
        foreach (var attribute in method.CustomAttributes)
        {
            if (attribute.AttributeType.FullName != name) continue;
            bool named = false;
            TypeReference? source = null;
            foreach (var arg in attribute.Fields.Concat(attribute.Properties))
            {
                if (arg.Name == "EntryPoint" && arg.Argument.Value is string) named = true;
                if (arg.Name == "AssociatedSourceType") source = arg.Argument.Value as TypeReference;
            }
            // Unnamed callbacks are reached by ldftn, not exports.
            if (!named) return false;
            if (source is null || !explicitPolicy) return true;
            _maps!.ConditionalExports.Add((method, source));
        }
        return false;
    }

    private void NoteTypeMapRequest(MethodReference target)
    {
        if (_maps is null || target is not GenericInstanceMethod { GenericArguments.Count: 1, HasThis: false,
                HasParameters: false } method
            || method.DeclaringType.FullName != "System.Runtime.InteropServices.TypeMapping"
            || method.Name is not ("GetOrCreateExternalTypeMapping" or "GetOrCreateProxyTypeMapping")
            || Resolve(method.DeclaringType)?.Module.Assembly.Name.Name != "System.Private.CoreLib") return;
        _maps.Requests.Add((method.GenericArguments[0], method.Name == "GetOrCreateExternalTypeMapping"));
    }

    private void NoteNativeExportToken(TypeReference type)
    {
        if (_maps is not { ConditionalExports.Count: > 0 } state || _request.TargetOS != "windows"
            || _passiveAttributeMetadataDepth != 0 || _observingOriginalModel != 0) return;
        // NativeAOT MetadataEETypeNode upgrades these reflection-visible
        // types. An open definition's maximum level is its metadata symbol.
        if (type is ArrayType)
            NoteTypeMapAllocation(type);
        else if (type is not (PointerType or ByReferenceType or GenericParameter) && Resolve(type) is { } definition)
        {
            if (type is not TypeSpecification && definition.HasGenericParameters)
            {
                state.Constructed.Add(type);
                state.Necessary.Add(type);
            }
            else if (definition.IsValueType || IsDelegate(definition))
                NoteTypeMapAllocation(type);
        }
    }

    private void NoteTypeMapUse(TypeReference type, bool metadata = false)
    {
        if (_maps is not { } state || _passiveAttributeMetadataDepth != 0 || _observingOriginalModel != 0) return;
        metadata &= state.ConditionalExports.Count != 0 && _request.TargetOS == "windows";
        if (type is GenericParameter parameter)
        {
            bool changed = state.UsedParameters.Add(parameter);
            if (metadata) changed |= state.MetadataParameters.Add(parameter);
            if (changed && _parameters.TryGetValue(parameter, out var node))
                foreach (var bound in node.Bound) NoteTypeMapUse(bound, metadata);
            return;
        }
        if (type is ArrayType or PointerType or ByReferenceType)
            NoteTypeMapUse(((TypeSpecification)type).ElementType, metadata);
        RecordMapUse(type, state.Necessary, state.OpenUses);
        if (metadata) RecordMapUse(type, state.Metadata, state.OpenMetadata);
    }

    private bool RecordMapUse(TypeReference type, HashSet<TypeReference> closed,
        Dictionary<TypeDefinition, HashSet<TypeReference>> open)
    {
        if (IsClosedAttributeType(type)) return closed.Add(type);
        if (type is not (GenericInstanceType or ArrayType) || Resolve(type) is not { } definition) return false;
        if (!open.TryGetValue(definition, out var uses)) open.Add(definition, uses = new());
        return uses.Add(type);
    }

    private void NoteTypeMapAllocation(TypeReference type)
    {
        if (_maps is not { } state || _passiveAttributeMetadataDepth != 0 || _observingOriginalModel != 0) return;
        // A constructed EEType requires its constructed base chain, including
        // the exact instantiation of a generic base class.
        while (RecordMapUse(type, state.Constructed, state.OpenAllocations))
        {
            Spend();
            NoteTypeMapUse(type, metadata: true);
            if (type is ArrayType || Resolve(type)?.BaseType is not { } parent
                || CloseAttributeArgument(parent, type as GenericInstanceType) is not { } closed) break;
            type = closed;
        }
    }

    private bool MatchesMapCondition(TypeReference type, bool constructed, bool unwrap)
    {
        // RuntimeConstructableTypeDependencies: a reference array, MD array,
        // pointer or byref can be made from the element type alone. SZ arrays
        // of value types still require evidence of the array itself.
        bool metadata = false;
        while (unwrap && type is ArrayType or ByReferenceType or PointerType)
        {
            var element = ((TypeSpecification)type).ElementType;
            if (type is ArrayType { IsVector: true } && element is not (ArrayType or PointerType or FunctionPointerType)
                && Resolve(element)?.IsValueType == true) break;
            type = element;
            // Unwrapping lowers an export condition to MetadataTypeSymbol.
            // External map conditions still accept NecessaryTypeSymbol.
            metadata |= constructed && _request.TargetOS == "windows";
            constructed = false;
        }
        var state = _maps!;
        if ((constructed ? state.Constructed : metadata ? state.Metadata : state.Necessary).Contains(type)) return true;
        var open = constructed ? state.OpenAllocations : metadata ? state.OpenMetadata : state.OpenUses;
        return type is GenericInstanceType or ArrayType && Resolve(type) is { } owner
            && open.TryGetValue(owner, out var patterns)
            && patterns.Any(pattern => MatchesMapGroup(pattern, type, new()));
    }

    private bool ApplyTypeMappings()
    {
        if (_maps is not { } state) return false;
        bool changed = false;
        for (int i = state.ConditionalExports.Count - 1; i >= 0; i--)
        {
            var (method, source) = state.ConditionalExports[i];
            if (!MatchesMapCondition(source, constructed: true, unwrap: true)) continue;
            state.ConditionalExports.RemoveAt(i);
            MarkMethod(method);
            changed = true;
        }

        foreach (var (group, rows) in state.Rows)
        {
            bool external = false, proxy = false;
            foreach (var request in state.Requests)
            {
                if (!MatchesMapGroup(request.Group, group.Group, new())) continue;
                if (request.External) external = true;
                else proxy = true;
            }
            if (!external && !proxy) continue;
            if ((external ? group.ExternalError : null) is { } ex) throw ex;
            if ((proxy ? group.ProxyError : null) is { } px) throw px;
            foreach (var row in rows)
            {
                if (!state.Pending.Contains(row)) continue;
                Spend();
                TypeReference? value = null;
                var args = row.ConstructorArguments;
                if (args.Count > 1)
                {
                    if (args[0].Value is string)
                    {
                        if (!external || args.Count == 3 && !MatchesMapCondition((TypeReference)args[2].Value,
                                constructed: false, unwrap: true))
                            continue;
                    }
                    else if (!proxy || !MatchesMapCondition((TypeReference)args[0].Value,
                                 constructed: true, unwrap: false)) continue;
                    value = (TypeReference)args[1].Value;
                }
                state.Pending.Remove(row);
                changed = true;
                MarkSignatureType(row.AttributeType);
                if (ResolveMember(row.Constructor) is MethodDefinition ctor) Require(ctor, MethodState.Body);
                foreach (var arg in args)
                    if (arg.Value is TypeReference type) MarkSignatureType(type);
                if (value is null) continue;
                NoteTypeMapUse(value, metadata: true);
                // Application rows require a metadata identity. Only the
                // explicit SDK loader uses these targets for activation.
                if (_request.TypeMapEntryAssembly is null) continue;
                MarkType(value);
                if (Resolve(value) is { IsAbstract: false } owner)
                    foreach (var constructor in owner.Methods)
                        if (IsRuntimeInstanceCtor(constructor) && !constructor.HasParameters)
                            MarkMethod(constructor);
            }
        }
        return changed;
    }

    // Match only the finite set of declared groups. Replay against ordinary
    // call bindings at each closure boundary, including indirect generic calls.
    private bool MatchesMapGroup(TypeReference pattern, TypeReference group, HashSet<GenericParameter> path)
    {
        if (pattern is GenericParameter parameter)
        {
            if (!_parameters.TryGetValue(parameter, out var node) || !path.Add(parameter)) return false;
            bool match = node.Bound.Any(bound => MatchesMapGroup(bound, group, path));
            path.Remove(parameter);
            return match;
        }
        if (pattern is GenericInstanceType generic)
        {
            if (group is not GenericInstanceType actual || Resolve(pattern) != Resolve(group)
                || generic.GenericArguments.Count != actual.GenericArguments.Count) return false;
            return MatchesMapArguments(generic.GenericArguments, actual.GenericArguments, path);
        }
        if (pattern is ArrayType array)
            return group is ArrayType other && array.IsVector == other.IsVector && array.Rank == other.Rank
                && MatchesMapGroup(array.ElementType, other.ElementType, path);
        return !IsSymbolic(pattern) && group is not TypeSpecification && Resolve(pattern) == Resolve(group);
    }

    // Keep sibling parameters correlated through forwarded calls. Looking at
    // the union of each parameter's bindings independently turns (A,B) and
    // (B,A) into four instantiations, including (A,A) and (B,B).
    private bool MatchesMapArguments(IList<TypeReference> pattern, IList<TypeReference> actual,
        HashSet<GenericParameter> path)
    {
        for (int i = 0; i < pattern.Count; i++)
        {
            if (pattern[i] is GenericParameter parameter && pattern.Count > 1)
            {
                var positions = Enumerable.Range(0, pattern.Count)
                    .Where(j => pattern[j] is GenericParameter p && p.Owner == parameter.Owner).ToArray();
                if (positions.Length > 1)
                {
                    if (positions[0] != i) continue;
                    if (positions.All(j => pattern[j] == parameter))
                    {
                        if (!positions.All(j => TypeMappingCatalog.TypeIdentity.Equals(actual[j], actual[i])))
                            return false;
                    }
                    else if (_maps!.Bindings.TryGetValue(parameter.Owner, out var bindings))
                    {
                        if (!path.Add(parameter)) return false;
                        var expected = positions.Select(j => actual[j]).ToArray();
                        bool match = bindings.Any(args => MatchesMapArguments(
                            positions.Select(j => args[((GenericParameter)pattern[j]).Position]).ToArray(), expected, path));
                        path.Remove(parameter);
                        if (!match) return false;
                        continue;
                    }
                    else if (!positions.All(j => MatchesMapGroup(pattern[j], actual[j], path))) return false;
                }
            }
            if (!MatchesMapGroup(pattern[i], actual[i], path)) return false;
        }
        return true;
    }
}
