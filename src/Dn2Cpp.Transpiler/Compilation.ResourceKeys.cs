using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal bool UseSystemResourceKeys { get; }

    private readonly Dictionary<Module, HashSet<string>> _resourceOmissions = new();

    // The target pack carries the exact resource names. Never guess by suffix or
    // suppress application assets. Only consume the boolean SR substitutions and
    // named removals for this switch from the owning framework module.
    private void RegisterResourceKeys(Module module)
    {
        if (!UseSystemResourceKeys || !module.IsTargetFramework)
            return;
        var reader = module.Reader;
        var stubs = new HashSet<string>(StringComparer.Ordinal);
        var removals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var resource in ResourceStrings.Locate(module.PE, reader))
        {
            if (resource.Name.StartsWith("ILLink.", StringComparison.Ordinal)
                && resource.Name.EndsWith(".xml", StringComparison.Ordinal))
                removals.Add(resource.Name);
            if (resource.Name != "ILLink.Substitutions.xml")
                continue;
            string origin = module.AssemblyName + ":" + resource.Name;
            var data = resource.Reader;
            using var input = new StreamReader(new MemoryStream(data.ReadBytes(resource.Length)));
            var xml = LinkXml.Parse(origin, input, maxDepth: 32);
            if (xml.Name != "linker")
                throw new NotSupportedException($"Invalid linker substitutions in {origin}.");
            foreach (var assembly in xml.Children)
            {
                if (assembly.Name != "assembly" || assembly.Attr("fullname") != module.AssemblyName
                    || assembly.Attr("feature") != FeatureGuardMetadata.ResourceKeysSwitch
                    || assembly.Attr("featurevalue") != "true")
                    continue;
                foreach (var child in assembly.Children)
                {
                    if (child.Name == "resource" && child.Attr("action") == "remove"
                        && child.Attr("name") is { Length: > 0 } name && child.Attr("feature") == null)
                        removals.Add(name);
                    if (child.Name != "type" || child.Attr("fullname") != "System.SR" || child.Attr("feature") != null)
                        continue;
                    foreach (var method in child.Children)
                        if (method.Name == "method" && method.Attr("body") == "stub" && method.Attr("value") == "true"
                            && method.Attr("feature") == null && method.Attr("signature") is { } signature)
                            stubs.Add(signature);
                }
            }
        }
        if (removals.Count != 0)
            _resourceOmissions.Add(module, removals);
        if (stubs.Count == 0)
            return;
        foreach (var owner in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(owner);
            if (!reader.StringComparer.Equals(type.Name, "SR") || !reader.StringComparer.Equals(type.Namespace, "System")
                || !type.GetDeclaringType().IsNil || type.GetGenericParameters().Count != 0)
                continue;
            foreach (var handle in type.GetMethods())
            {
                var method = reader.GetMethodDefinition(handle);
                string name = reader.GetString(method.Name);
                if (name is not ("UsingResourceKeys" or "GetUsingResourceKeysSwitchValue")
                    || !stubs.Contains("System.Boolean " + name + "()")
                    || (method.Attributes & (MethodAttributes.Static | MethodAttributes.PinvokeImpl)) != MethodAttributes.Static
                    || method.RelativeVirtualAddress == 0 || !FeatureGuardMetadata.IsStaticBooleanSignature(reader, method.Signature))
                    continue;
                module.FeatureGuardValues[handle] = true;
                module.FeatureGuardGetters[(owner, name)] = handle;
                _featureGuardGetterNames.Add(name);
            }
            break;
        }
    }

    internal bool OmitsResource(Module module, string name) =>
        _resourceOmissions.TryGetValue(module, out var names) && names.Contains(name);
}
