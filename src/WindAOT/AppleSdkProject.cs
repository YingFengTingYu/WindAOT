using System.Diagnostics;
using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

// The macios SDK is the authority for application projections, generated
// callbacks and resources. Its trimmed framework is never a WindAOT BCL.
internal sealed record AppleSdkProject(string FileName, string Configuration = "Release", string? TargetFramework = null,
    bool? Invariant = null, bool? Predefined = null)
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
        if (TargetFramework != null && (!TargetFramework.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || (TargetFramework.Length != prefix.Length && !Version.TryParse(TargetFramework[prefix.Length..], out _))))
            throw new ArgumentException($"Select a {prefix} project framework with --apple-tfm.");

        // macios computes resource destinations relative to the real project
        // location. /var and /tmp are symlinks on macOS. Mixing a physical
        // base and a logical intermediate path can misplace bundle resources.
        scratch = PhysicalDirectory(scratch);
        string project = PhysicalDirectory(Path.GetDirectoryName(FileName)!);
        string targets = Path.Combine(AppContext.BaseDirectory, "templates", "AppleSdk.targets");
        string report = Path.Combine(scratch, "msbuild.json");
        if (new[] { FileName, targets, scratch }.Any(path => path.IndexOfAny([';', ',', '%']) >= 0))
            throw new ArgumentException("Use project, tool and temporary paths without MSBuild list or escape characters.");
        var build = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, WorkingDirectory = project,
            ArgumentList =
            {
                "msbuild", Path.Combine(project, Path.GetFileName(FileName)), "-nologo", "-m:1", "-restore", "-target:Build",
                verbose ? "-v:normal" : "-v:minimal",
                "-p:ArtifactsPath=" + Path.Combine(scratch, "artifacts"), "-p:BuildInParallel=false",
                "-p:Configuration=" + Configuration, "-p:RuntimeIdentifier=" + rid,
                "-p:PublishAot=true", "-p:_IsPublishing=true", "-p:Registrar=managed-static",
                "-p:EnableCodeSigning=false", "-p:CodesignRequireProvisioningProfile=false",
                // Let ILLink perform the managed rewrite. Leave dlopen/class
                // lookup to the SDK IL instead of the ILC-specific inliner.
                "-p:PrepareAssemblies=false", "-p:PostProcessAssemblies=false",
                "-p:InlineDlfcnMethods=", "-p:InlineClassGetHandle=",
                "-p:CustomAfterMicrosoftCommonTargets=" + targets,
                "-p:CreateAppBundleDependsOn=WindAOTAppleCapture",
                "-getResultOutputFile:" + report,
                "-getProperty:TargetFramework,TargetFrameworkVersion,TargetPlatformIdentifier,RuntimeIdentifier,OutputType," +
                    "_XamarinRuntime,_XamarinNativeLibraryDirectory,_XamarinIncludeDirectory,_MinimumOSVersion,_SdkVersion," +
                    "_AppBundleManifestPath,AppBundleDir,ProjectRuntimeConfigFilePath",
                "-getItem:IlcReference,IlcCompileInput,RuntimeHostConfigurationOption,DirectPInvoke,_CompileNativeExecutableFile," +
                    "_LinkerFrameworks,_MainLinkWith,_BindingLibraryLinkWith,_BindingLibraryFrameworks,_AssemblyLinkerFlags," +
                    "_DynamicLibraryToPublish,_FrameworkToPublish,_ResolvedAppExtensionReferences,NativeReference"
            }
        };
        if (TargetFramework != null) build.ArgumentList.Add("-p:TargetFramework=" + TargetFramework);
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

    private static void Execute(ProcessStartInfo start, string error)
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

    private static AppleSdkInput Read(JsonElement report, string scratch, string project, TargetProfile profile, string rid)
    {
        string Property(string key) => report.GetProperty("Properties").GetProperty(key).GetString()!;
        string PathOf(string key) => Path.GetFullPath(Property(key), project);
        JsonElement.ArrayEnumerator Items(string key) => report.GetProperty("Items").GetProperty(key).EnumerateArray();
        static string Item(JsonElement row, string name) => row.GetProperty(name).GetString()!;
        static string Identity(JsonElement row) => Item(row, "Identity");
        static string FullPath(JsonElement row) => Item(row, "FullPath");
        static bool Flag(JsonElement row, string key) =>
            row.TryGetProperty(key, out var raw) && string.Equals(raw.GetString(), "true", StringComparison.OrdinalIgnoreCase);
        if (Property("TargetFrameworkVersion") != "v11.0" ||
            !profile.Platform.Equals(Property("TargetPlatformIdentifier"), StringComparison.OrdinalIgnoreCase) ||
            Property("RuntimeIdentifier") != rid || Property("_XamarinRuntime") != "NativeAOT" ||
            Property("OutputType") is not ("Exe" or "WinExe") || Items("IlcCompileInput").ToArray() is not [var main])
            throw new InvalidDataException($"Expected one net11.0-{profile.Platform} executable for {rid}. Use --apple-tfm for multi-target projects.");
        string sdk = Property("_SdkVersion");
        if (profile.Apple!.SdkVersion is { } requested &&
            AppleTarget.VersionNumber(requested, "--apple-sdk") != AppleTarget.VersionNumber(sdk, "SDK version"))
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
        if (properties.GetValueOrDefault("ObjCRuntime.Runtime.IsManagedStaticRegistrar") != "true")
            throw new InvalidDataException("The .NET Apple SDK did not select the managed static registrar.");

        string manifest = Path.Combine(scratch, "Info.plist");
        Execute(new ProcessStartInfo("/usr/bin/plutil")
        {
            UseShellExecute = false,
            ArgumentList = { "-convert", "xml1", "-o", manifest, PathOf("_AppBundleManifestPath") }
        }, "Cannot read the SDK-generated Info.plist.");
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null };
        using var reader = System.Xml.XmlReader.Create(manifest, settings);
        var dict = System.Xml.Linq.XDocument.Load(reader).Root?.Element("dict");
        string? identifier = dict?.Elements("key").FirstOrDefault(k => k.Value == "CFBundleIdentifier")
            ?.ElementsAfterSelf().FirstOrDefault()?.Value;
        if (string.IsNullOrEmpty(identifier))
            throw new InvalidDataException("The SDK-generated Info.plist is missing CFBundleIdentifier.");

        var frameworks = new HashSet<string>(StringComparer.Ordinal) { "Security", "Foundation" };
        if (profile.System == TargetSystem.IOS) frameworks.Add("CFNetwork");
        var weak = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in Items("_LinkerFrameworks").Concat(Items("_BindingLibraryFrameworks")))
        {
            string name = Identity(row);
            if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
                throw new InvalidDataException($"Expected an Apple system framework name, got '{name}'.");
            (Flag(row, "IsWeak") ? weak : frameworks).Add(name);
        }
        weak.ExceptWith(frameworks);
        foreach (string group in new[] { "_DynamicLibraryToPublish", "_FrameworkToPublish", "_ResolvedAppExtensionReferences" })
            if (Items(group).FirstOrDefault() is { ValueKind: JsonValueKind.Object } unsupported)
                throw new NotSupportedException($"The SDK project contains an unsupported embedded product: {Identity(unsupported)}.");
        foreach (var flag in Items("_AssemblyLinkerFlags").Select(Identity))
            if (flag != "-dead_strip") throw new NotSupportedException($"Unsupported Apple SDK linker flag: {flag}");
        var archives = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var row in Items("_MainLinkWith").Concat(Items("_BindingLibraryLinkWith")).Concat(Items("NativeReference")))
        {
            string file = FullPath(row);
            if (!file.EndsWith(".a", StringComparison.Ordinal) || !File.Exists(file))
                throw new NotSupportedException($"Expected a static Apple SDK native reference, got '{Identity(row)}'.");
            archives[file] = archives.GetValueOrDefault(file) || Flag(row, "ForceLoad");
        }
        var sources = Items("_CompileNativeExecutableFile").Select(FullPath).ToArray();
        if (sources.Length == 0 || sources.Any(file => Path.GetExtension(file) is not (".mm" or ".m")))
            throw new InvalidDataException("Expected Apple SDK Objective-C application and registrar sources.");
        string bundle = PathOf("AppBundleDir");
        return new AppleSdkInput
        {
            Main = input, References = references,
            Exports = references.Select(path => Path.GetFileNameWithoutExtension(path)).ToArray(),
            DirectPInvokes = Items("DirectPInvoke").Select(Identity).Append("__Internal").Distinct().ToArray(),
            Minimum = minimum, InfoPlist = manifest, BundleIdentifier = identifier, RuntimeProperties = properties,
            Frameworks = frameworks.ToArray(), WeakFrameworks = weak.Order(StringComparer.Ordinal).ToArray(),
            NativeSources = sources, Include = PathOf("_XamarinIncludeDirectory"),
            NativeDirectory = PathOf("_XamarinNativeLibraryDirectory"), Archives = archives,
            Resources = profile.System == TargetSystem.MacOS ? Path.Combine(bundle, "Contents", "Resources") : bundle
        };
    }
}

internal sealed class AppleSdkInput
{
    internal required string Main { get; init; }
    internal required string[] References { get; init; }
    internal required string[] Exports { get; init; }
    internal required string[] DirectPInvokes { get; init; }
    internal required string Minimum { get; init; }
    internal required string InfoPlist { get; init; }
    internal required string BundleIdentifier { get; init; }
    internal required string[] Frameworks { get; init; }
    internal required string[] WeakFrameworks { get; init; }
    internal required Dictionary<string, string> RuntimeProperties { get; init; }
    internal required string[] NativeSources { get; init; }
    internal required string Include { get; init; }
    internal required string NativeDirectory { get; init; }
    internal required Dictionary<string, bool> Archives { get; init; }
    internal required string Resources { get; init; }

    internal void Write(string projectDirectory)
    {
        string sdk = Directory.CreateDirectory(Path.Combine(projectDirectory, "apple-sdk")).FullName;
        string native = Directory.CreateDirectory(Path.Combine(sdk, "native")).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, "templates", "AppleSdk.cmake"), Path.Combine(sdk, "AppleSdk.cmake"));
        File.WriteAllLines(Path.Combine(sdk, "weak-frameworks.txt"), WeakFrameworks);
        File.Copy(Path.Combine(NativeDirectory, "libxamarin-dotnet-nativeaot.a"), Path.Combine(sdk, "libxamarin.a"));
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
