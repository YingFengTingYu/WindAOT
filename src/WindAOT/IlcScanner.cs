using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace WindAOT;

/// <summary>Run the pinned NativeAOT scanner on the original application images.
/// The response file is data, never a command or a source of executable paths.</summary>
internal static partial class IlcScanner
{
    private const string Revision = "ee358105ac01d75539f3b08a5afd8230664af4ff";
    private const string Version = "11.0.1";
    private const string Rid = "win-x64";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal static string Run(Inputs inputs, string scannerPath, string? responseFile, string workDirectory,
        string target, int jobs, out Dn2Cpp.IlcScanGraph? live, bool external, bool capture,
        bool verbose = false, IReadOnlyList<string>? reflectionRoots = null,
        string? backendRoots = null)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 || target != "x64")
            throw new NotSupportedException("This ILC scan requires a Windows x64 host and --target x64.");
        if (jobs <= 0) throw new ArgumentOutOfRangeException(nameof(jobs));
        string scanner = Local(scannerPath);
        live = null;
        bool supportsLive;
        try { supportsLive = CheckScanner(scanner, backendRoots != null); }
        catch (Exception e) when (e is JsonException or FormatException)
        {
            throw new InvalidDataException("Invalid ILC tool manifest.", e);
        }
        string runtime = RuntimeEnvironment.GetRuntimeDirectory();
        string dotnet = Local(Path.Combine(runtime, "..", "..", "..", "dotnet.exe"));
        string run = Path.Combine(Local(workDirectory), "ilc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(run);
        string plan;
        try { plan = Prepare(inputs, responseFile, run, jobs, reflectionRoots ?? []); }
        catch (XmlException e) { throw new InvalidDataException("Invalid XML in the ILC scan inputs.", e); }
        string result = Path.Combine(run, "graph");

        var info = new ProcessStartInfo(dotnet)
        {
            WorkingDirectory = run, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        // Keep the command line bounded even with hundreds of references.
        foreach (string arg in new[] { "exec", "--fx-version", Version, scanner, "--wind-scan-only", result })
            info.ArgumentList.Add(arg);
        string? feedbackHash = null;
        if (backendRoots is not null)
        {
            // Backend obligations come from the compiler. An SDK response
            // file cannot supply or replace this option.
            string feedback = Path.Combine(run, "backend-roots.tsv");
            File.Copy(Local(backendRoots), feedback);
            feedbackHash = Hash(feedback);
            info.ArgumentList.Add("--wind-scan-roots");
            info.ArgumentList.Add(feedback);
        }
        info.ArgumentList.Add("@" + plan);
        if (supportsLive && !external)
        {
            var arguments = info.ArgumentList.Skip(4).ToArray();
            live = ScanInProcess(inputs, scanner, arguments, capture ? result : null, feedbackHash);
            inputs.Verify();
            return result;
        }
        Console.WriteLine("ILC: external scan session");
        info.Environment["DOTNET_PROCESSOR_COUNT"] = jobs.ToString(System.Globalization.CultureInfo.InvariantCulture);
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        info.Environment["TEMP"] = info.Environment["TMP"] = run;
        info.Environment.Remove("DOTNET_STARTUP_HOOKS");
        info.Environment.Remove("DOTNET_ADDITIONAL_DEPS");
        info.Environment.Remove("DOTNET_SHARED_STORE");

        using var child = new Process { StartInfo = info };
        try
        {
            if (!child.Start()) throw new InvalidOperationException("Cannot launch the NativeAOT IL scanner.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException("Cannot launch the NativeAOT IL scanner: " + ex.Message, ex);
        }
        var stdout = Drain(child.StandardOutput);
        var stderr = Drain(child.StandardError);
        child.WaitForExit();
        Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
        if (child.ExitCode != 0 || !File.Exists(Path.Combine(result, "scan.json")))
            throw new InvalidDataException($"ILC scan failed (exit {child.ExitCode}).\n{stderr.Result}{stdout.Result}");
        if (feedbackHash is not null)
        {
            try
            {
                using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(result, "scan.json")));
                if (!manifest.RootElement.TryGetProperty("backendRootsSha256", out var hash)
                    || hash.ValueKind != JsonValueKind.String || !Names.Equals(hash.GetString(), feedbackHash))
                    throw new InvalidDataException("The ILC scan did not attest to the requested backend roots.");
            }
            catch (JsonException e) { throw new InvalidDataException("Invalid ILC scan manifest.", e); }
        }
        inputs.Verify();
        return result;

        async Task<string> Drain(StreamReader reader)
        {
            var tail = new StringBuilder();
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (verbose) Console.Error.WriteLine(line);
                tail.AppendLine(line);
                if (tail.Length > 8192) tail.Remove(0, tail.Length - 8192);
            }
            return tail.ToString();
        }
    }

    private static string Local(string value, string? relativeTo = null)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || value.IndexOfAny(['*', '?', '"', '<', '>', '|']) >= 0
            || Path.IsPathRooted(value) && !Path.IsPathFullyQualified(value))
            throw new InvalidDataException("Expected one local path per ILC argument.");
        string path = relativeTo is null ? Path.GetFullPath(value) : Path.GetFullPath(value, relativeTo);
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.AsSpan(2).Contains(':'))
            throw new InvalidDataException("ILC requires local drive paths.");
        return path;
    }

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // The CLI selects a trusted installation. Its manifest pins the host-side
    // compiler and companions, not the application or its framework references.
    private static bool CheckScanner(string scanner, bool backendRoots)
    {
        string dir = Path.GetDirectoryName(scanner)!;
        if (!Names.Equals(Path.GetFileName(scanner), "ilc.dll"))
            throw new ArgumentException("Specify the ilc.dll produced by Build-Observer.ps1.");
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, "build.json")));
        var root = json.RootElement;
        if (!root.TryGetProperty("runtime", out var revision) || revision.GetString() != Revision ||
            !root.TryGetProperty("scanSchema", out var schema) || schema.GetInt32() != 1 ||
            !root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Expected the pinned .NET 11.0.1 scan-only ILC build.");
        if (backendRoots && (!root.TryGetProperty("backendRootSchema", out var roots) || roots.GetInt32() is not (1 or 2)))
            throw new InvalidDataException("Install an ILC scanner with backend-root support.");
        var required = new HashSet<string>(Names)
        {
            "ilc.dll", "ilc.deps.json", "ilc.runtimeconfig.json", "ILCompiler.Compiler.dll", "ILCompiler.TypeSystem.dll",
            "ILCompiler.DependencyAnalysisFramework.dll", "ILCompiler.RyuJit.dll", "ILCompiler.Diagnostics.dll",
            "ILCompiler.MetadataTransform.dll", "System.CommandLine.dll"
        };
        bool live = root.TryGetProperty("liveSchema", out var contract) && contract.GetInt32() == 1;
        if (live)
            required.Add("WindAOT.IlcContracts.dll");
        foreach (string path in Directory.EnumerateFiles(dir, "*.dll"))
            required.Add(Path.GetFileName(path));
        foreach (var file in files.EnumerateObject())
        {
            if (file.Name != Path.GetFileName(file.Name) || file.Value.ValueKind != JsonValueKind.String
                || !Names.Equals(file.Value.GetString(), Hash(Local(file.Name, dir))))
                throw new InvalidDataException($"ILC companion changed: {file.Name}");
            required.Remove(file.Name);
        }
        if (required.Count != 0)
            throw new InvalidDataException("Incomplete ILC installation: " + string.Join(", ", required));
        return live;
    }

    internal static string Prepare(Inputs inputs, string? responseFile, string run, int jobs, IReadOnlyList<string> reflectionRoots)
    {
        inputs.Verify();
        var framework = RuntimePack(out var bindings);
        var images = inputs.Libraries.Prepend(inputs.Main).ToArray();
        var expected = new Dictionary<string, string>(framework, Names);
        foreach (var app in images)
        {
            string file = Local(app.File);
            if (!Names.Equals(Path.GetFileNameWithoutExtension(file), app.Name)
                || !expected.TryAdd(Path.GetFileName(file), file))
                throw new InvalidDataException($"Ambiguous ILC assembly filename for {app.Name}.");
        }
        var args = new List<string> { "--parallelism:" + jobs };
        if (responseFile is null)
        {
            args.Add(Local(inputs.Main.File));
            foreach (var path in expected.Values.OrderBy(Path.GetFileName, Names))
                args.Add("-r:" + path);
            args.AddRange(DefaultProfile(inputs.Main.Name, bindings));
        }
        else
        {
            string source = Local(responseFile);
            string folder = Path.GetDirectoryName(source)!;
            var seen = new HashSet<string>(Names);
            bool entry = false, win = false, x64 = false;
            int descriptor = 0;
            foreach (string raw in File.ReadLines(source))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int colon = line.StartsWith('-') ? line.IndexOf(':') : -1;
                string key = colon < 0 ? "" : line[..colon];
                string value = colon < 0 ? line : line[(colon + 1)..];
                if (value.Length >= 2 && value[0] == '"' && value[^1] == '"') value = value[1..^1];
                if (value.Length == 0 || value[0] == '@' || value.Contains('"') || value.Any(char.IsControl)
                    || key.Length > 0 && value.StartsWith("--", StringComparison.Ordinal))
                    throw new InvalidDataException("Malformed ILC argument or nested response file.");
                switch (key)
                {
                    // The only output path is supplied by Run. Never forward a
                    // writer, response expansion, code generator, or plugin.
                    case "-o" or "--out" or "--exportsfile" or "--dgmllog" or "--scandgmllog" or "--metadatalog"
                        or "--mstat" or "--sourcelink" or "--map" or "--ildump" or "--make-repro-path" or "--parallelism":
                        continue;
                    case "" when value == "--fulllog": continue;
                    case "--targetos" when value == "win" && !win: win = true; break;
                    case "--targetarch" when value == "x64" && !x64: x64 = true; break;
                    case "-r" or "--reference":
                        string name = Path.GetFileName(value);
                        if (!expected.TryGetValue(name, out string? reference) || !seen.Add(name))
                            throw new InvalidDataException($"Unknown or duplicate ILC reference: {name}");
                        CheckInput(value, reference, folder);
                        args.Add("-r:" + reference);
                        continue;
                    case "--directpinvokelist":
                        CheckInput(value, bindings, folder);
                        value = bindings;
                        break;
                    case "--descriptor" or "--rdxml":
                        string file = ResolveInput(value, folder);
                        var xml = ReadXml(file);
                        if (xml.Root?.Name.LocalName != (key == "--descriptor" ? "linker" : "Directives"))
                            throw new InvalidDataException($"Unexpected ILC root file: {file}");
                        value = Path.Combine(run, $"roots-{descriptor++}.xml");
                        using (var output = File.Open(value, FileMode.CreateNew, FileAccess.Write))
                            xml.Save(output);
                        break;
                    case "--satellite":
                        value = ResolveInput(value, folder);
                        const string suffix = ".resources.dll";
                        string leaf = Path.GetFileName(value);
                        if (!leaf.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                            || !expected.ContainsKey(leaf[..^suffix.Length] + ".dll")
                            || !Names.Equals(ImageInfo.Read(value).Name + ".dll", leaf))
                            throw new InvalidDataException($"Invalid ILC satellite: {leaf}");
                        break;
                    case "--feature" or "--runtimeknob":
                        int equal = value.IndexOf('=');
                        if (equal <= 0 || !value[..equal].All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '-')
                            || key == "--feature" && !bool.TryParse(value[(equal + 1)..], out _)
                            || value[..equal] == "RUNTIME_IDENTIFIER" && value[(equal + 1)..] != Rid)
                            throw new InvalidDataException($"Invalid ILC switch: {key}:{value}");
                        break;
                    case "--initassembly" or "--root" or "--conditionalroot" or "--trim" or "--typemap-entry-assembly"
                        or "--generateunmanagedentrypoints" or "--win32resourcemodule" or "--directpinvoke"
                        or "--export-dynamic-symbol" or "--nosinglewarnassembly" or "--singlewarnassembly"
                        or "--nowarn" or "--warnaserr" or "--nowarnaserr" or "--stacktracedata" or "--reflectiondata"
                        or "--methodbodyfolding" or "--instruction-set" or "--max-vectort-bitwidth" or "--guard":
                        if (value.IndexOfAny(['/', '\\', ':', '@']) >= 0)
                            throw new InvalidDataException($"Expected a name or setting for {key}.");
                        break;
                    case "" when value is "-O" or "--optimize" or "--Os" or "--Ot" or "-g" or "--debug" or "--scan"
                        or "--scanreflection" or "--scanfulllog" or "--singlewarn" or "--resilient" or "--warnaserror" or "--notrimwarn"
                        or "--noaotwarn" or "--defaultrooting" or "--completetypemetadata" or "--noinlinetls"
                        or "--preinitstatics" or "--nopreinitstatics" or "--export-unmanaged-entrypoints":
                        args.Add(value);
                        continue;
                    case "" when !entry && !value.StartsWith('-'):
                        CheckInput(value, inputs.Main.File, folder);
                        args.Add(Local(inputs.Main.File));
                        entry = true;
                        continue;
                    default:
                        throw new InvalidDataException("Unsupported ILC response argument: " + (key.Length == 0 ? line : key));
                }
                args.Add(key + ":" + value);
            }
            if (!entry || !win || !x64 || seen.Count != expected.Count)
                throw new InvalidDataException("The ILC response must include this application, win-x64 and all matching references. Missing: "
                    + string.Join(", ", expected.Keys.Except(seen, Names).Take(8)));
        }
        if (reflectionRoots.Count != 0)
            args.Add("--descriptor:" + WriteRoots(run, reflectionRoots, expected.Values));
        string pathName = Path.Combine(run, "scan.rsp");
        using (var file = new StreamWriter(File.Open(pathName, FileMode.CreateNew, FileAccess.Write), new UTF8Encoding(false)))
            foreach (string arg in args) file.WriteLine(arg);
        return pathName;
    }

    private static string ResolveInput(string supplied, string folder)
    {
        string source = Local(supplied, folder);
        // SDK paths are often relative to the project directory, while
        // the response is below obj/Release/<tfm>/<rid>/native.
        if (!Path.IsPathFullyQualified(supplied) && !File.Exists(source))
            for (var dir = Directory.GetParent(folder); dir != null; dir = dir.Parent)
            {
                string candidate = Local(supplied, dir.FullName);
                if (File.Exists(candidate)) { source = candidate; break; }
            }
        return source;
    }

    private static void CheckInput(string supplied, string actual, string folder)
    {
        string source = ResolveInput(supplied, folder);
        if (!Names.Equals(source, actual) && !Names.Equals(Hash(source), Hash(actual)))
            throw new InvalidDataException($"ILC input differs from the selected image: {source}");
    }

    private static XDocument ReadXml(string path)
    {
        using var input = File.OpenRead(path);
        using var reader = XmlReader.Create(input, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }

    internal static Dictionary<string, string> RuntimePack(out string bindings)
    {
        string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        foreach (var cache in new[] { Environment.GetEnvironmentVariable("NUGET_PACKAGES"), standard })
        {
            if (string.IsNullOrWhiteSpace(cache)) continue;
            string package = Local(Path.Combine(cache, "microsoft.netcore.app.runtime.nativeaot." + Rid, Version));
            string list = Path.Combine(package, "data", "RuntimeList.xml");
            bindings = Local(Path.Combine(cache, "microsoft.dotnet.ilcompiler", Version, "build", "WindowsAPIs.txt"));
            if (!File.Exists(list) || !File.Exists(bindings)) continue;
            var result = new Dictionary<string, string>(Names);
            var entries = ReadXml(list).Root ?? throw new InvalidDataException("Empty ILC runtime pack manifest.");
            foreach (var item in entries.Elements("File"))
            {
                string? path = item.Attribute("Path")?.Value;
                if (path is null || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
                string name = Path.GetFileName(path);
                if (path != $"runtimes/{Rid}/lib/net11.0/{name}" && path != $"runtimes/{Rid}/native/{name}") continue;
                string file = Local(path, package);
                if (!File.Exists(file) || !result.TryAdd(name, file))
                    throw new InvalidDataException($"Incomplete or conflicting {Rid} runtime pack: {name}");
            }
            if (result.Count != 186 || !result.ContainsKey("System.Private.CoreLib.dll"))
                throw new InvalidDataException($"Unexpected .NET {Version} {Rid} runtime file list.");
            return result;
        }
        throw new FileNotFoundException($"Install the {Version} Microsoft.NETCore.App.Runtime.NativeAOT.{Rid} and Microsoft.DotNet.ILCompiler packages.");
    }

    // ILLink descriptors name metadata definitions. Validate before launching
    // ILC, whose unresolved descriptor entries can be non-fatal warnings.
    private static string WriteRoots(string run, IReadOnlyList<string> roots, IEnumerable<string> files)
    {
        var types = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var candidates = files.ToDictionary(path => Path.GetFileNameWithoutExtension(path), Names);
        foreach (string text in roots.Distinct(StringComparer.Ordinal))
        {
            if (!TypeName.TryParse(text.AsSpan(), out var type) ||
                type.IsConstructedGenericType || type.IsArray || type.IsPointer || type.IsByRef)
                throw new NotSupportedException($"Use a type definition for the ILC reflection root: {text}");
            if (type.FullName.Contains('/')) throw new NotSupportedException($"Cannot encode the ILC reflection root: {text}");
            string name = type.FullName.Replace('+','/');
            if (name.IndexOfAny(['\\', '*', '?']) >= 0)
                throw new NotSupportedException($"Cannot encode the ILC reflection root: {text}");
            string? selected = type.AssemblyName?.Name;
            bool found = false;
            foreach (var (assembly, file) in candidates)
            {
                if (selected is not null && !Names.Equals(assembly, selected)) continue;
                using var stream = File.OpenRead(file);
                using var pe = new PEReader(stream);
                if (!pe.HasMetadata) continue;
                var md = pe.GetMetadataReader();
                if (!md.TypeDefinitions.Any(h => FullName(md, h) == name)) continue;
                if (!types.TryGetValue(assembly, out var set)) types.Add(assembly, set = new(StringComparer.Ordinal));
                set.Add(name);
                found = true;
            }
            if (!found) throw new ArgumentException($"The ILC reflection root was not found in the selected assemblies: {text}");
        }
        var doc = new XDocument(new XElement("linker", types.Select(item =>
            new XElement("assembly", new XAttribute("fullname", item.Key), item.Value.Select(name =>
                new XElement("type", new XAttribute("fullname", name), new XAttribute("preserve", "all")))))));
        string path = Path.Combine(run, "reflection-roots.xml");
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        doc.Save(output);
        return path;

        static string FullName(MetadataReader md, TypeDefinitionHandle h, int depth = 0)
        {
            if (depth > 256) throw new BadImageFormatException("Invalid type nesting depth.");
            var type = md.GetTypeDefinition(h);
            var local = md.GetString(type.Name);
            var outer = type.GetDeclaringType();
            if (!outer.IsNil) return FullName(md, outer, depth + 1) + "/" + local;
            return type.Namespace.IsNil ? local : md.GetString(type.Namespace) + "." + local;
        }
    }

    // .NET SDK 11.0.101, Release PublishAot, Windows x64. Each setting
    // below uses the same compiler feature and runtime knob as the SDK.
    // A project-specific response supplies its own switches instead.
    private static IEnumerable<string> DefaultProfile(string main, string bindings)
    {
        string[] switches =
        [
            "Microsoft.Extensions.DependencyInjection.VerifyOpenGenericServiceTrimmability=true",
            "System.ComponentModel.DefaultValueAttribute.IsSupported=false",
            "System.ComponentModel.Design.IDesignerHost.IsSupported=false",
            "System.ComponentModel.TypeConverter.EnableUnsafeBinaryFormatterInDesigntimeLicenseContextSerialization=false",
            "System.ComponentModel.TypeDescriptor.IsComObjectDescriptorSupported=false",
            "System.Data.DataSet.XmlSerializationIsSupported=false",
            "System.Diagnostics.Tracing.EventSource.IsSupported=false",
            "System.Linq.Enumerable.IsSizeOptimized=true",
            "System.Net.SocketsHttpHandler.Http3Support=false",
            "System.Reflection.Metadata.MetadataUpdater.IsSupported=false",
            "System.Resources.ResourceManager.AllowCustomResourceTypes=false",
            "System.Resources.UseSystemResourceKeys=false",
            "System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported=false",
            "System.Runtime.InteropServices.BuiltInComInterop.IsSupported=false",
            "System.Runtime.InteropServices.EnableConsumingManagedCodeFromNativeHosting=false",
            "System.Runtime.InteropServices.EnableCppCLIHostActivation=false",
            "System.Runtime.InteropServices.Marshalling.EnableGeneratedComInterfaceComImportInterop=false",
            "System.Runtime.Serialization.EnableUnsafeBinaryFormatterSerialization=false",
            "System.StartupHookProvider.IsSupported=false",
            "System.Text.Encoding.EnableUnsafeUTF7Encoding=false",
            "System.Text.Json.JsonSerializer.IsReflectionEnabledByDefault=false",
            "System.Threading.Thread.EnableAutoreleasePool=false",
            "System.Threading.ThreadPool.UseWindowsThreadPool=true",
            "System.Linq.Expressions.CanEmitObjectArrayDelegate=false",
        ];
        return [
            "--targetos:win", "--targetarch:x64", "-O", "-g",
            "--export-dynamic-symbol:DotNetRuntimeContractDescriptor,DATA", "--initassembly:System.Private.CoreLib",
            "--initassembly:System.Private.StackTraceMetadata", "--initassembly:System.Private.TypeLoader",
            "--initassembly:System.Private.Reflection.Execution", "--directpinvoke:System.Globalization.Native",
            "--directpinvoke:System.IO.Compression.Native", "--directpinvokelist:" + bindings,
            .. switches.Select(s => "--feature:" + s), .. switches.Select(s => "--runtimeknob:" + s),
            "--runtimeknob:RUNTIME_IDENTIFIER=" + Rid, "--stacktracedata:frames", "--scanreflection",
            "--methodbodyfolding:generic", "--win32resourcemodule:" + main, "--singlewarn", "--nosinglewarnassembly:" + main,
            "--resilient", "--generateunmanagedentrypoints:System.Private.CoreLib,HIDDEN",
            "--feature:System.Diagnostics.Debugger.IsSupported=false"
        ];
    }
}
