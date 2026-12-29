using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

// One application and one set of runfiles. Each ABI has its own compilation,
// implementation pack, generated sources, manifest and native build directory.
internal sealed class AndroidProject
{
    private const string Assets = "app/src/main/assets/windaot";
    private const int DefaultSdk = 36;
    private readonly int _compile, _target;
    private readonly string _id, _ndk;
    internal TargetProfile[] Profiles { get; }
    internal int CompileSdk => _compile;

    internal AndroidProject(string? architecture, string? abi, string? minimum,
        string? compile, string? target, string? id, string? ndk, bool explicitPack)
    {
        string[] abis = abi != null ? abi.Split(',') : architecture != null
            ? [TargetProfile.Resolve("android", architecture, null, minimum).Abi]
            : ["armeabi-v7a", "arm64-v8a", "x86", "x86_64"];
        if (abis.Length != abis.Distinct(StringComparer.Ordinal).Count())
            throw new ArgumentException("Each Android ABI can be exported only once.");
        if (explicitPack && abis.Length != 1)
            throw new ArgumentException("--runtime-pack needs a single Android ABI. Use installed packs for multi-ABI projects.");
        Profiles = abis.Select(name => TargetProfile.Resolve("android", architecture, name, minimum)).ToArray();
        foreach (var profile in Profiles)
            if (profile.Experimental)
                throw new NotSupportedException($"Build historical ABI '{profile.Abi}' separately with an experimental toolchain and BCL.");

        _compile = compile == null ? DefaultSdk : Sdk(compile);
        _target = target == null ? Math.Min(_compile, DefaultSdk) : Sdk(target);
        if (_target < Profiles[0].AndroidApi || _target > _compile)
            throw new ArgumentException("Use --min-os <= --target-sdk <= --compile-sdk.");
        _id = id ?? "org.windaot.app";
        if (!_id.Contains('.') || _id.Length > 255 ||
            _id.Split('.').Any(s => s.Length == 0 || !char.IsAsciiLetter(s[0]) ||
                s.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')))
            throw new ArgumentException("Use a dotted Android --application-id, for example org.example.app.");
        _ndk = ndk ?? "27.3.13750724";
        if (!Version.TryParse(_ndk, out var revision) || revision.Major < 27 || revision.Build < 0 ||
            revision.Revision != -1 || revision.ToString() != _ndk)
            throw new ArgumentException("Use a stable --ndk-version from r27 or later, for example 27.3.13750724.");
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

    private void Write(string stage, Arguments options, Inputs[] inputs)
    {
        string template = Path.Combine(AppContext.BaseDirectory, "templates", "android");
        string app = Project.ApplicationName(options.Input);
        string abis = string.Join(',', Profiles.Select(p => p.Abi));
        string root = Path.GetDirectoryName(template)!;
        string entryTemplate = options.Activity == null ? "entry-console.md" : "entry-activity.md";
        string instructions = File.ReadAllText(Path.Combine(root, entryTemplate)).TrimEnd();
        if (options.AndroidWindow)
            instructions += "\n\n" + File.ReadAllText(Path.Combine(root, "entry-window.md")).TrimEnd();
        foreach (string path in Directory.EnumerateFiles(template, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(template, path);
            if (options.Activity != null && relative.Replace('\\', '/').StartsWith("app/src/", StringComparison.Ordinal))
                continue;
            string destination = Path.Combine(stage, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            string contents = File.ReadAllText(path)
                .Replace("@HOST_INSTRUCTIONS@", instructions)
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
            AndroidActivityHost.Write(options.Activity, root, stage);
        else if (options.AndroidWindow)
            AndroidWindowHost.Write(options.AndroidPermissions, root, stage);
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
        using (var stream = File.Create(Path.Combine(stage, "windaot.json")))
        {
            using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            json.WriteStartObject();
            json.WriteString("generator", "WindAOT with dn2cpp");
            json.WriteString("version", Program.Version);
            json.WriteString("platform", "android");
            json.WriteString("app", app);
            json.WriteString("inputSha256", inputs[0].Main.Sha256);
            json.WriteString("applicationId", _id);
            if (options.AndroidWindow)
            {
                json.WriteStartObject("window");
                json.WriteNumber("abiVersion", 1);
                ReportJson.Strings(json, "permissions", options.AndroidPermissions);
                json.WriteEndObject();
            }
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
            json.WriteStartArray("arguments");
            foreach (string arg in options.AndroidArguments) json.WriteStringValue(arg);
            json.WriteEndArray();
            json.WriteNumber("minSdk", Profiles[0].AndroidApi);
            json.WriteNumber("targetSdk", _target);
            json.WriteNumber("compileSdk", _compile);
            json.WriteString("ndkVersion", _ndk);
            json.WriteStartArray("targets");
            for (int i = 0; i < Profiles.Length; ++i)
            {
                json.WriteStartObject();
                ReportJson.Target(json, Profiles[i]);
                json.WriteString("manifest", $"native/{Profiles[i].Abi}/windaot.json");
                json.WriteString("framework", inputs[i].Framework!.Version);
                json.WriteString("flavor", inputs[i].Framework!.Flavor);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            json.Flush();
            stream.WriteByte((byte)'\n');
        }
        var files = new ProjectFiles();
        string payload = Path.Combine(AppContext.BaseDirectory, "windaot-runtime.zip");
        using var runtime = File.Exists(payload) ? ZipFile.OpenRead(payload) : null;
        files.AddRuntime(runtime, options.InvariantGlobalization, Assets);
        if (!options.InvariantGlobalization)
            files.AddPackNotices(inputs.Select(input => input.Framework!), Assets);
        foreach (string entry in options.Content)
            files.Add(entry, Assets + "/" + Path.GetFileName(Path.TrimEndingDirectorySeparator(entry)));
        files.Add(stage, "");
        files.Write(stage, null);
    }
}
