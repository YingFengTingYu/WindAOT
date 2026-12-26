using System.Text;
using System.Xml;
using System.Xml.Linq;

static Stream Xml(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text));
var level = XElement.Load(Xml("""<level i="24"><g><part id="left">one&amp;two</part><part id="right">c</part></g></level>"""));
Console.WriteLine((int)level.Attribute("i")!);
Console.WriteLine(level.Element("g")!.Value);
foreach (var element in level.Descendants("part"))
{
    Console.WriteLine((string?)element.Attribute("id"));
    Console.WriteLine(element.Parent!.Name.LocalName);
    Console.WriteLine(element.AncestorsAndSelf().Count());
}
var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 800 };
using var reader = XmlReader.Create(Xml("""<svg xmlns="urn:svg"><p id="p1"/><g><p><![CDATA[abc]]></p></g></svg>"""), settings);
var svg = XElement.Load(reader, LoadOptions.None);
Console.WriteLine(svg.Name == XName.Get("svg", "urn:svg"));
Console.WriteLine(svg.Descendants(svg.Name.Namespace + "p").Count());
Console.WriteLine(svg.Value);
foreach (var node in svg.DescendantsAndSelf()) Console.WriteLine(node.Name.LocalName);
try { XElement.Load(Xml("<test>")); }
catch (XmlException) { Console.WriteLine("rejected"); }
