using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Dn2Cpp;

/// <summary>Backend entry points that cannot be discovered from managed call sites.</summary>
internal sealed class ILDietRootPolicy
{
    internal readonly List<string> BaseTypes = new();
    internal bool PreservePublicAppTypes;
    internal readonly List<string> ExcludedAssemblies = new();
    internal readonly List<string> RewriteAssemblies = new();
    internal readonly List<(string Assembly, string Type)> TypeRoots = new();
    internal readonly List<(string Assembly, string Type)> FullTypeRoots = new();
    internal readonly List<(string Assembly, string Type, string Method)> MethodRoots = new();
    internal readonly List<(string Assembly, string BaseType)> ConditionalMembers = new();
    internal readonly List<(string NestedType, string Method)> ConditionalNestedMethods = new();
    internal readonly List<(string Assembly, string Type)> SuppressedSeedTypes = new();
    internal readonly List<(string Assembly, string Type)> RegistrationAttributes = new();
    internal readonly List<(string Assembly, string Type, string Method)> ConstructorRegistries = new();

    private sealed class TypeRow
    {
        internal (string Assembly, string Name) Identity;
        internal (string Assembly, string Name) Base;
        internal bool PublicApp;
    }

    internal IEnumerable<(string Assembly, string Type)> Resolve(IReadOnlyList<string> paths,
        IReadOnlyList<RuntimeDirectiveFile> directives, DietRequest request)
    {
        if (BaseTypes.Count == 0 && !PreservePublicAppTypes && directives.Count == 0)
            yield break;
        var rows = new List<TypeRow>();
        var types = new Dictionary<(string Assembly, string Name), TypeRow>();
        var forwarders = new Dictionary<(string Assembly, string Name), (string Assembly, string Name)>();
        for (int i = 0; i < paths.Count; i++)
        {
            using var pe = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(File.ReadAllBytes(paths[i])));
            var reader = pe.GetMetadataReader();
            string assembly = reader.GetString(reader.GetAssemblyDefinition().Name);
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                var row = new TypeRow
                {
                    Identity = RawTypeIdentity.FromType(reader, handle, assembly),
                    Base = RawTypeIdentity.FromType(reader, type.BaseType, assembly),
                    PublicApp = i == 0 && (type.Attributes & TypeAttributes.VisibilityMask)
                        is TypeAttributes.Public or TypeAttributes.NestedPublic,
                };
                rows.Add(row);
                types.TryAdd(row.Identity, row);
            }
            foreach (var handle in reader.ExportedTypes)
            {
                var target = RawTypeIdentity.FromExport(reader, handle, assembly);
                forwarders.TryAdd((assembly, target.Name), target);
            }
        }
        if (directives.Count != 0)
            SeedDirectiveDefinitions(directives, request, types, forwarders);
        if (BaseTypes.Count == 0 && !PreservePublicAppTypes)
            yield break;
        foreach (var row in rows)
        {
            if (ExcludedAssemblies.Contains(row.Identity.Assembly))
                continue;
            bool preserve = PreservePublicAppTypes && row.PublicApp;
            var visited = new HashSet<(string Assembly, string Name)>();
            var baseType = row.Base;
            while (!preserve && baseType.Name.Length != 0 && visited.Add(baseType))
            {
                preserve = BaseTypes.Contains(baseType.Name);
                if (forwarders.TryGetValue(baseType, out var forwarded))
                    baseType = forwarded;
                else
                    baseType = types.TryGetValue(baseType, out var parent) ? parent.Base : ("", "");
            }
            if (preserve)
                yield return (row.Identity.Assembly, row.Identity.Name);
        }
    }

    // This pass operates on TypeDefs and open MethodDefs. Keep the IL of
    // candidate overloads here. Native rooting matches closed signatures later.
    private static void SeedDirectiveDefinitions(IReadOnlyList<RuntimeDirectiveFile> files,
        DietRequest request, Dictionary<(string Assembly, string Name), TypeRow> types,
        Dictionary<(string Assembly, string Name), (string Assembly, string Name)> forwarders)
    {
        var assemblies = types.Keys.Select(k => k.Assembly).Distinct().ToDictionary(
            a => a, StringComparer.OrdinalIgnoreCase);
        var all = new HashSet<(string, string)>();
        var names = new HashSet<(string, string)>();
        var methods = new HashSet<(string, string, string)>();
        TypeRow? Lookup((string Assembly, string Name) key)
        {
            for (int i = 0; i <= assemblies.Count; i++)
            {
                if (assemblies.TryGetValue(key.Assembly, out var assembly))
                    key.Assembly = assembly;
                else if (key.Assembly is "System.Runtime" or "mscorlib" or "netstandard")
                    key.Assembly = "System.Private.CoreLib";
                if (types.TryGetValue(key, out var row))
                    return row;
                if (!forwarders.TryGetValue(key, out var next))
                {
                    int nested = key.Name.IndexOf('+');
                    if (nested < 0 || !forwarders.TryGetValue((key.Assembly, key.Name[..nested]), out next))
                        break;
                    next.Name += key.Name[nested..];
                }
                key = next;
            }
            return null;
        }

        foreach (var file in files)
        foreach (var assembly in file.Assemblies)
        {
            TypeRow Resolve(ReflectionTypeName type, bool owner = false)
            {
                var row = Lookup((type.AssemblySimpleName ?? assembly.Name, type.DefinitionName));
                if (row == null && !owner && type.AssemblySimpleName == null)
                    row = Lookup(("System.Private.CoreLib", type.DefinitionName));
                if (row == null)
                    throw new NotSupportedException($"{file.FileName}: rd.xml cannot resolve '{type.DefinitionName}' in '{type.AssemblySimpleName ?? assembly.Name}'.");
                if (names.Add(row.Identity))
                    request.TypeRoots.Add(row.Identity);
                foreach (var argument in type.GenericArguments)
                    Resolve(argument);
                return row;
            }

            foreach (var type in assembly.Types)
            {
                var row = Resolve(type.Name, owner: true);
                if (type.Dynamic)
                    for (TypeRow? level = row; level != null && all.Add(level.Identity); level = Lookup(level.Base))
                        request.Roots.Add(level.Identity);
                foreach (var method in type.Methods)
                {
                    var item = (row.Identity.Assembly, row.Identity.Name, method.Name);
                    if (methods.Add(item))
                        request.MethodRoots.Add(item);
                    foreach (var arg in method.Parameters.Concat(method.Arguments))
                        Resolve(arg);
                }
            }
        }
    }
}
