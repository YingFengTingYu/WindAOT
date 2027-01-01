using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Dn2Cpp;

namespace WindAOT;

// The macios SDK is the authority for application projections, generated
// callbacks and resources. Its trimmed framework is never a WindAOT BCL.
internal sealed record AppleSdkProject(string FileName, string Configuration = "Release", string? TargetFramework = null,
    bool? Invariant = null, bool? Predefined = null, string? ApplicationId = null)
{
    internal AppleSdkInput Capture(string scratch, TargetProfile profile, bool verbose)
    {
        if (!OperatingSystem.IsMacOS())
            throw new NotSupportedException("--apple-sdk-project requires macOS, Xcode and the matching .NET 11 workload.");
        if (profile.Apple is not { } apple || profile.PointerBits != 64 || profile.RuntimeIdentifier is not { } rid)
            throw new NotSupportedException("The .NET 11 Apple SDK requires an explicit 64-bit target.");
        if (!File.Exists(FileName) || !FileName.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException($"Expected an existing Apple SDK .csproj: {FileName}");
        if (string.IsNullOrWhiteSpace(Configuration) || Configuration.Any(c =>
            !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.' or ' ')))
            throw new ArgumentException("Use a simple MSBuild configuration name.");
        string prefix = RuntimeBaseline.Tfm + "-" + profile.Platform;

        // macios computes resource destinations relative to the real project
        // location. /var and /tmp are symlinks on macOS. Mixing a physical
        // base and a logical intermediate path can misplace bundle resources.
        scratch = PhysicalDirectory(scratch);
        string project = PhysicalDirectory(Path.GetDirectoryName(FileName)!);
        string targets = Path.Combine(AppContext.BaseDirectory, "templates", "AppleSdk.targets");
        string report = Path.Combine(scratch, "msbuild.json");
        if (new[] { FileName, targets, scratch }.Any(path => path.IndexOfAny([';', ',', '%']) >= 0))
            throw new ArgumentException("Use project, tool and temporary paths without MSBuild list or escape characters.");
        string framework = SelectFramework(project, scratch, prefix, rid);
        var build = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, WorkingDirectory = project,
            ArgumentList =
            {
                // dotnet build -f keeps the selected app TFM out of restore's
                // global properties. ProjectReference may target plain net11.0.
                "build", Path.Combine(project, Path.GetFileName(FileName)), "-f", framework,
                "-nologo", "-m:1", "-nr:false", "-target:Build",
                verbose ? "-v:normal" : "-v:minimal",
                "-p:ArtifactsPath=" + Path.Combine(scratch, "artifacts"), "-p:BuildInParallel=false",
                "-p:Configuration=" + Configuration, "-p:RuntimeIdentifier=" + rid,
                "-p:_WindAppleProject=" + Path.Combine(project, Path.GetFileName(FileName)),
                "-p:_WindAppleFramework=" + framework, "-p:Registrar=managed-static",
                "-p:_LibXamarinLinkMode=static",
                "-p:EnableCodeSigning=false", "-p:CodesignRequireProvisioningProfile=false",
                // Let ILLink perform the managed rewrite. Leave dlopen/class
                // lookup to the SDK IL instead of the ILC-specific inliner.
                "-p:PrepareAssemblies=false", "-p:PostProcessAssemblies=false",
                "-p:InlineDlfcnMethods=", "-p:InlineClassGetHandle=",
                "-p:BeforeMicrosoftNETSdkTargets=" + targets,
                "-p:CreateAppBundleDependsOn=WindAOTAppleCapture",
                "-getResultOutputFile:" + report,
                "-getProperty:TargetFramework,TargetFrameworkVersion,TargetPlatformIdentifier,RuntimeIdentifier,OutputType," +
                    "_XamarinRuntime,_XamarinNativeLibraryDirectory,_XamarinIncludeDirectory,_MinimumOSVersion,_SdkVersion,_SdkRoot," +
                    "_AppBundleManifestPath,AppBundleDir,ProjectRuntimeConfigFilePath,_WindHasSigningSettings,_WindEntitlements,NoWarn",
                "-getItem:IlcReference,IlcCompileInput,RdXmlFile,TrimmerRootDescriptor,_TrimmerRootDescriptorFromCustomLinkerSteps," +
                    "RuntimeHostConfigurationOption,_TrimmerFeatureSettings," +
                    "DirectPInvoke,_CompileNativeExecutableFile," +
                    "_NativeExecutableFrameworks,_XamarinMainLibraries,_NativeReferences,_MainLinkWith,_BindingLibraryLinkWith," +
                    "_BindingLibraryFrameworks,_AssemblyLinkerFlags,_MainLinkerFlags,LinkerArgument,_DynamicLibraryToPublish,_FrameworkToPublish," +
                    "_ResolvedAppExtensionReferences,CustomEntitlements"
            }
        };
        if (Invariant is { } invariant) build.ArgumentList.Add("-p:InvariantGlobalization=" + (invariant ? "true" : "false"));
        if (Predefined is { } predefined) build.ArgumentList.Add("-p:PredefinedCulturesOnly=" + (predefined ? "true" : "false"));
        if (apple.SdkVersion != null)
            build.ArgumentList.Add((profile.System == TargetSystem.MacOS ? "-p:MacOSXSdkVersion=" : "-p:MtouchSdkVersion=") + apple.SdkVersion);
        Execute(build, "Apple SDK capture failed. Check the workload, selected Xcode and --apple-tfm for multi-target projects.");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(report), new JsonDocumentOptions { AllowDuplicateProperties = false });
            return Read(document.RootElement, scratch, project, profile, rid);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException)
        {
            throw new InvalidDataException("The .NET Apple SDK returned an incomplete compiler handoff.", e);
        }
    }

    // A global TargetFramework property overrides even a single-target
    // project's declaration. Select a real framework before invoking Build.
    private string SelectFramework(string project, string scratch, string prefix, string rid)
    {
        string report = Path.Combine(scratch, "frameworks.json");
        Execute(new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, WorkingDirectory = project,
            ArgumentList =
            {
                "msbuild", Path.Combine(project, Path.GetFileName(FileName)), "-nologo", "-m:1", "-nr:false",
                "-p:Configuration=" + Configuration, "-p:RuntimeIdentifier=" + rid,
                "-getProperty:TargetFramework,TargetFrameworks", "-getResultOutputFile:" + report
            }
        }, "Cannot evaluate the Apple SDK project's target frameworks.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(report));
        var props = document.RootElement.GetProperty("Properties");
        var declared = props.GetProperty("TargetFrameworks").GetString()!;
        if (string.IsNullOrWhiteSpace(declared)) declared = props.GetProperty("TargetFramework").GetString()!;
        var matches = declared.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(tfm => tfm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && (tfm.Length == prefix.Length || Version.TryParse(tfm[prefix.Length..], out _))
                && (TargetFramework == null || tfm.Equals(TargetFramework, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (matches is not [var selected])
            throw new ArgumentException($"Select one declared {prefix} framework with --apple-tfm. Project frameworks: {declared}.");
        return selected;
    }

    private static string PhysicalDirectory(string path)
    {
        string current = Path.GetPathRoot(path)!;
        foreach (string part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            current = Directory.ResolveLinkTarget(current, returnFinalTarget: true)?.FullName ?? current;
        }
        return current;
    }

    internal static void Execute(ProcessStartInfo start, string error)
    {
        try
        {
            using var child = Process.Start(start) ?? throw new InvalidOperationException(error);
            child.WaitForExit();
            if (child.ExitCode != 0)
                throw new InvalidOperationException($"{start.FileName} exited with code {child.ExitCode}. {error}");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new InvalidOperationException($"{error} {e.Message}", e);
        }
    }

    internal static XElement ReadPlist(string source, string output)
    {
        Execute(new ProcessStartInfo("/usr/bin/plutil")
        {
            UseShellExecute = false,
            ArgumentList = { "-convert", "xml1", "-o", output, source }
        }, $"Cannot read Apple property list {source}.");
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null };
        using var reader = System.Xml.XmlReader.Create(output, settings);
        return XDocument.Load(reader).Root?.Element("dict")
            ?? throw new InvalidDataException($"Expected a property list dictionary in {source}.");
    }

    // Match macios PListItemGroup.Merge on evaluated MSBuild metadata, but
    // leave provisioning variables to Xcode. The capture has no profile and
    // its CFBundleIdentifier may be overridden when exporting the application.
    private static string? MergeEntitlements(string? template, string output, JsonElement.ArrayEnumerator items,
        string identifier, TargetProfile profile)
    {
        static string Metadata(JsonElement item, string key)
        {
            foreach (var property in item.EnumerateObject())
                if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                    return property.Value.GetString()!;
            return "";
        }
        var dict = template == null ? new XElement("dict") : ReadPlist(template, output);
        string idKey = profile.Apple!.MacBundle ? "com.apple.application-identifier" : "application-identifier";
        XElement? Find(string key) => dict.Elements("key").FirstOrDefault(k => k.Value == key);
        void Remove(XElement key)
        {
            key.ElementsAfterSelf().First().Remove();
            key.Remove();
        }
        if (Find(idKey) is { } id && id.ElementsAfterSelf().First().Value.Length == 0)
            Remove(id);
        foreach (var item in items)
        {
            string key = Metadata(item, "Identity");
            string type = Metadata(item, "Type");
            string value = Metadata(item, "Value");
            string separator = Metadata(item, "ArraySeparator");
            XElement? entry = type.ToLowerInvariant() switch
            {
                "remove" when value.Length == 0 => null,
                "boolean" when value.ToLowerInvariant() is "true" or "false" => new XElement(value.ToLowerInvariant()),
                "string" => new XElement("string", value),
                "stringarray" => new XElement("array", value.Split(separator.Length == 0 ? ";" : separator,
                    StringSplitOptions.None).Select(s => new XElement("string", s))),
                _ => throw new InvalidDataException($"Invalid CustomEntitlements type or value for '{key}' ({type}).")
            };
            if (Find(key) is { } existing) Remove(existing);
            if (entry != null) dict.Add(new XElement("key", key), entry);
        }
        if (!dict.HasElements) return null;
        var appId = Find(idKey)?.ElementsAfterSelf().First();
        foreach (var text in dict.Descendants("string"))
        {
            string value = text.Value;
            void Expand(string name, string replacement) => value = value
                .Replace("$(" + name + ")", replacement, StringComparison.OrdinalIgnoreCase)
                .Replace("${" + name + "}", replacement, StringComparison.OrdinalIgnoreCase);
            Expand("CFBundleIdentifier", identifier);
            Expand("PRODUCT_BUNDLE_IDENTIFIER", identifier);
            string prefix = "";
            foreach (string name in new[] { "AppIdentifierPrefix", "TeamIdentifierPrefix" })
            {
                string token = "$(" + name + ")";
                Expand(name, profile.Apple!.Simulator ? "" : token);
                if (value.StartsWith(token, StringComparison.Ordinal)) prefix = token;
            }
            // CompileEntitlements expands wildcards only in the application
            // identifier. Wildcards in domains and other keys are literal.
            int star = value.IndexOf('*');
            if (text == appId && star >= 0)
            {
                string stem = value[prefix.Length..star];
                value = identifier.StartsWith(stem, StringComparison.Ordinal)
                    ? prefix + identifier : value.Replace("*", identifier, StringComparison.Ordinal);
            }
            text.Value = value;
        }
        new XDocument(new XElement("plist", new XAttribute("version", "1.0"), dict)).Save(output);
        return output;
    }

    private AppleSdkInput Read(JsonElement report, string scratch, string project, TargetProfile profile, string rid)
    {
        string Property(string key) => report.GetProperty("Properties").GetProperty(key).GetString()!;
        string PathOf(string key) => Path.GetFullPath(Property(key), project);
        JsonElement.ArrayEnumerator Items(string key) => report.GetProperty("Items").GetProperty(key).EnumerateArray();
        static string Item(JsonElement row, string name) => row.GetProperty(name).GetString()!;
        static string Identity(JsonElement row) => Item(row, "Identity");
        static string FullPath(JsonElement row) => Item(row, "FullPath");
        static bool Flag(JsonElement row, string key) =>
            row.TryGetProperty(key, out var raw) && bool.TryParse(raw.GetString(), out bool value) && value;
        if (Property("TargetFrameworkVersion") != "v11.0" ||
            !profile.Platform.Equals(Property("TargetPlatformIdentifier"), StringComparison.OrdinalIgnoreCase) ||
            Property("RuntimeIdentifier") != rid || Property("_XamarinRuntime") != "NativeAOT" ||
            Property("OutputType") is not ("Exe" or "WinExe") || Items("IlcCompileInput").ToArray() is not [var main])
            throw new InvalidDataException($"Expected one net11.0-{profile.Platform} executable for {rid}. Use --apple-tfm for multi-target projects.");
        string sdk = Property("_SdkVersion");
        var sdkVersion = AppleTarget.VersionNumber(sdk, "SDK version");
        if (profile.Apple!.SdkVersion is { } requested &&
            AppleTarget.VersionNumber(requested, "--apple-sdk") != sdkVersion)
            throw new InvalidDataException($"The Apple workload selected SDK {sdk}, expected {requested}.");
        string minimum = Property("_MinimumOSVersion");
        AppleTarget.VersionNumber(minimum, "SDK deployment target");

        // Isolate all non-BCL IL before ordinary input probing. The workload's
        // linked directory also contains a target-specific ILC CoreLib.
        string managed = Directory.CreateDirectory(Path.Combine(scratch, "managed")).FullName;
        string CopyAssembly(string path)
        {
            string output = Path.Combine(managed, Path.GetFileName(path));
            File.Copy(path, output);
            return output;
        }
        string input = CopyAssembly(FullPath(main));
        // Feed the normal runtimeconfig reader. This also checks the exact
        // Microsoft.NETCore.App version requested by a self-contained SDK.
        if (Property("ProjectRuntimeConfigFilePath") is { Length: > 0 } config)
            File.Copy(Path.GetFullPath(config, project), Path.ChangeExtension(input, ".runtimeconfig.json"));
        var references = Items("IlcReference").Select(FullPath)
            .Where(path => !RuntimeBaseline.IsFrameworkName(Path.GetFileNameWithoutExtension(path)))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(CopyAssembly).ToArray();
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in Items("RuntimeHostConfigurationOption"))
            properties[Identity(row)] = Item(row, "Value");
        // Microsoft.NETCore.Native.targets passes these to ILC as --feature,
        // separately from --runtimeknob. The linked binding assemblies have
        // already lost members behind branches disabled by these switches.
        // Apply the same contract to the untrimmed target BCL.
        var features = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var row in Items("_TrimmerFeatureSettings"))
        {
            string name = Identity(row);
            if (!bool.TryParse(Item(row, "Value"), out bool value) ||
                !features.TryAdd(name, value) && features[name] != value)
                throw new InvalidDataException($"Expected a single boolean value for Apple SDK feature '{name}'.");
        }
        if (properties.GetValueOrDefault("ObjCRuntime.Runtime.IsManagedStaticRegistrar") != "true")
            throw new InvalidDataException("The .NET Apple SDK did not select the managed static registrar.");

        string manifest = Path.Combine(scratch, "Info.plist");
        var dict = ReadPlist(PathOf("_AppBundleManifestPath"), manifest);
        string? identifier = dict.Elements("key").FirstOrDefault(k => k.Value == "CFBundleIdentifier")
            ?.ElementsAfterSelf().FirstOrDefault()?.Value;
        if (string.IsNullOrEmpty(identifier))
            throw new InvalidDataException("The SDK-generated Info.plist is missing CFBundleIdentifier.");
        string? template = string.IsNullOrWhiteSpace(Property("_WindEntitlements")) ? null : PathOf("_WindEntitlements");
        string? entitlements = MergeEntitlements(template, Path.Combine(scratch, "Entitlements.plist"),
            Items("CustomEntitlements"), ApplicationId ?? identifier, profile);

        // Match macios LinkNativeCode's actual item groups. In particular the
        // SDK has already resolved XCFramework platform, variant and CPU here.
        var frameworks = new HashSet<string>(StringComparer.Ordinal);
        var weak = new HashSet<string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var published = Items("_FrameworkToPublish").Select(Library).ToHashSet(StringComparer.Ordinal);
        var provided = published.Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        void AddFramework(string name, bool isWeak)
        {
            // macios can derive a bare -framework from a binding or
            // [DllImport("@rpath/F.framework/F")]. Use the selected binary.
            if (provided.Contains(name)) return;
            if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
                throw new InvalidDataException($"Expected an Apple system framework name, got '{name}'.");
            (isWeak ? weak : frameworks).Add(name);
        }
        static string[] Words(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value)
                ? value.GetString()!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) : [];
        void AddFlags(IEnumerable<string> tokens)
        {
            using var arguments = tokens.GetEnumerator();
            while (arguments.MoveNext())
            {
                var flag = arguments.Current;
                if (flag is "-framework" or "-weak_framework" && arguments.MoveNext())
                    AddFramework(arguments.Current, flag == "-weak_framework");
                else if (flag is "-dead_strip" or "-ObjC" or "-all_load" ||
                    flag.StartsWith("-l", StringComparison.Ordinal) && flag.Length > 2 &&
                    flag.Skip(2).All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.' or '_'))
                    flags.Add(flag);
                else throw new NotSupportedException($"Unsupported Apple SDK linker flag: {flag}");
            }
        }
        var archives = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var row in Items("_NativeExecutableFrameworks").Concat(Items("_BindingLibraryFrameworks")))
        {
            if (Identity(row).EndsWith(".framework", StringComparison.OrdinalIgnoreCase))
                archives.TryAdd(Library(row), Flag(row, "ForceLoad"));
            else AddFramework(Identity(row), Flag(row, "IsWeak"));
        }
        // The SDK's symbol list belongs to ILC. WindAOT owns the final exports.
        AddFlags(Items("_MainLinkerFlags").Select(Identity).Where(flag => flag.StartsWith("-l", StringComparison.Ordinal)));
        AddFlags(Items("_AssemblyLinkerFlags").Concat(Items("LinkerArgument")).Select(Identity));
        foreach (string group in new[] { "_DynamicLibraryToPublish", "_ResolvedAppExtensionReferences" })
            if (Items(group).FirstOrDefault() is { ValueKind: JsonValueKind.Object } unsupported)
                throw new NotSupportedException($"The SDK project contains an unsupported embedded product: {Identity(unsupported)}.");

        static string Library(JsonElement row)
        {
            string path = FullPath(row);
            return path.EndsWith(".framework", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(path, Path.GetFileNameWithoutExtension(path)) : path;
        }
        foreach (var row in Items("_XamarinMainLibraries").Concat(Items("_MainLinkWith"))
                     .Concat(Items("_BindingLibraryLinkWith")).Concat(Items("_NativeReferences")))
        {
            string file = Library(row);
            archives[file] = archives.GetValueOrDefault(file) || Flag(row, "ForceLoad");
            foreach (var name in Words(row, "Frameworks")) AddFramework(name, false);
            foreach (var name in Words(row, "WeakFrameworks")) AddFramework(name, true);
            AddFlags(Words(row, "LinkerFlags"));
        }
        var embedded = new List<AppleSdkFramework>();
        var libraries = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var (file, force) in archives)
        {
            var layout = AppleSdkFramework.Layout.Resolve(file, profile);
            if (layout != null && (Directory.Exists(Path.Combine(PathOf("_SdkRoot"), "System", "Library", "Frameworks", layout.Name + ".framework"))
                || profile.System == TargetSystem.MacCatalyst && Directory.Exists(Path.Combine(PathOf("_SdkRoot"), "System", "iOSSupport", "System", "Library", "Frameworks", layout.Name + ".framework"))))
                throw new InvalidDataException($"Native reference shadows an SDK framework: {layout.Name}.");
            var data = File.ReadAllBytes(layout?.Executable ?? file);
            var slice = AppleStaticArchive.SelectSlice(data, file, profile);
            if (slice.StartsWith("!<arch>\n"u8))
            {
                string path = file;
                if (slice.Length != data.Length)
                {
                    path = Path.Combine(scratch, $"slice-{libraries.Count}.a");
                    File.WriteAllBytes(path, slice);
                }
                libraries.Add(path, force);
            }
            else if (layout != null && published.Contains(file))
                embedded.Add(AppleSdkFramework.Capture(layout, slice, scratch, profile, PathOf("_SdkRoot")));
            else throw new NotSupportedException($"Expected a static archive or a framework selected for embedding: {file}.");
        }
        foreach (string file in published)
            if (!archives.ContainsKey(file))
                throw new NotSupportedException($"Cannot embed an unlinked Apple framework: {file}.");
        AppleSdkFramework.Prepare(embedded, profile);
        weak.ExceptWith(frameworks);
        var sources = Items("_CompileNativeExecutableFile").Select(FullPath).ToArray();
        if (sources.Length == 0 || sources.Any(file => Path.GetExtension(file) is not (".mm" or ".m")))
            throw new InvalidDataException("Expected Apple SDK Objective-C application and registrar sources.");
        string bundle = PathOf("AppBundleDir");
        // Xamarin.Shared.Sdk.targets adds IL2008 to NoWarn for descriptors
        // emitted by custom linker steps before conditional types disappear.
        // Scope that exemption to those items, keeping project diagnostics.
        bool ignoreMissing = Property("NoWarn").Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Contains("IL2008", StringComparer.OrdinalIgnoreCase);
        var generated = Items("_TrimmerRootDescriptorFromCustomLinkerSteps").Select(FullPath)
            .ToHashSet(StringComparer.Ordinal);
        return new AppleSdkInput
        {
            Main = input, References = references,
            // Read the final items, including the descriptors produced by the
            // managed linker steps, just as Microsoft.NETCore.Native.targets does.
            RuntimeDirectivePaths = Items("RdXmlFile").Select(FullPath).Distinct(StringComparer.Ordinal).ToArray(),
            Descriptors = Items("TrimmerRootDescriptor").Select(FullPath).Distinct(StringComparer.Ordinal)
                .Select(path => new TrimmingDescriptorFile(path)
                {
                    SuppressMissingTypeWarnings = ignoreMissing && generated.Contains(path)
                }).OrderBy(d => d.SuppressMissingTypeWarnings).ToArray(),
            Exports = references.Select(path => Path.GetFileNameWithoutExtension(path)).ToArray(),
            DirectPInvokes = Items("DirectPInvoke").Select(Identity).Append("__Internal").Distinct().ToArray(),
            SdkVersion = sdk, Minimum = minimum, InfoPlist = manifest, BundleIdentifier = identifier,
            RuntimeProperties = properties, Features = features,
            Entitlements = entitlements, HasSigningSettings = Property("_WindHasSigningSettings") == "true",
            Frameworks = frameworks.ToArray(), WeakFrameworks = weak.Order(StringComparer.Ordinal).ToArray(),
            NativeSources = sources, Include = PathOf("_XamarinIncludeDirectory"),
            NativeDirectory = PathOf("_XamarinNativeLibraryDirectory"),
            Archives = libraries, Embedded = embedded.ToArray(), LinkerFlags = flags.ToArray(),
            Resources = profile.Apple!.MacBundle ? Path.Combine(bundle, "Contents", "Resources") : bundle
        };
    }
}

internal sealed class AppleSdkInput
{
    internal required string Main { get; init; }
    internal required string[] References { get; init; }
    internal required string[] RuntimeDirectivePaths { get; init; }
    internal required TrimmingDescriptorFile[] Descriptors { get; init; }
    internal required string[] Exports { get; init; }
    internal required string[] DirectPInvokes { get; init; }
    internal required string SdkVersion { get; init; }
    internal string? Entitlements { get; init; }
    internal bool HasSigningSettings { get; init; }
    internal required string Minimum { get; init; }
    internal required string InfoPlist { get; init; }
    internal required string BundleIdentifier { get; init; }
    internal required string[] Frameworks { get; init; }
    internal required string[] WeakFrameworks { get; init; }
    internal required string[] LinkerFlags { get; init; }
    internal required Dictionary<string, string> RuntimeProperties { get; init; }
    internal required Dictionary<string, bool> Features { get; init; }
    internal required string[] NativeSources { get; init; }
    internal required string Include { get; init; }
    internal required string NativeDirectory { get; init; }
    internal required Dictionary<string, bool> Archives { get; init; }
    internal required AppleSdkFramework[] Embedded { get; init; }
    internal required string Resources { get; init; }

    internal void ValidateFrameworks(TargetProfile profile, AppleExport app)
    {
        var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { app.Identifier ?? BundleIdentifier };
        foreach (var framework in Embedded)
        {
            if (!identifiers.Add(framework.Identifier))
                throw new InvalidDataException($"Duplicate Apple bundle identifier: {framework.Identifier}.");
            if (framework.Minimum > AppleTarget.VersionNumber(profile.MinOS!, "--min-os"))
                throw new InvalidDataException($"{framework.Name}.framework requires --min-os {framework.Minimum} or later.");
            if (app.Frameworks.Concat(WeakFrameworks).Contains(framework.Name, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"Embedded framework shadows a system framework: {framework.Name}.");
        }
    }

    internal void Write(string projectDirectory)
    {
        string sdk = Directory.CreateDirectory(Path.Combine(projectDirectory, "apple-sdk")).FullName;
        string native = Directory.CreateDirectory(Path.Combine(sdk, "native")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "templates", "AppleSdk.cmake"), Path.Combine(sdk, "AppleSdk.cmake"));
        File.WriteAllLines(Path.Combine(sdk, "weak-frameworks.txt"), WeakFrameworks);
        File.WriteAllLines(Path.Combine(sdk, "linker-flags.txt"), LinkerFlags);
        string license = Path.GetFullPath("../../../LICENSE", NativeDirectory);
        if (File.Exists(license))
        {
            File.Copy(license, Path.Combine(sdk, "LICENSE"));
            string licenses = Directory.CreateDirectory(Path.Combine(projectDirectory, "runfiles", "licenses")).FullName;
            File.Copy(license, Path.Combine(licenses, "macios.txt"));
        }
        foreach (string file in NativeSources)
            File.Copy(file, Path.Combine(native, Path.GetFileName(file)));
        foreach (string dir in NativeSources.Select(path => Path.GetDirectoryName(path)!).Distinct())
            foreach (string file in Directory.EnumerateFiles(dir, "*.h"))
                File.Copy(file, Path.Combine(native, Path.GetFileName(file)));
        string headers = Directory.CreateDirectory(Path.Combine(native, "xamarin")).FullName;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Include, "xamarin"), "*.h"))
            File.Copy(file, Path.Combine(headers, Path.GetFileName(file)));
        if (Embedded.Length != 0)
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "templates", "AppleSdkEmbed.cmake"), Path.Combine(sdk, "AppleSdkEmbed.cmake"));
            File.WriteAllLines(Path.Combine(sdk, "embedded.txt"), Embedded.Select(f => f.Write(sdk)));
        }
        int index = 0;
        foreach (var (file, force) in Archives)
        {
            string dir = Directory.CreateDirectory(Path.Combine(sdk, "libraries")).FullName;
            File.Copy(file, Path.Combine(dir, (force ? "force-" : "archive-") + index++ + ".a"));
        }
        if (!Directory.Exists(Resources)) return;
        var enumeration = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (string source in Directory.EnumerateFiles(Resources, "*", enumeration))
        {
            string relative = Path.GetRelativePath(Resources, source);
            if (relative is "Info.plist" or "PkgInfo" or "embedded.mobileprovision") continue;
            if (relative.IndexOfAny([';', '$', '\\', '"', '\n', '\r']) >= 0)
                throw new InvalidDataException($"Unsupported Apple bundle resource name: {relative}");
            string output = Path.Combine(projectDirectory, "runfiles", relative);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.Copy(source, output);
        }
    }
}
