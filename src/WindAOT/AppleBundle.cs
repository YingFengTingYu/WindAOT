using System.Xml;
using System.Xml.Linq;
using Dn2Cpp;

namespace WindAOT;

internal sealed partial class AppleExport
{
    internal static void ValidateResources(IEnumerable<string> runfiles, TargetProfile profile, string app)
    {
        // A flat mobile bundle containing a root Resources/ or Contents/
        // directory is interpreted as a different CFBundle layout. macOS
        // resources already live below Contents/Resources.
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "WindResources.sha256" };
        if (!profile.Apple!.MacBundle)
        {
            if (reserved.Contains(app))
                throw new InvalidDataException("Executable name conflicts with the resource manifest.");
            reserved.UnionWith([app, "Info.plist", "PkgInfo", "embedded.mobileprovision", "_CodeSignature",
                "Contents", "Resources", "Frameworks"]);
        }
        foreach (string path in runfiles)
        {
            if (path.IndexOfAny([';', '$', '"']) >= 0)
                throw new InvalidDataException($"Unsupported Apple bundle resource name: {path}");
            string top = path.Split('/', 2)[0];
            if (reserved.Contains(top))
                throw new InvalidDataException($"Reserved bundle resource path: {top}. Use a different top-level name such as Assets.");
        }
    }

    internal void Write(string directory, ProjectFiles files, Arguments options, string app)
    {
        var profile = options.Profile;
        var templates = Path.Combine(AppContext.BaseDirectory, "templates", "apple");
        void Copy(string file) => files.Add(Path.Combine(templates, file), "apple/" + file);
        Copy("Apple.cmake");
        Copy("AppleTarget.cmake");
        Copy("CheckMachO.cmake");
        if (profile.Apple is { MachPlatform: 2, NativeArchitecture: "armv7" } && Product != "static")
        {
            Copy("Armv7Init.cpp");
            Copy("CheckArmv7.cmake");
        }
        if (!Library && Entry != "sdk")
        {
            if (Entry == "console")
            {
                var console = Model.ConsoleHost!;
                if (console.Source == "WatchConsole.swift")
                {
                    Copy(console.Source);
                    Copy("WatchMain.h");
                }
                else
                {
                    files.Add(Path.Combine(templates, console.Source), "apple/ConsoleMain.m");
                    if (WatchKit)
                    {
                        Copy("Interface.storyboard");
                        Copy("WatchKit.cmake");
                    }
                }
                Frameworks.AddRange(console.Frameworks);
            }
            else Copy("ManagedMain.m");
        }
        if (Bundle)
        {
            Copy("SyncResources.cmake");
            if (Model.DeviceIpa) Copy("PackageIPA.cmake");
        }
        if (Product == "static")
            Copy("StaticLibrary.cmake");

        options.AppleSdk?.Write(directory);
        string generated = Path.Combine(directory, "generated");
        Frameworks.AddRange(File.ReadAllLines(Path.Combine(generated, "apple-frameworks.txt")));
        string[] selected = Frameworks.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Frameworks.Clear();
        foreach (string name in selected)
        {
            ValidateFramework(name);
            Frameworks.Add(name);
        }
        foreach (string path in NativeFiles)
            files.Add(path, "apple/native/" + Path.GetFileName(path));
        if (Entitlements != null) files.Add(Entitlements, "apple/Entitlements.plist");
        if (Bundle)
        {
            string output = Directory.CreateDirectory(Path.Combine(directory, "apple")).FullName;
            WritePlist(Path.Combine(output, "Info.plist"), app, profile);
        }
    }

    private void WritePlist(string output, string app, TargetProfile profile)
    {
        // Preserve application-owned keys (including nested dictionaries,
        // URL schemes and privacy usages). The selected slice owns identity,
        // executable, platform and deployment. Never resolve external entities.
        XElement root;
        if (InfoPlist == null) root = new XElement("dict");
        else
        {
            try
            {
                using var reader = XmlReader.Create(InfoPlist, new XmlReaderSettings
                    { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
                var plist = XDocument.Load(reader).Root;
                if (plist?.Name != "plist" || plist.Elements().ToArray() is not [var dict] || dict.Name != "dict")
                    throw new InvalidDataException("Info.plist requires one root dictionary.");
                root = dict;
            }
            catch (XmlException error)
            {
                throw new InvalidDataException($"Expected an XML Info.plist: {error.Message}", error);
            }
        }
        var values = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var entries = root.Elements().ToArray();
        for (int i = 0; i < entries.Length; i += 2)
        {
            if (i + 1 == entries.Length || entries[i].Name != "key" || entries[i + 1].Name == "key"
                || !values.TryAdd(entries[i].Value, entries[i + 1]))
                throw new InvalidDataException("Malformed or duplicate Info.plist key.");
        }
        if (Identifier == null && values.TryGetValue("CFBundleIdentifier", out var id) &&
            id.Value is not ("$(PRODUCT_BUNDLE_IDENTIFIER)" or "${PRODUCT_BUNDLE_IDENTIFIER}"))
            Identifier = id.Value;
        if (profile.System == TargetSystem.WatchOS && values.TryGetValue("WKCompanionAppBundleIdentifier", out var companion))
        {
            if (companion.Name != "string")
                throw new InvalidDataException("WKCompanionAppBundleIdentifier must be a string.");
            ValidateIdentifier(companion.Value);
            Identifier ??= companion.Value + ".watchkitapp";
        }
        Identifier ??= "org.windaot." + app.Replace('_', '-').Replace('.', '-') + (WatchKit ? ".watchkitapp" : "");
        ValidateIdentifier(Identifier);

        static XElement Text(string value) => new("string", value);
        static XElement Dict(string key, XElement value) => new("dict", new XElement("key", key), value);
        void Set(string key, XElement value) => values[key] = value;
        values.TryAdd("CFBundleName", Text(app));
        values.TryAdd("CFBundleShortVersionString", Text("1.0"));
        values.TryAdd("CFBundleVersion", Text("1"));
        values.TryAdd("CFBundleDevelopmentRegion", Text("en"));
        Set("CFBundleIdentifier", Text(Identifier));
        Set("CFBundleExecutable", Text(app));
        Set("CFBundleInfoDictionaryVersion", Text("6.0"));
        Set("CFBundlePackageType", Text("APPL"));
        values.Remove("MinimumOSVersion");
        values.Remove("LSMinimumSystemVersion");
        // CMake resolves the Catalyst-to-macOS mapping using the selected SDK.
        Set(Model.MinimumKey, profile.System == TargetSystem.MacCatalyst
            ? new XElement("string", new XComment("WIND_MAC_MINIMUM")) : Text(profile.MinOS!));
        Set("CFBundleSupportedPlatforms", new XElement("array", Text(Model.PlatformName)));
        if (profile.System == TargetSystem.MacOS)
        {
            values.Remove("UIDeviceFamily");
            values.TryAdd("NSHighResolutionCapable", new XElement("true"));
        }
        else
        {
            if (profile.System == TargetSystem.IOS) Set("LSRequiresIPhoneOS", new XElement("true"));
            else values.Remove("LSRequiresIPhoneOS");
            string[] allowed = profile.System switch
            {
                TargetSystem.IOS => ["1", "2"], TargetSystem.MacCatalyst => ["2", "6"],
                TargetSystem.TvOS => ["3"], TargetSystem.WatchOS => ["4"], TargetSystem.VisionOS => ["7"],
                _ => throw new InvalidOperationException()
            };
            var defaults = profile.System == TargetSystem.MacCatalyst ? allowed.Take(1) : allowed;
            values.TryAdd("UIDeviceFamily", new XElement("array", defaults.Select(id => new XElement("integer", id))));
            var families = values["UIDeviceFamily"].Elements().ToArray();
            if (values["UIDeviceFamily"].Name != "array" || families.Length == 0 ||
                families.Any(e => e.Name != "integer" || !allowed.Contains(e.Value)) ||
                families.Select(e => e.Value).Distinct().Count() != families.Length)
                throw new InvalidDataException($"Invalid UIDeviceFamily for {profile.Platform}. Expected {string.Join(" or ", allowed)}.");
            DeviceFamily = string.Join(",", families.Select(e => e.Value));
            // Xcode owns this key through TARGETED_DEVICE_FAMILY. Other
            // generators apply the same selection to the built bundle.
            values.Remove("UIDeviceFamily");
            int? sdkMajor = profile.Apple!.SdkVersion is { } sdk ? AppleTarget.VersionNumber(sdk, "--apple-sdk").Major : null;
            if (profile.System == TargetSystem.WatchOS)
                ConfigureWatchIdentity(values, Identifier, profile.MinOS!);
            if (WatchKit)
            {
                var extension = new Dictionary<string, XElement>(values, StringComparer.Ordinal);
                foreach (string key in values.Keys.Where(k => k.StartsWith("WK", StringComparison.Ordinal)))
                    extension.Remove(key);
                // The two-target model puts the companion ID in the shell
                // and the independent execution settings in the extension.
                foreach (string key in new[] { "WKWatchOnly", "WKRunsIndependentlyOfCompanionApp" })
                    if (values.Remove(key, out var setting)) extension[key] = setting;
                extension["CFBundlePackageType"] = Text("XPC!");
                string extensionId = Identifier + ".watchkitextension";
                ValidateIdentifier(extensionId);
                extension["CFBundleIdentifier"] = Text(extensionId);
                var point = Dict("NSExtensionPointIdentifier", Text("com.apple.watchkit"));
                point.Add(new XElement("key", "NSExtensionAttributes"), Dict("WKAppBundleIdentifier", Text(Identifier)));
                extension["NSExtension"] = point;
                Save(Path.Combine(Path.GetDirectoryName(output)!, "Extension.plist"), extension, false);

                values.Remove("WKApplication");
                Set("WKWatchKitApp", new XElement("true"));
                Set("UIDeviceFamily", new XElement("array", new XElement("integer", 4)));
            }
            else if (profile.System == TargetSystem.WatchOS)
            {
                values.Remove("WKWatchKitApp");
                Set("WKApplication", new XElement("true"));
            }
            if (profile.System == TargetSystem.IOS && sdkMajor is not < 14 && !values.ContainsKey("UILaunchStoryboardName"))
                values.TryAdd("UILaunchScreen", new XElement("dict"));
            if (Entry == "console" && Model.ConsoleHost?.Source == "UIKitConsole.m")
            {
                // The console host is built without scene APIs on pre-13 SDKs.
                values.Remove("UIApplicationSceneManifest");
                if (sdkMajor is not < 13 || profile.System is TargetSystem.VisionOS or TargetSystem.MacCatalyst)
                {
                    var scene = Dict("UISceneDelegateClassName", Text("WindConsoleScene"));
                    scene.Add(new XElement("key", "UISceneConfigurationName"), Text("Console"));
                    var manifest = Dict("UISceneConfigurations", Dict("UIWindowSceneSessionRoleApplication", new XElement("array", scene)));
                    manifest.Add(new XElement("key", "UIApplicationSupportsMultipleScenes"), new XElement("false"));
                    Set("UIApplicationSceneManifest", manifest);
                }
                values.Remove("UIMainStoryboardFile");
                values.Remove("NSMainNibFile");
            }
        }
        Save(output, values, profile.System == TargetSystem.MacCatalyst);
    }

    private static void ConfigureWatchIdentity(Dictionary<string, XElement> values, string identifier, string minimum)
    {
        bool? watchOnly = values.GetValueOrDefault("WKWatchOnly")?.Name.LocalName switch
        {
            "true" => true, "false" => false, null => null,
            _ => throw new InvalidDataException("WKWatchOnly must be a boolean.")
        };
        if (!values.TryGetValue("WKCompanionAppBundleIdentifier", out var companion))
        {
            if (AppleTarget.VersionNumber(minimum, "--min-os").Major >= 6 && watchOnly != false)
            {
                values["WKWatchOnly"] = new XElement("true");
                return;
            }
            int split = identifier.LastIndexOf('.');
            if (split <= 0)
                throw new InvalidDataException("The watch app needs a bundle identifier prefixed by its companion app ID.");
            companion = new XElement("string", identifier[..split]);
            values.Add("WKCompanionAppBundleIdentifier", companion);
        }
        if (watchOnly == true)
            throw new InvalidDataException("WKWatchOnly requires watchOS 6 or later and no companion iOS application.");
        if (!identifier.StartsWith(companion.Value + ".", StringComparison.Ordinal))
            throw new InvalidDataException("The watch app ID must start with WKCompanionAppBundleIdentifier followed by a dot.");
        values.Remove("WKWatchOnly");
    }

    private static void Save(string output, Dictionary<string, XElement> values, bool catalyst)
    {
        var data = new XElement("dict");
        foreach (var (key, value) in values)
            data.Add(new XElement("key", key), value);
        var result = new XDocument(
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), data));
        // MACOSX_BUNDLE_INFO_PLIST is a CMake template. Keep literal MSBuild
        // tokens and user text intact through CMake's configure_file pass.
        using var bytes = new MemoryStream();
        using (var writer = XmlWriter.Create(bytes, new XmlWriterSettings { Indent = true, Encoding = new System.Text.UTF8Encoding(false) }))
            result.Save(writer);
        string xml = System.Text.Encoding.UTF8.GetString(bytes.ToArray());
        string template = xml.Replace("$", "&#36;").Replace("@", "&#64;");
        if (catalyst)
            template = System.Text.RegularExpressions.Regex.Replace(template,
                @"<string>\s*<!--WIND_MAC_MINIMUM-->\s*</string>", "<string>@WIND_MAC_MINIMUM@</string>");
        File.WriteAllText(output, template);
    }
}
