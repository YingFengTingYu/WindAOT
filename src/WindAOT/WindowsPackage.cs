using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Dn2Cpp;

namespace WindAOT;

// Metadata for one AppContainer executable. An SDK is a build input, never
// a source of managed framework assemblies.
internal sealed class WindowsPackage
{
    private readonly WindowsTarget target;
    private readonly bool internetClient;
    private readonly string name, publisher, version;
    private readonly Guid? product;
    internal WindowsBindings Bindings { get; }
    private const string Microsoft = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    internal UwpInput? Source { get; }
    private string Entry => Source?.Entry ?? "WindAOT.App";
    private (string Name, string Minimum) Crt => target.Model switch
    {
        "uwp" => ("Microsoft.VCLibs.140.00", "14.0.33519.0"),
        "phone81" => ("Microsoft.VCLibs.120.00.Phone", "12.0.30113.0"),
        "store" when target.Sdk == "8.1" => ("Microsoft.VCLibs.120.00", "12.0.21005.1"),
        "store" => ("Microsoft.VCLibs.110.00", "11.0.51106.1"),
        _ => throw new InvalidOperationException("The Phone 8.0 CRT is supplied by the phone platform.")
    };
    private string ManifestMinimum => target.Model switch
    {
        "uwp" => target.Minimum!,
        "phone81" => "6.3.1",
        "phone80" => "8.0",
        _ => target.Sdk == "8.0" ? "6.2.1" : "6.3.0"
    };

    internal static string? InstalledSdk(string arch)
    {
        if (!OperatingSystem.IsWindows()) return null;
        string kits = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Windows Kits", "10");
        if (!Directory.Exists(Path.Combine(kits, "Lib"))) return null;
        string cpu = arch == "arm32" ? "arm" : arch;
        return Directory.EnumerateDirectories(Path.Combine(kits, "Lib"), "10.0.*")
            .Where(dir => File.Exists(Path.Combine(dir, "um", cpu, "WindowsApp.lib")) &&
                File.Exists(Path.Combine(dir, "ucrt", cpu, "ucrt.lib")))
            .Select(Path.GetFileName).Where(s => Version.TryParse(s, out _))
            .OrderByDescending(s => Version.Parse(s!)).FirstOrDefault();
    }

    internal WindowsPackage(WindowsTarget deployment, string input, string? identity, string? subject,
        string? packageVersion, string? productId, string? winmd, UwpInput? source = null, bool internetClient = false)
    {
        target = deployment;
        this.internetClient = internetClient;
        Source = source;
        Bindings = new WindowsBindings(winmd);
        name = identity ?? ("WindAOT." + Project.ApplicationName(input).Replace('_', '-'));
        publisher = subject ?? "CN=WindAOT Development";
        version = packageVersion ?? "1.0.0.0";
        if (name.Length is < 3 or > 50 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')))
            throw new ArgumentException("Use --windows-package with 3 to 50 ASCII letters, digits, dots or hyphens.");
        if (!publisher.StartsWith("CN=", StringComparison.Ordinal) || publisher.Length is < 4 or > 8192 ||
            publisher.Any(char.IsControl))
            throw new ArgumentException("Use --windows-publisher with the signing certificate subject, e.g. CN=Example.");
        if (!Version.TryParse(version, out var v) || v.ToString() != version ||
            (v.Major == 0 && source == null) ||
            v is { Major: > 65535 } or { Minor: > 65535 } or { Build: > 65535 } or { Revision: < 0 or > 65535 })
            throw new ArgumentException("Use a four-part --windows-version with 16-bit fields and nonzero major version.");
        if (target.Device != null || target.DeviceFamily == "Windows.Universal")
        {
            if (productId == null) product = StableId(publisher + "\n" + name);
            else if (Guid.TryParseExact(productId, "D", out var id) && id != Guid.Empty) product = id;
            else throw new ArgumentException("Use a non-empty --windows-product-id GUID without braces.");
        }
        else if (productId != null)
            throw new ArgumentException("--windows-product-id requires a phone or Universal target.");
    }

    private static Guid StableId(string value) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));

    internal void Describe(Utf8JsonWriter json)
    {
        json.WriteStartObject("windowsPackage");
        json.WriteString("name", name);
        json.WriteString("publisher", publisher);
        json.WriteString("version", version);
        json.WriteString("minimum", ManifestMinimum);
        if (internetClient) json.WriteBoolean("internetClient", true);
        if (product.HasValue) json.WriteString("productId", product.Value);
        if (target.Package == "appx")
        {
            json.WriteString("entryPoint", Entry);
            json.WriteString("crt", Crt.Name);
            json.WriteString("crtMinimum", Crt.Minimum);
        }
        else json.WriteString("runtimeType", "Modern Native");
        Bindings.Describe(json);
        Source?.Describe(json);
        json.WriteEndObject();
    }

    internal void Write(string folder, string app, string architecture)
    {
        Bindings.Emit(Path.Combine(folder, "WindowsBindings.cpp"));
        bool xap = target.Package == "xap";
        var doc = xap ? Xap(app) : Appx(app, architecture == "arm32" ? "arm" : architecture);
        string path = Path.Combine(folder, xap ? "WMAppManifest.xml" : "AppxManifest.xml");
        using var writer = XmlWriter.Create(path, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) });
        doc.Save(writer);
    }

    private XElement Appx(string app, string arch)
    {
        if (Source != null) return ProjectManifest(Source, app, arch);
        bool uwp = target.Model == "uwp", phone = target.Model == "phone81";
        XNamespace m = uwp ? "http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                           : "http://schemas.microsoft.com/appx/2010/manifest";
        XNamespace visual = uwp ? "http://schemas.microsoft.com/appx/manifest/uap/windows10" :
            phone ? "http://schemas.microsoft.com/appx/2014/manifest" : m;
        XNamespace mp = "http://schemas.microsoft.com/appx/2014/phone/manifest";
        var dependencies = new XElement(m + "Dependencies",
            uwp ? new XElement(m + "TargetDeviceFamily", new XAttribute("Name", target.DeviceFamily!),
                new XAttribute("MinVersion", ManifestMinimum), new XAttribute("MaxVersionTested", target.Sdk!)) : null,
            new XElement(m + "PackageDependency", new XAttribute("Name", Crt.Name),
                new XAttribute("MinVersion", Crt.Minimum), new XAttribute("Publisher", Microsoft)));
        var elements = new XElement(visual + "VisualElements",
            new XAttribute("DisplayName", app), new XAttribute("Description", app),
            new XAttribute("BackgroundColor", "#132738"),
            new XAttribute(visual == m ? "Logo" : "Square150x150Logo", @"Assets\Logo.png"),
            new XAttribute(visual == m ? "SmallLogo" : "Square44x44Logo", @"Assets\SmallLogo.png"),
            uwp ? null : new XAttribute("ForegroundText", "light"),
            new XElement(visual + "SplashScreen", new XAttribute("Image", @"Assets\SplashScreen.png")));
        return new XElement(m + "Package",
            visual == m ? null : new XAttribute(XNamespace.Xmlns + (uwp ? "uap" : "m3"), visual),
            product.HasValue ? new XAttribute(XNamespace.Xmlns + "mp", mp) : null,
            uwp ? new XAttribute("IgnorableNamespaces", product.HasValue ? "uap mp" : "uap") : null,
            new XElement(m + "Identity", new XAttribute("Name", name), new XAttribute("Publisher", publisher),
                new XAttribute("Version", version), new XAttribute("ProcessorArchitecture", arch)),
            product.HasValue ? new XElement(mp + "PhoneIdentity", new XAttribute("PhoneProductId", product.Value),
                new XAttribute("PhonePublisherId", Guid.Empty)) : null,
            new XElement(m + "Properties", new XElement(m + "DisplayName", app),
                new XElement(m + "PublisherDisplayName", publisher[3..]), new XElement(m + "Logo", @"Assets\StoreLogo.png")),
            uwp ? null : new XElement(m + "Prerequisites", new XElement(m + "OSMinVersion", ManifestMinimum),
                new XElement(m + "OSMaxVersionTested", ManifestMinimum)),
            dependencies,
            new XElement(m + "Resources", new XElement(m + "Resource", new XAttribute("Language", "en-US"))),
            new XElement(m + "Applications", new XElement(m + "Application", new XAttribute("Id", "App"),
                new XAttribute("Executable", app + ".exe"), new XAttribute("EntryPoint", Entry), elements)),
            internetClient ? new XElement(m + "Capabilities",
                new XElement(m + "Capability", new XAttribute("Name", "internetClient"))) : null);
    }

    private XElement ProjectManifest(UwpInput source, string app, string arch)
    {
        var m = UwpInput.Schema;
        var mp = UwpInput.Phone;
        var manifest = new XElement(source.Manifest);
        var identity = manifest.Element(m + "Identity")!;
        identity.SetAttributeValue("Name", name);
        identity.SetAttributeValue("Publisher", publisher);
        identity.SetAttributeValue("Version", version);
        identity.SetAttributeValue("ProcessorArchitecture", arch);
        var oldPhone = manifest.Element(mp + "PhoneIdentity");
        if (product.HasValue)
        {
            if (oldPhone != null) oldPhone.SetAttributeValue("PhoneProductId", product.Value);
            else
            {
                manifest.SetAttributeValue(XNamespace.Xmlns + "mp", mp.NamespaceName);
                manifest.SetAttributeValue("IgnorableNamespaces", ((string?)manifest.Attribute("IgnorableNamespaces") + " mp").Trim());
                identity.AddAfterSelf(new XElement(mp + "PhoneIdentity", new XAttribute("PhoneProductId", product.Value),
                    new XAttribute("PhonePublisherId", Guid.Empty)));
            }
        }
        else oldPhone?.Remove();
        var dependencies = manifest.Element(m + "Dependencies")!;
        var family = dependencies.Element(m + "TargetDeviceFamily")!;
        family.SetAttributeValue("Name", target.DeviceFamily);
        family.SetAttributeValue("MinVersion", ManifestMinimum);
        family.SetAttributeValue("MaxVersionTested", target.Sdk);
        var previous = dependencies.Elements(m + "PackageDependency").Where(p => (string?)p.Attribute("Name") == Crt.Name).ToArray();
        if (previous.Any(p => (string?)p.Attribute("Publisher") != Microsoft ||
            !Version.TryParse((string?)p.Attribute("MinVersion"), out var v) || v > Version.Parse(Crt.Minimum)))
            throw new NotSupportedException("The project's VCLibs requirement conflicts with the selected UWP CRT.");
        previous.Remove();
        family.AddAfterSelf(new XElement(m + "PackageDependency", new XAttribute("Name", Crt.Name),
            new XAttribute("MinVersion", Crt.Minimum), new XAttribute("Publisher", Microsoft)));
        manifest.Element(m + "Applications")!.Element(m + "Application")!.SetAttributeValue("Executable", app + ".exe");
        return manifest;
    }

    private XElement Xap(string app)
    {
        XNamespace ns = "http://schemas.microsoft.com/windowsphone/2012/deployment";
        XElement Asset(string tag, string file) => new(tag, new XAttribute("IsRelative", "true"),
            new XAttribute("IsResource", "false"), @"Assets\" + file + ".png");
        return new XElement(ns + "Deployment", new XAttribute("AppPlatformVersion", ManifestMinimum),
            new XElement("DefaultLanguage", new XAttribute("code", "en-US")),
            new XElement("App", new XAttribute("ProductID", product!.Value.ToString("B")),
                new XAttribute("Title", app), new XAttribute("RuntimeType", "Modern Native"),
                new XAttribute("Version", version), new XAttribute("Genre", "apps.normal"),
                new XAttribute("Author", publisher[3..]), new XAttribute("Description", app),
                new XAttribute("Publisher", publisher[3..]), new XAttribute("PublisherID", StableId(publisher).ToString("B")),
                Asset("IconPath", "ApplicationIcon"),
                new XElement("Capabilities", internetClient
                    ? new XElement("Capability", new XAttribute("Name", "ID_CAP_NETWORKING")) : null),
                new XElement("Tasks", new XElement("DefaultTask", new XAttribute("Name", "_default"),
                    new XAttribute("ImagePath", app + ".exe"), new XAttribute("ImageParams", ""))),
                new XElement("Tokens", new XElement("PrimaryToken", new XAttribute("TokenID", "AppToken"),
                    new XAttribute("TaskName", "_default"),
                    new XElement("TemplateFlip", Asset("SmallImageURI", "SmallLogo"), new XElement("Count", 0),
                        Asset("BackgroundImageURI", "Logo"), new XElement("Title", app),
                        new XElement("BackContent"), new XElement("BackBackgroundImageURI"),
                        new XElement("BackTitle"), new XElement("DeviceLockImageURI"), new XElement("HasLarge")))),
                new XElement("ScreenResolutions", new[] { "WVGA", "WXGA", "HD720P" }.Select(res =>
                    new XElement("ScreenResolution", new XAttribute("Name", "ID_RESOLUTION_" + res))))));
    }
}
