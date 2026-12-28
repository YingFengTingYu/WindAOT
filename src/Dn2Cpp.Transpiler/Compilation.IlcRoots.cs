using System.Reflection.Metadata;
using System.Text;
using System.Text.Json;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal readonly record struct IlcBackendDemand(string Assembly, Guid Mvid, int Token, string Role,
    string Owner, string Arguments, string Reason, bool Frontier)
{
    internal static string DeclaringTypeName(MetadataReader reader, EntityHandle member)
    {
        var owner = member.Kind switch
        {
            HandleKind.TypeDefinition => (TypeDefinitionHandle)member,
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)member).GetDeclaringType(),
            HandleKind.FieldDefinition => reader.GetFieldDefinition((FieldDefinitionHandle)member).GetDeclaringType(),
            _ => throw new InvalidDataException("Unknown backend root kind.")
        };
        return RawSignatureProvider.TypeDefinitionName(reader, owner);
    }
}

internal sealed partial class Compilation
{
    // The scan describes the original ECMA images. Never transfer an RID
    // between NativeAOT's CoreLib and the conversion framework's CoreLib.
    private readonly IlcScanGraph? _ilcGraph;
    private readonly List<IlcBackendDemand>? _ilcDemands;
    private readonly Dictionary<Module, Guid> _ilcModules = new();
    private readonly Dictionary<(Module, int), List<IlcScanGraph.Node>> _ilcMethods = new();
    private readonly Dictionary<MethodInfo, int> _ilcConcrete = new();
    private readonly Dictionary<MethodInfo, (string Origin, MethodInfo? Importer)> _ilcAdmissions = new();
    private readonly Dictionary<string, int> _ilcDecisions = new(StringComparer.Ordinal);
    private readonly HashSet<(Module, int)> _ilcMetadata = new();
    private readonly HashSet<MethodInfo> _ilcInvoke = new();

    private bool UsesIlc(Module module) => _ilcGraph != null && _ilcModules.ContainsKey(module);

    private void BindIlcModules()
    {
        if (_ilcGraph is null) return;
        foreach (var module in Modules)
        {
            Guid mvid = module.Reader.GetGuid(module.Reader.GetModuleDefinition().Mvid);
            if (_ilcGraph.IsVerifiedApplication(mvid))
            {
                if (module.IsILDietRewritten)
                    throw new InvalidDataException("ILC requires original, untrimmed inputs.");
                _ilcModules.Add(module, mvid);
            }
        }
        if (!UsesIlc(AppModule) || _ilcModules.Values.Distinct().Count() != _ilcGraph.ApplicationMvids.Count())
            throw new InvalidDataException("The backend did not load all ILC application modules.");
    }

    private static bool IlcExecutable(IlcScanGraph.Node node) => node.Role is "body" or "gvm-implementation"
        || node.Role == "shadow" && node.HasFlag("concrete");

    // Import the marked nodes, never the final native symbol list. A constructed
    // EEType may only describe typeof(T). Allocation still requires a specific
    // newobj, boxing, activation, or an explicit C++ runtime edge.
    private void SeedIlcGraph()
    {
        if (_ilcGraph is null) return;
        void Count(string decision) => _ilcDecisions[decision] = _ilcDecisions.GetValueOrDefault(decision) + 1;
        foreach (var (module, mvid) in _ilcModules)
        {
            foreach (var node in _ilcGraph.ForAssembly(mvid))
            {
                if (node.Role is "reflectable-method" or "method-metadata" or "method-handle"
                    or "field-metadata" or "reflectable-field" or "property-metadata" or "event-metadata"
                    or "attribute-metadata" or "parameter-metadata" or "reflectable-type" or "type-metadata")
                    _ilcMetadata.Add((module, node.Token));
                if (node.Token >> 24 == 6 && IlcExecutable(node))
                {
                    var key = (module, node.Token);
                    if (!_ilcMethods.TryGetValue(key, out var candidates))
                        _ilcMethods.Add(key, candidates = new List<IlcScanGraph.Node>());
                    candidates.Add(node);
                }
            }
        }
        var executed = new HashSet<MethodInfo>();
        foreach (var (module, mvid) in _ilcModules)
        {
            var reader = module.Reader;
            foreach (var node in _ilcGraph.ForAssembly(mvid))
            {
                var handle = SRME.EntityHandle(node.Token);
                switch (handle.Kind)
                {
                    case HandleKind.MethodDefinition:
                    {
                        bool invoke = node.Role is "reflectable-method" or "method-handle";
                        bool metadata = node.Role == "method-metadata" && !node.HasFlag("minimal");
                        if (!IlcExecutable(node) && !invoke && !metadata)
                            continue;
                        if (!TryResolveIlcMethod(module, (MethodDefinitionHandle)handle, node.Owner, node.Arguments,
                            out var method, out var reason))
                        {
                            // __Canon is a constraint on real C++ instantiations,
                            // never a candidate for an object or method identity.
                            Count(node.Role + "." + reason);
                            continue;
                        }
                        Count(node.Role + ".exact");
                        if (metadata || invoke)
                        {
                            var owner = method.DeclaringClass;
                            NoteReflectionMetadataOwner(owner);
                            NoteTypeIdentityClosure(TypeDesc.MakeClass(owner));
                            ListReflectionRow(method);
                            foreach (var argument in method.Context.MethodArgs)
                                NoteTypeIdentityClosure(argument);
                        }
                        if (invoke && _ilcInvoke.Add(method))
                        {
                            _reflectionNamedSelections.Add(method);
                            ReachHandleTarget(method);
                        }
                        if (IlcExecutable(node) && executed.Add(method))
                        {
                            _ilcConcrete[method] = node.Id;
                            if (method.Rva != 0 && !method.IsAbstract)
                                Reach(method, origin: "ILC");
                        }
                        break;
                    }
                    case HandleKind.TypeDefinition:
                    {
                        if (node.Role is not ("constructed" or "reflectable-type" or "type-metadata" or "type-dictionary"
                            or "generic-statics" or "thread-statics" or "gc-statics" or "non-gc-statics"))
                            continue;
                        if (!TryResolveIlcOwner(module, (TypeDefinitionHandle)handle, node.Owner, out var type, out var reason))
                        {
                            Count(node.Role + "." + reason);
                            continue;
                        }
                        Count(node.Role + ".exact");
                        NoteTypeIdentityClosure(TypeDesc.MakeClass(type), keepSeed: false);
                        if (node.Role is "type-metadata" or "reflectable-type")
                            NoteReflectionMetadataOwner(type, identityOnly: true);
                        break;
                    }
                    case HandleKind.FieldDefinition when node.Role is "field-metadata" or "reflectable-field":
                    {
                        var owner = reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType();
                        if (!TryResolveIlcOwner(module, owner, node.Owner, out var type, out var reason))
                        {
                            Count(node.Role + "." + reason);
                            continue;
                        }
                        Count(node.Role + ".exact");
                        NoteReflectionMetadataOwner(type);
                        NoteTypeIdentityClosure(TypeDesc.MakeClass(type), keepSeed: false);
                        var field = EnsureShape(type).Fields.FirstOrDefault(f => f.Handle == (FieldDefinitionHandle)handle);
                        if (field is not null && node.Role == "reflectable-field")
                            ReachReflectedField(field, reads: true);
                        break;
                    }
                    case HandleKind.CustomAttribute when node.Role == "attribute-metadata":
                    {
                        var attribute = (CustomAttributeHandle)handle;
                        _filteredFrameworkRows.Add((module, attribute));
                        if (DecodeCustomAttribute(module, attribute, AttributeRows.All) is { } decoded)
                        {
                            NoteBoundAttributeFilter(new AttributeFilter(decoded.AttrClass));
                            ConstructAttributeRow(decoded);
                            Count("attribute-metadata.exact");
                        }
                        break;
                    }
                }
            }
        }
    }

    internal bool IlcKeepsMember(MethodInfo method)
    {
        // Runtime-only callable wrappers and a bound delegate's original
        // declaration are explicit obligations of the portable backend.
        return !UsesIlc(method.Module) || method.IsSynthetic || method.Handle.IsNil
            || _ilcMetadata.Contains((method.Module, SRME.GetToken(method.Handle)))
            || KeepsDelegateTargetRow(method) || _methodHandleRows.Contains(method)
            || method.DeclaringClass.IsDelegate && method.Name == "Invoke" && NeedsDelegateInvokeRows;
    }

    private void NoteIlcAdmission(MethodInfo method, string origin)
    {
        if (!UsesIlc(method.Module) || method.Handle.IsNil || method.IsSynthetic || method.Rva == 0
            || IsCanonicalMethod(method) || ContainsGenericVar(method.DeclaringClass)) return;
        _ilcAdmissions.TryAdd(method, (origin, _dependencyGraph.ActiveImporter));
    }

    private int IlcAuthorization(MethodInfo method)
    {
        if (_ilcConcrete.TryGetValue(method, out int id)) return id;
        if (_ilcMethods.TryGetValue((method.Module, SRME.GetToken(method.Handle)), out var nodes))
            foreach (var node in nodes)
                if (IlcMethodMatches(method, node.Owner, node.Arguments)) return node.Id;
        return -1;
    }

    internal void WriteIlcReport(string directory, bool details)
    {
        if (_ilcGraph is not { } graph) return;
        Directory.CreateDirectory(directory);
        using var log = details ? new StreamWriter(Path.Combine(directory, "ilc-methods.tsv"), false,
            new UTF8Encoding(false)) : null;
        log?.WriteLine("module\tmvid\ttoken\tmethod\towner\trole\tnode\torigin\timporter");
        int exact = 0, shared = 0, extra = 0;
        var missing = new HashSet<MethodInfo>();
        foreach (var (method, source) in _ilcAdmissions)
        {
            int id = IlcAuthorization(method);
            string role;
            if (id < 0) { extra++; missing.Add(method); role = "backend"; }
            else if (_ilcConcrete.ContainsKey(method)) { exact++; role = "exact"; }
            else { shared++; role = "canonical"; }
            log?.WriteLine($"{method.Module.Index}\t{_ilcModules[method.Module]:D}\t{SRME.GetToken(method.Handle):x8}"
                + $"\t{method.CppName}\t{method.DeclaringClass.CppName}\t{role}\t{id}\t{source.Origin}\t{source.Importer?.CppName}");
        }
        if (extra > 0)
        {
            if (_ilcDemands is null)
                throw new InvalidDataException($"The ILC graph is missing {extra} backend dependencies.");
            // Submit the frontier rather than re-rooting every descendant.
            // The official scanner can discover dependencies on its own, and
            // any further backend requirements are checked in the next round.
            var names = new ClosureNames();
            foreach (var method in missing)
            {
                var (origin, importer) = _ilcAdmissions[method];
                bool reflection = origin is nameof(InvokeTarget) or nameof(ConstructSelected);
                string owner = names.Owner(method.DeclaringClass, false);
                string args = names.Arguments(method.Context.MethodArgs, false);
                _ilcDemands.Add(new IlcBackendDemand(method.Module.AssemblyName, _ilcModules[method.Module],
                    SRME.GetToken(method.Handle), reflection ? "reflectable-method" : "body", owner, args,
                    "Cpp." + origin, importer is null || !missing.Contains(importer)));
            }
        }
        var summary = new
        {
            schema = 1, frontend = "ilc", runtime = IlcScanGraph.RuntimeRevision,
            graph.TargetOS, graph.TargetArchitecture, graph.Tracking, graph.InProcess, graph.NodeCount,
            edgeCount = graph.Tracking == "marked" ? null : (long?)graph.EdgeCount,
            rootCount = graph.Tracking == "marked" ? null : (int?)graph.RootCount,
            graph.IndexedCount, graph.BackendRootsSha256, graph.Features,
            applicationModules = _ilcModules.Count, originalTokens = true, ilDiet = false,
            exact, canonical = shared, backend = extra, reflectionMethods = _ilcInvoke.Count,
            decisions = _ilcDecisions.OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary()
        };
        File.WriteAllText(Path.Combine(directory, "ilc.json"), JsonSerializer.Serialize(summary,
            new JsonSerializerOptions { WriteIndented = true }) + "\n");
        Console.WriteLine($"ILC: {exact} exact, {shared} canonical and {extra} backend application imports.");
    }
}
