using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;

namespace WindAOT.Managed;

internal sealed class ReaderSettings
{
    public long MaxCharactersInDocument { get; set; }
    public DtdProcessing DtdProcessing { get; set; }
    public XmlResolver? XmlResolver { set { if (value != null) throw new NotSupportedException(); } }
}

internal sealed class XmlSource(Stream stream, ReaderSettings settings) : IDisposable
{
    private Stream? input = stream;
    public static XmlSource Create(Stream stream, ReaderSettings settings) => new(stream, settings);
    public void Dispose() => input = null;

    // Bound to the XmlLite adapter emitted for Windows targets.
    [MethodImpl(MethodImplOptions.InternalCall)]
    private static extern string[] Tokenize(byte[] xml, long limit, int dtd, bool preserve);

    internal Element Load(LoadOptions options)
    {
        ObjectDisposedException.ThrowIf(input == null, this);
        using var buffer = new MemoryStream();
        input!.CopyTo(buffer);
        string[] events = Tokenize(buffer.ToArray(), settings.MaxCharactersInDocument, (int)settings.DtdProcessing,
            (options & LoadOptions.PreserveWhitespace) != 0);
        Element? root = null, current = null;
        for (int i = 0; i < events.Length; i += 4)
        {
            string name = events[i + 1], ns = events[i + 2], value = events[i + 3];
            switch (events[i][0])
            {
                case 'E':
                    var element = new Element(ElementName.Get(name, ns));
                    if (current == null) root = element;
                    else current.Append(element);
                    current = element;
                    break;
                case 'A':
                    current!.AddAttribute(new ElementAttribute(ElementName.Get(name, ns), value) { Parent = current });
                    break;
                case 'T': current!.Append(new ElementText(value)); break;
                case 'C': current?.Append(new ElementComment(value)); break;
                case 'X': current = current?.Parent; break;
            }
        }
        return root ?? throw new XmlException("Missing root element.");
    }
}

internal sealed class ElementNamespace(string name)
{
    public string NamespaceName { get; } = name;
    public static ElementNamespace None { get; } = new("");
    public static ElementName operator +(ElementNamespace ns, string name) => new(ns, name);
    public static bool operator ==(ElementNamespace? a, ElementNamespace? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.NamespaceName == b.NamespaceName);
    public static bool operator !=(ElementNamespace? a, ElementNamespace? b) => !(a == b);
    public override bool Equals(object? other) => other is ElementNamespace ns && ns == this;
    public override int GetHashCode() => NamespaceName.GetHashCode();
}
internal sealed class ElementName(ElementNamespace ns, string name)
{
    public ElementNamespace Namespace { get; } = ns;
    public string LocalName { get; } = name;
    public static ElementName Get(string name, string ns) => new(ns.Length == 0 ? ElementNamespace.None : new(ns), name);
    public static implicit operator ElementName(string value)
    {
        if (value.Length > 0 && value[0] == '{')
        {
            int end = value.LastIndexOf('}');
            if (end <= 0) throw new ArgumentException();
            return Get(value.Substring(end+1), value.Substring(1, end-1));
        }
        return Get(value, "");
    }
    public static bool operator ==(ElementName? a, ElementName? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.LocalName == b.LocalName && a.Namespace == b.Namespace);
    public static bool operator !=(ElementName? a, ElementName? b) => !(a == b);
    public override bool Equals(object? other) => other is ElementName n && this == n;
    public override int GetHashCode() => LocalName.GetHashCode();
}
internal abstract class ElementObject
{
    public Element? Parent { get; internal set; }
}
internal sealed class ElementAttribute(ElementName name, string value) : ElementObject
{
    public ElementName Name { get; } = name;
    public ElementAttribute(ElementName name, object value) : this(name, value.ToString()!) { }
    public string Value { get; } = value;
    public bool IsNamespaceDeclaration => Name.Namespace.NamespaceName == "http://www.w3.org/2000/xmlns/" ||
        (Name.Namespace == ElementNamespace.None && Name.LocalName == "xmlns");
    public static explicit operator string?(ElementAttribute? attr) => attr?.Value;
    public static explicit operator int(ElementAttribute attr) => int.Parse(attr.Value, System.Globalization.CultureInfo.InvariantCulture);
}
internal abstract class ElementNode : ElementObject
{
    public string ToString(SaveOptions options)
    {
        var builder = new System.Text.StringBuilder();
        if (this is Element element) element.Serialize(builder);
        else if (this is ElementText txt) builder.Append(Escape(txt.Value, false));
        return builder.ToString();
    }
    protected static string Escape(string text, bool attribute)
    {
        string value = text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        return attribute ? value.Replace("\"", "&quot;").Replace("\r","&#xD;").Replace("\n","&#xA;").Replace("\t","&#x9;") : value;
    }
    public IEnumerable<Element> Ancestors()
    {
        for (var item = Parent; item != null; item = item.Parent) yield return item;
    }
}
internal sealed class ElementText(string text) : ElementNode { public string Value { get; } = text; }
internal sealed class ElementComment(string text) : ElementNode { public string Value { get; } = text; }

internal class ElementContainer : ElementNode
{
    private readonly List<ElementNode> children = new();
    internal void Append(ElementNode node)
    {
        node.Parent = (Element)this;
        children.Add(node);
    }
    public IEnumerable<ElementNode> Nodes() => children;
    public IEnumerable<Element> Elements()
    {
        foreach (var node in children) if (node is Element element) yield return element;
    }
    public Element? Element(ElementName name)
    {
        foreach (var e in Elements()) if (e.Name == name) return e;
        return null;
    }
    public IEnumerable<Element> Descendants(ElementName? name)
    {
        foreach (var child in Elements())
        {
            if (name == null || child.Name == name) yield return child;
            foreach (var nested in child.Descendants(name)) yield return nested;
        }
    }
}
internal sealed class Element(ElementName name) : ElementContainer
{
    private readonly List<ElementAttribute> attributes = new();
    public Element(ElementName name, object? content) : this(name) => AddContent(content);
    public Element(ElementName name, params object?[] content) : this(name)
    {
        foreach (var item in content) AddContent(item);
    }
    private void AddContent(object? content)
    {
        if (content is ElementAttribute attribute) { attribute.Parent = this; AddAttribute(attribute); }
        else if (content is ElementNode node) Append(node);
        else if (content != null) Append(new ElementText(content.ToString()!));
    }
    internal void Serialize(System.Text.StringBuilder builder)
    {
        builder.Append("<").Append(Name.LocalName);
        foreach (var attr in attributes)
            builder.Append(" ").Append(attr.Name.LocalName).Append("=\"").Append(Escape(attr.Value, true)).Append("\"");
        bool empty = true;
        foreach (var node in Nodes())
        {
            if (empty) { builder.Append(">"); empty = false; }
            if (node is Element e) e.Serialize(builder);
            else if (node is ElementText text) builder.Append(Escape(text.Value, false));
            else if (node is ElementComment comment) builder.Append("<!--").Append(comment.Value).Append("-->");
        }
        if (empty) builder.Append(" />");
        else builder.Append("</").Append(Name.LocalName).Append(">");
    }
    public ElementName Name { get; } = name;
    public static Element Load(Stream stream)
    {
        using var reader = new XmlSource(stream, new ReaderSettings());
        return reader.Load(LoadOptions.None);
    }
    public static Element Load(XmlSource source, LoadOptions options) => source.Load(options);
    internal void AddAttribute(ElementAttribute attribute) => attributes.Add(attribute);
    public ElementAttribute? Attribute(ElementName name)
    {
        foreach (var attr in attributes) if (attr.Name == name) return attr;
        return null;
    }
    public IEnumerable<ElementAttribute> Attributes() => attributes;
    public string Value
    {
        get
        {
            var text = new System.Text.StringBuilder();
            foreach (var node in Nodes())
            {
                if (node is ElementText part) text.Append(part.Value);
                if (node is Element child) text.Append(child.Value);
            }
            return text.ToString();
        }
    }
    public IEnumerable<Element> AncestorsAndSelf()
    {
        for (Element? item = this; item != null; item = item.Parent) yield return item;
    }
    public IEnumerable<Element> DescendantsAndSelf()
    {
        yield return this;
        foreach (var item in Descendants(null)) yield return item;
    }
}
