using System.Reflection;
using System.Security.Cryptography;

namespace Dn2Cpp;

/// <summary>A snapshot of the supported NativeAOT runtime directives. The IL and
/// native passes consume the same parsed bytes, even if the file later changes.</summary>
public sealed class RuntimeDirectiveFile
{
    internal sealed record MethodRoot(string Name, ReflectionTypeName[] Arguments, ReflectionTypeName[] Parameters);
    internal sealed record TypeRoot(string Text, ReflectionTypeName Name, bool Dynamic, MethodRoot[] Methods);
    internal sealed record AssemblyRoot(string Name, bool Dynamic, TypeRoot[] Types);
    internal IReadOnlyList<AssemblyRoot> Assemblies { get; }
    public string FileName { get; }
    public string Sha256 { get; }
    public int AssemblyCount => Assemblies.Count;
    public int TypeCount => Assemblies.Sum(a => a.Types.Length);
    public int MethodCount => Assemblies.Sum(a => a.Types.Sum(t => t.Methods.Length));

    public RuntimeDirectiveFile(string path)
    {
        FileName = Path.GetFileName(path);
        var bytes = File.ReadAllBytes(path);
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var reader = new StreamReader(new MemoryStream(bytes));
        var root = LinkXml.Parse(path, reader, maxDepth: 16);
        if (root.Name != "Directives" || root.Children.Count != 1
            || root.Children[0].Name is not ("Application" or "Library"))
            throw Error("expected Directives with one Application or Library child");
        var container = root.Children[0];
        Attributes(root, "xmlns");
        Attributes(container);
        Assemblies = container.Children.Select(Assembly).ToArray();

        NotSupportedException Error(string detail) => new($"{path}: rd.xml {detail}.");

        void Attributes(LinkNode element, params string[] permitted)
        {
            foreach (string key in element.Attributes.Keys)
                if (!permitted.Contains(key))
                    throw Error($"unsupported {element.Name} attribute '{key}'");
        }

        string Name(LinkNode element) => element.Attr("Name") is { } text && !string.IsNullOrWhiteSpace(text)
            ? text : throw Error($"{element.Name} requires a Name");

        bool Dynamic(LinkNode element) => element.Attr("Dynamic") switch
        {
            null => false,
            "Required All" => true,
            var degree => throw Error($"unsupported Dynamic='{degree}' on {element.Name} '{Name(element)}'")
        };

        ReflectionTypeName ParseType(string text) => ReflectionTypeName.Parse(text)
            ?? throw Error($"invalid CLR type name '{text}'");

        AssemblyRoot Assembly(LinkNode element)
        {
            if (element.Name != "Assembly") throw Error($"unexpected directive '{element.Name}'");
            Attributes(element, "Name", "Dynamic");
            var identity = new AssemblyName(Name(element));
            if (string.IsNullOrEmpty(identity.Name))
                throw Error("empty assembly identity");
            return new AssemblyRoot(identity.Name, Dynamic(element), element.Children.Select(Type).ToArray());
        }

        TypeRoot Type(LinkNode element)
        {
            if (element.Name != "Type") throw Error($"unsupported Assembly directive '{element.Name}'");
            Attributes(element, "Name", "Dynamic", "Browse");
            // The upstream RdXmlRootProvider resolves Browse-only types but does not
            // process Browse as Dynamic. It grants no callable member roots.
            if (element.Attr("Browse") is { } browse and not "All")
                throw Error($"unsupported Browse='{browse}'");
            string text = Name(element);
            return new TypeRoot(text, ParseType(text), Dynamic(element), element.Children.Select(Method).ToArray());
        }

        MethodRoot Method(LinkNode element)
        {
            if (element.Name != "Method") throw Error($"unsupported Type directive '{element.Name}'");
            Attributes(element, "Name", "Dynamic");
            _ = Dynamic(element);
            var arguments = new List<ReflectionTypeName>();
            var parameters = new List<ReflectionTypeName>();
            foreach (var child in element.Children)
            {
                Attributes(child, "Name");
                if (child.Children.Count != 0 || child.Name is not ("GenericArgument" or "Parameter"))
                    throw Error($"unsupported Method directive '{child.Name}'");
                (child.Name == "GenericArgument" ? arguments : parameters).Add(ParseType(Name(child)));
            }
            return new MethodRoot(Name(element), arguments.ToArray(), parameters.ToArray());
        }
    }
}
