using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;

namespace WindAOT;

// Materialize only the selected application's IL and package files. In
// particular there must be no System.Private.CoreLib or SDK host next to Main.
internal sealed class UwpInput
{
    internal string Main { get; }
    internal string Name { get; }
    internal string Version { get; }
    internal string Publisher { get; }
    internal string? ProductId { get; }
    internal string Entry { get; }
    internal string Family { get; }
    internal string Minimum { get; }
    internal string Sdk { get; }
    internal XElement Manifest { get; }
    internal static readonly XNamespace Schema = "http://schemas.microsoft.com/appx/manifest/foundation/windows10";
    internal static readonly XNamespace Phone = "http://schemas.microsoft.com/appx/2014/phone/manifest";
    private readonly string application, framework, configuration, rid, manifestHash, projectHash, project;
    private readonly bool useUwp, xaml, disableMarshalling, lookupTable, publishAot;
    private readonly string optimizer, sdkPackage;
    private readonly string? linkPack;
    private readonly Dictionary<string, (string File, string Hash)> content = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string File, string Hash)> strings = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> assemblies = [];
    internal string[] RuntimeDirectivePaths { get; }
    internal string[] RootAssemblies { get; }
    internal string[] Descriptors { get; }
    internal Dictionary<string, string> RuntimeProperties { get; } = new(StringComparer.Ordinal);

    private static string Digest(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(input));
    }

    private static string Relative(string value)
    {
        string path = value.Replace('\\', '/');
        if (path.Split('/').Any(p => p is "" or "." or ".." || p.EndsWith('.') || p.EndsWith(' ') ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
            throw new InvalidDataException($"Invalid UWP package path '{value}'.");
        return path;
    }

    private void Add(string source, string target)
    {
        target = Relative(target);
        if (target.Equals("AppxManifest.xml", StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith("licenses/", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(target).ToLowerInvariant() is ".exe" or ".dll" or ".sys" or ".ocx" or ".winmd")
            throw new InvalidDataException($"Reserved or unaudited UWP package file '{target}'.");
        string hash = Digest(source);
        if (content.TryGetValue(target, out var old) && old.Hash != hash)
            throw new InvalidDataException($"Conflicting UWP package payload '{target}'.");
        content[target] = (source, hash);
    }

    private static string Item(JsonElement row, string name) =>
        row.TryGetProperty(name, out var field) ? field.GetString() ?? "" : "";

    private static string Field(XElement node, string name) =>
        (string?)node.Attribute(name) is { Length: > 0 } value ? value
            : throw new InvalidDataException($"Missing UWP manifest attribute {node.Name.LocalName}.{name}.");

    private static XElement One(XElement parent, string name) =>
        parent.Elements(Schema + name).ToArray() is [var element] ? element :
            throw new InvalidDataException($"Expected one UWP {parent.Name.LocalName}/{name} element.");

    private static XElement SelectFamily(XElement dependencies, string? requested, string? declared)
    {
        var families = dependencies.Elements(Schema + "TargetDeviceFamily").ToArray();
        if (families.Length <= 1) return One(dependencies, "TargetDeviceFamily");
        // MSBuild can add Universal to an application that explicitly
        // declared Desktop. Prefer the source's sole intended family.
        string? name = requested == null ? null : "Windows." + requested;
        if (name == null && declared != null)
        {
            var source = XElement.Load(declared);
            if (One(source, "Dependencies").Elements(Schema + "TargetDeviceFamily").ToArray() is [var family])
                name = Field(family, "Name");
        }
        if (families.Where(f => Field(f, "Name").Equals(name, StringComparison.OrdinalIgnoreCase))
                    .ToArray() is not [var selected])
            throw new ArgumentException("Multiple UWP device families. Select one manifest family with --windows-family.");
        foreach (var item in families)
            if (item != selected) item.Remove();
        return selected;
    }

    internal UwpInput(string file, string requestedRid, JsonElement props, JsonElement items, string published,
        string? manifest, string? assets, string? resources, string? requestedFamily, RuntimePack? selected)
    {
        string Prop(string key) => Item(props, key);
        bool Flag(string key) => string.Equals(Prop(key), "true", StringComparison.OrdinalIgnoreCase);
        var pages = items.GetProperty("Page");
        var appDefs = items.GetProperty("ApplicationDefinition");
        string[] Paths(string key) => items.GetProperty(key).EnumerateArray()
            .Select(r => Item(r, "FullPath")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        RuntimeDirectivePaths = Paths("RdXmlFile");
        Descriptors = Paths("TrimmerRootDescriptor");
        RootAssemblies = items.GetProperty("TrimmerRootAssembly").EnumerateArray()
            .Where(r => Item(r, "RootMode") != "EntryPoint" && Item(r, "WindAOTIntermediate") != "true")
            .Select(r => Item(r, "Identity")).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        useUwp = Flag("UseUwp");
        publishAot = Flag("PublishAot");
        xaml = pages.GetArrayLength() != 0 || appDefs.GetArrayLength() != 0;
        disableMarshalling = Flag("DisableRuntimeMarshalling");
        optimizer = Prop("CsWinRTAotOptimizerEnabled");
        lookupTable = Flag("CsWinRTCcwLookupTableGeneratorEnabled");
        sdkPackage = Prop("WindowsSdkPackageVersion");
        configuration = Prop("Configuration");
        rid = Prop("RuntimeIdentifier");
        linkPack = selected == null ? null : UwpRuntimePack.Id(selected.Rid);
        bool RuntimeAsset(JsonElement row)
        {
            string package = Item(row, "NuGetPackageId");
            return linkPack == null ? package.StartsWith("Microsoft.NETCore.App.Runtime.", StringComparison.OrdinalIgnoreCase)
                : package.Equals(linkPack, StringComparison.OrdinalIgnoreCase);
        }
        framework = Prop("TargetFramework");
        application = Relative(Prop("AssemblyName"));
        project = Path.GetFileName(file);
        projectHash = Digest(file);
        if (application.Contains('/') || Prop("OutputType") is not ("WinExe" or "Exe") ||
            !framework.Contains("-windows", StringComparison.OrdinalIgnoreCase) ||
            Prop("TargetFrameworkVersion") is not ("v10.0" or "v11.0") || requestedRid != rid)
            throw new NotSupportedException($"Expected a net10.0-windows or net11.0-windows UWP executable for {requestedRid}.");
        if (publishAot && !Flag("WindAOTNative") || Flag("NativeCompilationDuringPublish") ||
            !Flag("RunILLink") || !Flag("SelfContained") || !Flag("PublishTrimmed") || Flag("DynamicCodeSupport") ||
            !Path.TrimEndingDirectorySeparator(Path.GetFullPath(Prop("PublishDir"))).Equals(published, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The project changed the isolated IL publish settings.");
        string target = Prop("TargetDir");
        string outputManifest = Path.Combine(target, "AppxManifest.xml");
        if (useUwp && !File.Exists(outputManifest))
            throw new InvalidDataException("Missing SDK-generated AppxManifest.xml. Use Visual Studio MSBuild with UWP tooling.");
        string? declared = null;
        if (manifest == null)
        {
            declared = items.GetProperty("AppxManifest").EnumerateArray().Select(row => Item(row, "FullPath"))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray() switch
                {
                    [] => null,
                    [var path] => path,
                    _ => throw new ArgumentException("Multiple project manifests. Select one with --uwp-manifest.")
                };
            manifest = useUwp ? outputManifest : declared ?? Path.Combine(Path.GetDirectoryName(file)!, "Package.appxmanifest");
        }
        if (!File.Exists(manifest)) throw new FileNotFoundException("Missing UWP manifest. Use --uwp-manifest.");
        manifestHash = Digest(manifest);
        Manifest = XElement.Load(manifest);
        if (Manifest.Name != Schema + "Package") throw new InvalidDataException("Expected a Windows 10 UWP AppX manifest.");
        var identity = One(Manifest, "Identity");
        Name = Field(identity, "Name");
        Publisher = Field(identity, "Publisher");
        Version = Field(identity, "Version");
        ProductId = (string?)Manifest.Element(Phone + "PhoneIdentity")?.Attribute("PhoneProductId");
        var family = SelectFamily(One(Manifest, "Dependencies"), requestedFamily, declared);
        Family = Field(family, "Name") switch
        {
            "Windows.Universal" => "universal",
            "Windows.Desktop" => "desktop",
            "Windows.Mobile" => "mobile",
            var value => throw new NotSupportedException($"Unsupported UWP device family '{value}'.")
        };
        string Highest(params string[] values)
        {
            var versions = values.Where(s => s.Length != 0).Select(s =>
                System.Version.TryParse(s, out var v) && v.Major == 10 && v.Minor == 0 && v.Revision >= 0 ? v :
                    throw new InvalidDataException($"Invalid UWP platform version '{s}'."));
            return versions.Max()!.ToString();
        }
        Minimum = Highest(Prop("TargetPlatformMinVersion"), Prop("SupportedOSPlatformVersion"), Field(family, "MinVersion"));
        Sdk = Highest(Prop("TargetPlatformVersion"), Field(family, "MaxVersionTested"));
        var app = One(One(Manifest, "Applications"), "Application");
        Entry = Field(app, "EntryPoint");
        string exe = Field(app, "Executable");
        if (Entry == "Windows.FullTrustApplication" || Entry.Contains('$') ||
            !exe.Replace("$targetnametoken$", application, StringComparison.OrdinalIgnoreCase).Equals(application + ".exe", StringComparison.OrdinalIgnoreCase)
            || Manifest.Descendants().Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "runFullTrust" ||
                a.Name.LocalName == "RuntimeBehavior" && a.Value != "windowsApp" ||
                a.Name.LocalName == "TrustLevel" && a.Value != "appContainer"))
            throw new NotSupportedException("Only a single UWP AppContainer executable with its own CoreApplication or XAML entry is supported.");
        foreach (var entry in Manifest.Descendants(Schema + "Resource").Where(r => (string?)r.Attribute("Language") == "x-generate"))
            entry.SetAttributeValue("Language", Prop("DefaultLanguage") is { Length: > 0 } lang ? lang : "en-US");

        string managed = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(published)!, "managed")).FullName;
        Main = Path.Combine(managed, application + ".dll");
        var publishedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in items.GetProperty("ResolvedFileToPublish").EnumerateArray())
        {
            string path = Relative(Item(row, "RelativePath"));
            string source = Path.Combine(published, path);
            publishedPaths.Add(path);
            if (RuntimeAsset(row))
                continue;
            if (path.Equals(application + ".exe", StringComparison.OrdinalIgnoreCase) ||
                path.Equals(application + ".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            if (path.Equals(application + ".deps.json", StringComparison.OrdinalIgnoreCase))
                File.Copy(source, Path.Combine(managed, path));
            else if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                if (path.Contains('/') || Item(row, "AssetType") == "native")
                    throw new NotSupportedException($"An additional native or satellite DLL needs an explicit UWP deployment policy: {path}.");
                using var stream = File.OpenRead(source);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata || !pe.GetMetadataReader().IsAssembly)
                    throw new BadImageFormatException($"Unexpected native UWP dependency '{path}'.");
                string local = Path.Combine(managed, path);
                File.Copy(source, local);
                if (!local.Equals(Main, StringComparison.OrdinalIgnoreCase)) assemblies.Add(local);
            }
            else Add(source, path);
        }
        if (!File.Exists(Main)) throw new InvalidDataException("No managed UWP entry assembly in the publish output.");
        // The includedFrameworks pin describes MSBuild's intermediate ILLink
        // runtime. Preserve the project's runtime switches, but never select
        // that framework as the runtime for this new native executable.
        string config = Path.ChangeExtension(Main, ".runtimeconfig.json");
        // PublishAot projects generate the runtime configuration in TargetDir
        // but normally omit it from ResolvedFileToPublish.
        string runtime = Path.Combine(published, Path.GetFileName(config));
        if (!File.Exists(runtime)) runtime = Path.Combine(target, Path.GetFileName(config));
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(runtime)))
        {
            using var output = File.Create(config);
            using var json = new Utf8JsonWriter(output);
            json.WriteStartObject();
            json.WriteStartObject("runtimeOptions");
            if (doc.RootElement.GetProperty("runtimeOptions").TryGetProperty("configProperties", out var switches))
            {
                foreach (var pair in switches.EnumerateObject())
                {
                    // These two switches have separate CLI overrides. The
                    // selected RID comes from the locked target profile.
                    if (pair.Name is "System.Globalization.Invariant" or "System.Globalization.PredefinedCulturesOnly") continue;
                    string value = pair.Value.ValueKind switch
                    {
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.String => pair.Value.GetString()!,
                        JsonValueKind.Number => pair.Value.GetRawText(),
                        _ => throw new InvalidDataException($"Invalid UWP runtime option '{pair.Name}'.")
                    };
                    if (pair.Name == "RUNTIME_IDENTIFIER" && value != rid ||
                        pair.Name is "System.Threading.ThreadPool.UseWindowsThreadPool" or
                            "System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported" &&
                            !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
                        throw new NotSupportedException($"Incompatible UWP runtime option '{pair.Name}={value}'.");
                    if (value.Contains('\0') || !RuntimeProperties.TryAdd(pair.Name, value))
                        throw new InvalidDataException($"Invalid or duplicate UWP runtime option '{pair.Name}'.");
                }
                json.WritePropertyName("configProperties");
                switches.WriteTo(json);
            }
            json.WriteEndObject();
            json.WriteEndObject();
        }
        foreach (var row in items.GetProperty("AppxPackagePayload").EnumerateArray())
        {
            string path = Relative(Item(row, "TargetPath"));
            // UWP MSBuild also lists the *pre-trim* runtime and host. Take
            // assemblies only from the post-ILLink publication above. The
            // package payload is authoritative for resources such as PRI.
            if (publishedPaths.Contains(path) || path.Equals("AppxManifest.xml", StringComparison.OrdinalIgnoreCase) ||
                path.Equals(application + ".exe", StringComparison.OrdinalIgnoreCase) ||
                path.Equals(application + ".runtimeconfig.json", StringComparison.OrdinalIgnoreCase) ||
                path.Equals(application + ".deps.json", StringComparison.OrdinalIgnoreCase) ||
                RuntimeAsset(row) ||
                (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && Item(row, "AssetType") == "runtime"))
                continue;
            Add(Item(row, "FullPath"), path);
        }
        if (xaml)
        {
            foreach (var item in pages.EnumerateArray().Concat(appDefs.EnumerateArray()))
            {
                string link = Item(item, "Link");
                string path = Relative(Path.ChangeExtension(link.Length != 0 ? link : Item(item, "Identity"), ".xbf"));
                Add(Path.Combine(target, path), path);
            }
        }
        if (assets == null && !useUwp && Directory.Exists(Path.Combine(Path.GetDirectoryName(file)!, "Assets")))
            assets = Path.Combine(Path.GetDirectoryName(file)!, "Assets");
        var search = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        if (assets != null)
        {
            foreach (string asset in Directory.EnumerateFiles(assets, "*", search))
                Add(asset, "Assets/" + Path.GetRelativePath(assets, asset));
        }
        if (resources != null)
        {
            if (content.ContainsKey("resources.pri"))
                throw new InvalidDataException("The project already supplies a compiled resources.pri.");
            bool directory = Directory.Exists(resources);
            string root = directory ? resources : Path.GetDirectoryName(resources)!;
            var entries = directory
                ? Directory.EnumerateFiles(root, "*.resw", search).Select(f => Path.GetRelativePath(root, f))
                : File.ReadLines(resources);
            foreach (string entry in entries)
            {
                string path = Relative(entry);
                if (!path.EndsWith(".resw", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Expected a .resw resource: {path}");
                string filePath = Path.Combine(root, path);
                if (!strings.TryAdd(path, (filePath, Digest(filePath))))
                    throw new InvalidDataException($"Duplicate .resw resource: {path}");
            }
            if (strings.Count == 0) throw new InvalidDataException("The UWP resource list is empty.");
        }
    }

    internal IReadOnlyList<string> References => assemblies;

    internal void AddFiles(ProjectFiles files)
    {
        foreach (var (relative, asset) in content)
            files.Add(asset.File, "runfiles/" + relative, asset.Hash);
        foreach (var (relative, res) in strings)
            files.Add(res.File, "uwp-resources/" + relative, res.Hash);
    }

    internal void Describe(Utf8JsonWriter json)
    {
        json.WriteStartObject("project");
        json.WriteString("name", project);
        json.WriteString("sha256", projectHash);
        json.WriteString("manifestSha256", manifestHash);
        json.WriteString("configuration", configuration);
        json.WriteString("targetFramework", framework);
        json.WriteString("rid", rid);
        json.WriteBoolean("useUwp", useUwp);
        json.WriteBoolean("publishAot", publishAot);
        json.WriteBoolean("xaml", xaml);
        json.WriteBoolean("disableRuntimeMarshalling", disableMarshalling);
        json.WriteBoolean("dynamicCodeSupport", false);
        json.WriteString("csWinRTAotOptimizer", optimizer);
        json.WriteBoolean("csWinRTCcwLookupTable", lookupTable);
        json.WriteString("windowsSdkPackageVersion", sdkPackage);
        if (linkPack != null) json.WriteString("ilLinkRuntimePack", linkPack);
        ReportJson.Strings(json, "rootAssemblies", RootAssemblies);
        ReportJson.Strings(json, "descriptorSha256", Descriptors.Select(Digest));
        ReportJson.Strings(json, "runtimeOptions", RuntimeProperties.Keys.Order(StringComparer.Ordinal));
        json.WriteStartObject("resources");
        foreach (var pair in strings.OrderBy(e => e.Key, StringComparer.Ordinal))
            json.WriteString(pair.Key, pair.Value.Hash);
        json.WriteEndObject();
        json.WriteStartObject("payload");
        foreach (var pair in content.OrderBy(e => e.Key, StringComparer.Ordinal))
            json.WriteString(pair.Key, pair.Value.Hash);
        json.WriteEndObject();
        json.WriteEndObject();
    }

}
