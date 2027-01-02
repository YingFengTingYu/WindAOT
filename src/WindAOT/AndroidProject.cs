using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Dn2Cpp;

namespace WindAOT;

// One module and one set of runfiles. Each ABI has its own compilation,
// implementation pack, generated sources, manifest and native build directory.
internal sealed class AndroidProject
{
    private const int DefaultSdk = 36;
    internal const string LegacyRevision = "16.1.4479499";
    private bool Legacy => _ndk == LegacyRevision;
    internal bool UsesPrivatePacks => Profiles.Any(p => p.UsesPrivateAndroidPack);

    internal static void ValidateToolchain(TargetProfile profile, bool legacy)
    {
        if (legacy && profile.Cpu == TargetCpu.RiscV64)
            throw new NotSupportedException("Android riscv64 requires an NDK with the API 35 riscv64 sysroot, such as r27d. NDK r16b cannot target it.");
        if (!legacy && profile.UsesPrivateAndroidPack && profile.Cpu != TargetCpu.RiscV64)
            throw new NotSupportedException($"The historical {profile.Abi} ABI requires --ndk-version {LegacyRevision}, " +
                "a matching experimental BCL and PAL. There is no official .NET 11 implementation pack for this target.");
        if (legacy && (profile.System != TargetSystem.Android ||
                profile.AndroidApi is < 16 or > 27 or 20 or 25))
            throw new NotSupportedException("Android NDK r16b requires an installed native API level " +
                "(16-19, 21-24 or 26-27, starting at 21 for 64-bit ABIs). API aliases are not accepted.");
    }

    private readonly int _compile, _target;
    private readonly string _id, _ndk;
    internal TargetProfile[] Profiles { get; }
    internal int CompileSdk => _compile;

    internal AndroidProject(string? architecture, string? abi, string? minimum,
        string? compile, string? target, string? id, string? ndk, string? pack)
    {
        string[] abis = abi != null ? abi.Split(',') : architecture != null
            ? [TargetProfile.Resolve("android", architecture, null, minimum).Abi]
            : ["armeabi-v7a", "arm64-v8a", "x86", "x86_64"];
        if (abis.Length != abis.Distinct(StringComparer.Ordinal).Count())
            throw new ArgumentException("Each Android ABI can be exported only once.");
        _ndk = ndk ?? "27.3.13750724";
        Profiles = abis.Select(name => TargetProfile.Resolve("android", architecture, name, minimum)).ToArray();
        foreach (var profile in Profiles)
            ValidateToolchain(profile, Legacy);
        if (Profiles.Any(p => p.AndroidApi != Profiles[0].AndroidApi))
            throw new ArgumentException("Specify a common --min-os of 35 or later when combining riscv64 with other Android ABIs.");
        if (pack != null && abis.Length != 1 && !RuntimePack.IsBundle(pack) && !(UsesPrivatePacks && Profiles.All(p => p.UsesPrivateAndroidPack)))
            throw new ArgumentException("A raw --runtime-pack needs a single Android ABI. Use a multi-target runtime bundle.");
        if (UsesPrivatePacks && pack == null)
            throw new ArgumentException("Select a runtime bundle containing each requested experimental Android ABI.");

        _compile = compile == null ? DefaultSdk : Sdk(compile);
        _target = target == null ? Math.Min(_compile, DefaultSdk) : Sdk(target);
        if (_target < Profiles[0].AndroidApi || _target > _compile)
            throw new ArgumentException("Use --min-os <= --target-sdk <= --compile-sdk.");
        _id = id ?? "org.windaot.app";
        if (!_id.Contains('.') || _id.Length > 255 ||
            _id.Split('.').Any(s => s.Length == 0 || !char.IsAsciiLetter(s[0]) ||
                s.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
            throw new ArgumentException("Use a dotted Android --application-id, for example org.example.app.");
        if (!Version.TryParse(_ndk, out var revision) || (!Legacy && revision.Major < 27) || revision.Build < 0 ||
            revision.Revision != -1 || revision.ToString() != _ndk)
            throw new ArgumentException("Use Android NDK r16b (16.1.4479499) or a stable --ndk-version from r27 or later, for example 27.3.13750724.");
    }

    private static int Sdk(string text)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int api) ||
            api is < 1 or > 999 || text != api.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("Android SDK levels must be positive decimal integers.");
        return api;
    }

    internal int Export(Arguments options, Func<Arguments, Inputs, int> compile)
    {
        string output = options.Output!;
        string stage = Path.Combine(Path.GetDirectoryName(output)!, ".windaot-" + Guid.NewGuid().ToString("N"));
        var jobs = Profiles.Select(profile => options.ForAndroidAbi(profile, stage)).ToArray();
        // Validate the entire selection before starting the first conversion.
        var inputs = jobs.Select(Inputs.Resolve).ToArray();
        foreach (var input in inputs.Skip(1))
        {
            var first = inputs[0].Framework;
            var next = input.Framework;
            if (next.Origin != first.Origin || next.Flavor != first.Flavor || next.BaseVersion != first.BaseVersion ||
                next.ExternalSource != first.ExternalSource || next.ManifestSha256 != first.ManifestSha256)
                throw new InvalidDataException("Android ABIs must use the same framework source, version and manifest.");
            if (input.Main.Sha256 != inputs[0].Main.Sha256 ||
                !input.Libraries.Select(x => x.Sha256).SequenceEqual(inputs[0].Libraries.Select(x => x.Sha256)))
                throw new InvalidDataException("Android ABIs resolved different managed application inputs.");
        }
        Directory.CreateDirectory(stage);
        try
        {
            for (int i = 0; i < jobs.Length; ++i)
            {
                int result = compile(jobs[i], inputs[i]);
                if (result != 0) return result;
            }
            Write(stage, options, inputs);
            Staging.Publish(stage, output);
            Console.WriteLine($"Android Studio project: {output}");
            return 0;
        }
        finally
        {
            Staging.Clean(stage);
        }
    }

    private IEnumerable<(string Path, string Relative)> Templates(string root, bool library)
    {
        string template = Path.Combine(root, "android");
        if (Legacy)
        {
            const string wrapper = "gradle/wrapper/gradle-wrapper.properties";
            yield return (Path.Combine(template, wrapper), wrapper);
            string host = library ? Path.Combine(root, "android-library") : template;
            string source = Path.Combine(host, library ? "library" : "app", "src");
            foreach (var path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
                yield return (path, Path.GetRelativePath(host, path));
            template = Path.Combine(root, "android-legacy");
        }
        else if (library)
        {
            // Both modules use the same ABI/API checks and Gradle distribution.
            foreach (string file in new[] { "CMakeLists.txt", "gradle/wrapper/gradle-wrapper.properties" })
                yield return (Path.Combine(template, file), file);
            template = Path.Combine(root, "android-library");
        }
        foreach (string path in Directory.EnumerateFiles(template, "*", SearchOption.AllDirectories))
            yield return (path, Path.GetRelativePath(template, path));
    }

    // The console and window hosts share this manifest, including on NDK r16b
    // console exports. SDK captures and external library hosts own their manifests.
    private static void WriteHostManifest(string stage, Arguments options)
    {
        string path = Path.Combine(stage, "app", "src", "main", "AndroidManifest.xml");
        var manifest = XElement.Load(path);
        XNamespace android = "http://schemas.android.com/apk/res/android";
        var application = manifest.Element("application")!;
        if (options.AndroidWindow)
        {
            var activity = application.Elements("activity").Single();
            activity.SetAttributeValue(android + "name", "org.windaot.host.WindowActivity");
            activity.SetAttributeValue(android + "windowSoftInputMode", "adjustResize");
        }
        foreach (string permission in options.AndroidPermissions)
            application.AddBeforeSelf(new XElement("uses-permission", new XAttribute(android + "name", permission)));
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        manifest.Save(writer);
    }

    private void Write(string stage, Arguments options, Inputs[] inputs)
    {
        string root = Path.Combine(AppContext.BaseDirectory, "templates");
        string? library = options.AndroidLibrary;
        string app = library ?? Project.ApplicationName(options.Input);
        if (options.Sdk is { } sdk)
        {
            // The SDK owns the Java wrappers, binary resource IDs and manifest.
            // Neither the standalone Java host nor the AAR template participates.
            sdk.WriteCapture(Path.Combine(stage, "capture"));
            WriteMetadata(stage, options, inputs, app, library);
            var project = new ProjectFiles();
            project.Add(Path.Combine(root, "android-sdk"), "");
            project.Add(stage, "");
            project.Write(stage, null);
            return;
        }
        string assets = (library == null ? "app" : "library") + "/src/main/assets/windaot";
        string abis = string.Join(',', Profiles.Select(p => p.Abi));
        string[] jars = Profiles.Select(p => Path.Combine(stage, "native", p.Abi!, "pal", AndroidPackPal.CryptoJar))
            .Where(File.Exists).ToArray();
        if (jars.Length != 0 && (jars.Length != inputs.Length ||
            jars.Select(f => AndroidPackPal.JavaIdentity(File.ReadAllBytes(f))).Distinct(StringComparer.Ordinal).Count() != 1))
            throw new InvalidDataException("All Android ABIs must supply the same cryptography Java classes.");
        string cryptoLoad = jars.Length == 0 ? "" : "System.loadLibrary(\"System.Security.Cryptography.Native.Android\");";
        string cryptoDependency = jars.Length == 0 ? "" :
            $"dependencies {{ implementation files('../native/{Profiles[0].Abi}/pal/{AndroidPackPal.CryptoJar}') }}";
        string entryTemplate = options.Activity == null ? "entry-console.md" : "entry-activity.md";
        string instructions = library == null ? File.ReadAllText(Path.Combine(root, entryTemplate)).TrimEnd() : "";
        if (options.AndroidWindow)
            instructions += "\n\n" + File.ReadAllText(Path.Combine(root, "entry-window.md")).TrimEnd();
        foreach (var (path, relative) in Templates(root, library != null))
        {
            if (options.Activity != null && relative.Replace('\\', '/').StartsWith("app/src/", StringComparison.Ordinal))
                continue;
            string destination = Path.Combine(stage, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            string contents = File.ReadAllText(path)
                .Replace("@CRYPTO_LOAD@", cryptoLoad)
                .Replace("@CRYPTO_DEPENDENCY@", cryptoDependency)
                .Replace("@HOST_INSTRUCTIONS@", instructions)
                .Replace("@LEGACY_MODULE@", library == null ? "app" : "library")
                .Replace("@VERSION_CONFIG@", options.Activity == null ? "versionCode = 1\n        versionName = '1.0'" : "// Supplied by the SDK manifest.")
                .Replace("@JNI_PACKAGING@", options.Activity?.ExtractNativeLibs is bool extract
                    ? "useLegacyPackaging = " + (extract ? "true" : "false") : "// Use AGP packaging defaults.")
                .Replace("@APPLICATION_ID@", _id).Replace("@APP_NAME@", app)
                .Replace("@MIN_SDK@", Profiles[0].MinOS).Replace("@ABIS@", abis)
                .Replace("@COMPILE_SDK@", _compile.ToString(CultureInfo.InvariantCulture))
                .Replace("@TARGET_SDK@", _target.ToString(CultureInfo.InvariantCulture))
                .Replace("@NDK_VERSION@", _ndk);
            using var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var text = new StreamWriter(file);
            text.Write(contents);
        }
        if (options.Activity != null)
            AndroidActivityHost.Write(options.Activity, root, stage, cryptoLoad);
        else if (options.AndroidWindow || options.AndroidPermissions.Count != 0)
        {
            WriteHostManifest(stage, options);
            if (options.AndroidWindow)
                AndroidWindowHost.Write(options.AndroidPermissions, root, stage, cryptoLoad);
        }
        // A raw JSON resource keeps user strings out of Java and Gradle source.
        // The resource is shared by every ABI and cannot be changed by an Intent.
        if (options.AndroidArguments.Count != 0)
        {
            using var resource = File.Create(Path.Combine(stage, "app/src/main/res/raw/windaot_arguments.json"));
            using var arguments = new Utf8JsonWriter(resource);
            arguments.WriteStartArray();
            foreach (string arg in options.AndroidArguments) arguments.WriteStringValue(arg);
            arguments.WriteEndArray();
        }
        WriteMetadata(stage, options, inputs, app, library);
        var files = new ProjectFiles();
        string payload = Path.Combine(AppContext.BaseDirectory, "windaot-runtime.zip");
        using var runtime = File.Exists(payload) ? ZipFile.OpenRead(payload) : null;
        files.AddRuntime(runtime, options.InvariantGlobalization, assets);
        if (!options.InvariantGlobalization || Legacy || UsesPrivatePacks || inputs[0].Framework.Bundled)
            files.AddPackNotices(inputs.Select(input => input.Framework), assets);
        foreach (string entry in options.Content)
            files.Add(entry, assets + "/" + Path.GetFileName(Path.TrimEndingDirectorySeparator(entry)));
        files.Add(stage, "");
        files.Write(stage, null);
    }

    private void WriteMetadata(string stage, Arguments options, Inputs[] inputs, string app, string? library)
    {
        using (var stream = File.Create(Path.Combine(stage, "windaot.json")))
        {
            using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            json.WriteStartObject();
            json.WriteString("generator", "WindAOT with dn2cpp");
            json.WriteString("version", Program.Version);
            json.WriteString("platform", "android");
            json.WriteString(library == null ? "app" : "library", app);
            json.WriteString("inputSha256", inputs[0].Main.Sha256);
            if (library == null || options.Sdk != null) json.WriteString("applicationId", _id);
            if (options.Sdk is { } sdk)
            {
                json.WriteString("androidSdk", "capture/capture.json");
                json.WriteString("typeMapEntryAssembly", sdk.TypeMapEntry);
                json.WriteString("managedAssembly", sdk.Assembly);
            }
            if (options.AndroidWindow)
            {
                json.WriteStartObject("window");
                json.WriteNumber("abiVersion", 1);
                ReportJson.Strings(json, "permissions", options.AndroidPermissions);
                json.WriteEndObject();
            }
            else if (options.AndroidPermissions.Count != 0)
                ReportJson.Strings(json, "permissions", options.AndroidPermissions);
            if (options.Activity is { } activity)
            {
                json.WriteStartObject("activity");
                json.WriteString("managedType", activity.TypeName);
                json.WriteString("javaClass", activity.JavaClass);
                json.WriteString("mvid", activity.ModuleVersionId);
                json.WriteString("originalPackage", activity.PackageName);
                json.WriteNumber("minSdk", activity.MinSdk);
                json.WriteNumber("targetSdk", activity.TargetSdk);
                json.WriteStartObject("lifecycle");
                foreach (var callback in activity.Lifecycle)
                    json.WriteNumber(callback.JavaName, callback.Code);
                json.WriteEndObject();
                json.WriteStartObject("layouts");
                foreach (var (id, name) in activity.Layouts.OrderBy(p => p.Key))
                    json.WriteString($"0x{id:x8}", name);
                json.WriteEndObject();
                json.WriteEndObject();
            }
            if (library == null)
            {
                json.WriteStartArray("arguments");
                foreach (string arg in options.AndroidArguments) json.WriteStringValue(arg);
                json.WriteEndArray();
            }
            json.WriteNumber("minSdk", Profiles[0].AndroidApi);
            if (library == null || options.Sdk != null) json.WriteNumber("targetSdk", _target);
            json.WriteNumber("compileSdk", _compile);
            json.WriteString("ndkVersion", _ndk);
            json.WriteStartArray("targets");
            for (int i = 0; i < Profiles.Length; ++i)
            {
                json.WriteStartObject();
                ReportJson.Target(json, Profiles[i]);
                json.WriteString("manifest", $"native/{Profiles[i].Abi}/windaot.json");
                json.WriteString("framework", inputs[i].Framework.Version);
                json.WriteString("flavor", inputs[i].Framework.Flavor);
                json.WriteString("origin", inputs[i].Framework.Origin);
                json.WriteString("managedSha256", inputs[i].Framework.ManagedSha256);
                json.WriteString("coreLibSha256", inputs[i].Framework.CoreLibSha256);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            json.Flush();
            stream.WriteByte((byte)'\n');
        }
    }
}
