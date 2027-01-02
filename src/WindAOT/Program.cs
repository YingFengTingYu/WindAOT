using System.Globalization;
using System.Reflection;
using System.Text;
using Dn2Cpp;

namespace WindAOT;

internal static class Program
{
    internal static readonly string Version =
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        if (args is ["--version"]) { Console.WriteLine(Version); return 0; }
        if (args.Length == 0 || args is ["--help" or "-h"])
        {
            Console.WriteLine(Arguments.Usage);
            return args.Length == 0 ? 2 : 0;
        }
        try { return Run(Arguments.Parse(args)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
            or BadImageFormatException or NotSupportedException or InvalidOperationException or InvalidDataException)
        {
            Console.Error.WriteLine("windaot: " + error.Message);
            return 2;
        }
    }

    private static int Run(Arguments options)
    {
        string? output = options.Check ? options.Report : options.Output;
        if (output != null && (File.Exists(output) || Directory.Exists(output)))
            throw new IOException($"Output already exists. Choose a new location: {output}");
        foreach (string item in options.Content)
        {
            if (!Directory.Exists(item) && !File.Exists(item))
                throw new FileNotFoundException($"Missing content: {item}");
            if (output != null && Directory.Exists(item) && IsInside(item, output))
                throw new IOException("Do not place project output inside a content directory.");
        }

        if (options.AppleProject is { } appleProject)
        {
            string scratch = Directory.CreateTempSubdirectory("WindAOT-Apple-").FullName;
            try
            {
                options.BindAppleSdk(appleProject.Capture(scratch, options.Profile, options.Verbose));
                return Compile(options, Inputs.Resolve(options));
            }
            finally { Staging.Clean(scratch); }
        }
        if (options.Uwp is { } uwp)
        {
            string scratch = Directory.CreateTempSubdirectory("WindAOT-Uwp-").FullName;
            try
            {
                // The SDK has no self-contained runtime for the Windows ARM32 port.
                // Resolve it once for both the SDK link step and native generation.
                var selected = options.Profile.ImplementationIdentifier == "win-arm"
                    ? Inputs.SelectFramework(options) : null;
                var source = uwp.Publish(scratch, options.Target, options.Verbose, selected);
                options.BindUwp(source);
                var inputs = Inputs.Resolve(options, selected);
                return Compile(options, inputs);
            }
            finally { Staging.Clean(scratch); }
        }
        return options.Android is { } android ? android.Export(options, Compile) : Compile(options, Inputs.Resolve(options));
    }

    private static int Compile(Arguments options, Inputs inputs)
    {
        if (options.Apple is { } apple)
        {
            // The workload may raise the deployment floor. Check both its
            // selected framework slices and the CLI inputs against that final ABI.
            foreach (string file in apple.NativeFiles.Where(p => p.EndsWith(".a", StringComparison.Ordinal)))
                AppleStaticArchive.Validate(file, options.Profile);
            if (options.AppleSdk is { } sdk)
            {
                foreach (string file in sdk.Archives.Keys)
                    AppleStaticArchive.Validate(file, options.Profile);
                sdk.ValidateFrameworks(options.Profile, apple);
            }
        }
        if (options.CustomNativeMain != null && inputs.Main.Gui)
            throw new ArgumentException("--custom-native-main requires a console entry assembly.");
        string? output = options.Check ? options.Report : options.Output;
        string parent = output == null ? Path.GetTempPath() : Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(parent);
        string temp = Path.Combine(parent, ".windaot-" + Guid.NewGuid().ToString("N"));
        string project = Path.Combine(temp, "project");
        string work = options.Check ? Path.Combine(temp, "report") : Path.Combine(project, "generated");
        Directory.CreateDirectory(work);
        try
        {
            Console.WriteLine($"WindAOT {Version} | {inputs.Main.Name} | {inputs.Libraries.Length} local references");
            var framework = inputs.Framework;
            if (options.RequestedFramework is { } requested && requested.Version != framework.BaseVersion)
                Console.WriteLine($"Application requests Microsoft.NETCore.App {requested.Version}, compiling against {framework.BaseVersion}.");
            if (framework.External)
                Console.WriteLine($"External BCL {framework.ExternalSource} | manifest SHA256 {framework.ManifestSha256}");
            Console.WriteLine($"Target {framework.Rid} | {options.Profile.Abi} {options.Profile.DataModel} | " +
                $"{framework.Origin} {framework.Flavor} {framework.Version}");
            Console.WriteLine($"InvariantGlobalization={options.InvariantGlobalization} ({options.InvariantGlobalizationSource}), " +
                $"PredefinedCulturesOnly={options.PredefinedCulturesOnly} ({options.PredefinedCulturesOnlySource})");
            string? tokenMap = null;
            if (options.Closure && options.Trim)
            {
                string closure = Directory.CreateDirectory(Path.Combine(work, "closure")).FullName;
                tokenMap = Path.Combine(closure, "tokens.tsv");
            }
            int status = Transpile(new TranspileOptions
            {
                Input = inputs.Main.File,
                References = inputs.Libraries.Select(i => i.File).ToArray(),
                OutDir = work,
                AutoRef = true,
                UseILDiet = options.Trim,
                FeatureSwitches = options.FeatureSwitches,
                TargetOS = options.Platform,
                TargetLibc = options.Profile.Libc,
                TargetFrameworkPaths = framework.Assemblies,
                VerifiedFramework = framework.Selection(options.Profile, options.Crypto, options.TlsProvider, options.ChainProvider),
                DirectPInvokes = (options.Apple != null ? options.AppleSdk?.DirectPInvokes ?? ["__Internal"] :
                    options.Sdk != null ? AndroidSdkInput.DirectPInvokes :
                    options.AndroidWindow ? AndroidWindowHost.DirectPInvokes : options.WindowsApp?.Bindings.DirectPInvokes ?? [])
                    .Concat(options.DirectPInvokes).Distinct(StringComparer.Ordinal).ToArray(),
                TypeMapEntryAssembly = options.Sdk?.TypeMapEntry,
                UnmanagedEntryPointAssemblies = options.Sdk is { } sourceSdk
                    ? sourceSdk.Exports : options.AppleSdk != null
                        ? options.AppleSdk.Exports.Concat(options.UnmanagedEntryPointAssemblies).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                        : options.UnmanagedEntryPointAssemblies,
                RuntimeProperties = options.RuntimeProperties,
                JavaMarshalEnabled = options.Sdk != null,
                RootAssemblies = options.Sdk?.RootAssemblies ?? options.WindowsApp?.Source?.RootAssemblies ?? [],
                LinkXmlFiles = options.WindowsApp?.Source?.Descriptors ?? [],
                TrimmerRootDescriptors = options.TrimmerRootDescriptors,
                UseFrameworkHttp = options.FrameworkHttp,
                ShowILDietOutputPath = false,
                ILDietTokenMap = tokenMap,
                TraceClosure = options.Closure,
                ILDietOutput = options.Trim ? Path.Combine(temp, "il") : null,
                ReflectionRoots = options.ReflectionRoots,
                RuntimeDirectives = options.RuntimeDirectives,
                Substitutions = options.Substitutions,
                MethodOrder = options.MethodOrder,
                ReflectionTrimLevel = options.ReflectionPolicy,
                DiscoverRetainedMembers = options.DiscoverRetainedMembers,
                ReflectionMembers = options.ReflectionMembers,
                PreinitializeStatics = options.PreinitializeStatics,
                StackTraceLineNumbers = options.StackTraceSupport && options.StackTraceLineNumbers,
                CompactConsole = options.CompactConsole,
                EmitCooperativeGcPolls = options.WindowsApp != null && options.Profile.Windows!.Model != "uwp",
                PhoneStreamSocket = options.PhoneStreamSocket,
                WindowsAppModel = options.WindowsApp == null ? null : options.Profile.Windows!.Model,
                CompactTypeof = options.CompactTypeof,
                MaxDegreeOfParallelism = options.Jobs,
                SplitBytes = checked(options.CppUnitKiB * 1024),
                // Native targets do not use Binaryen's pointer spiller.
                EmitWebGcLiveness = false,
                Verbose = options.Verbose,
                Measure = options.Check
            }.WithGlobalizationProperties(options.Globalization.InvariantText, options.Globalization.PredefinedText),
                temp, options, out string? runtimePackVersion);
            if (status != 0) return status;
            if (runtimePackVersion != framework.Version)
                throw new InvalidDataException($"Effective CoreLib version '{runtimePackVersion}' disagrees with {framework.Rid} {framework.Version}.");
            inputs.Verify();
            if (options.Profile.System == TargetSystem.Linux && framework.Bundled)
                LinuxPalRequirements.Validate(work, framework, options);
            if (options.Profile.IsApple)
                framework.ValidateApplePal(work, options.Profile);
            if (options.Profile.System == TargetSystem.Android && framework.Origin != "legacy")
                framework.ValidateAndroidCrypto(work, options.Profile);
            if (options.Check)
            {
                var report = File.ReadLines(Path.Combine(work, "s0-measure.tsv"))
                    .Select(line => line.Split('\t')).ToDictionary(row => row[0], row => row[1]);
                bool passed = report.GetValueOrDefault("runStatus") == "completed"
                    && report.GetValueOrDefault("recordedGapCount") == "0"
                    && report.GetValueOrDefault("failedBodyCount") == "0"
                    && report.GetValueOrDefault("symbolAuditStatus") == "executed";
                string[] defaults = File.ReadLines(Path.Combine(work, "s0-boundaries.tsv"))
                    .Where(s => s.StartsWith("bounded-default\t", StringComparison.Ordinal))
                    .Select(s => string.Join('\t', s.Split('\t').Take(3))).Distinct().ToArray();
                if (defaults.Length != 0)
                    Console.Error.WriteLine($"Warning: {defaults.Length} distinct members may return a default result. " +
                        (output == null ? "Use --report to inspect the call sites." : "See s0-boundaries.tsv."));
                if (output != null)
                {
                    if (report.GetValueOrDefault("runStatus") == "completed")
                        Inspection.Write(work, inputs, options, runtimePackVersion, passed, report);
                    Staging.Publish(work, output);
                    Console.WriteLine($"Report: {output}");
                }
                Console.WriteLine(passed ? "PASS static analysis" : "FAIL static analysis");
                return passed ? 0 : 1;
            }
            string archive = Path.Combine(temp, "export.zip");
            Project.Write(project, inputs, options, runtimePackVersion, options.Archive ? archive : null);
            Staging.Publish(options.Archive ? archive : project, output!, options.Archive);
            if (options.Android == null) Console.WriteLine($"C++11 AOT project: {output}");
            if (options.Apple is { Xcode: true }) AppleExport.ConfigureXcode(output!);
            return 0;
        }
        finally
        {
            Staging.Clean(temp);
        }
    }

    private static int Transpile(TranspileOptions job, string scratch, Arguments options, out string? runtimePackVersion)
    {
        string? display = options.Check ? options.Report : options.Archive
            ? options.Output + "!/generated" : Path.Combine(options.MemberDestination ?? options.Output!, "generated");
        var stdout = Console.Out;
        var stderr = Console.Error;
        try
        {
            Console.SetOut(new ExportLog(stdout, job.OutDir, scratch, display));
            Console.SetError(new ExportLog(stderr, job.OutDir, scratch, display));
            if (options.Activity is { } sdk)
                return TranspileDriver.RunAndroidActivity(AndroidActivityBindings.Prepare(sdk, job, scratch),
                    sdk.AssemblyName, sdk.TypeName, sdk.Lifecycle, out runtimePackVersion);
            if (options.AndroidLibrary != null)
                return TranspileDriver.RunAndroidLibrary(job, out runtimePackVersion);
            if (options.Apple is { } apple)
                return TranspileDriver.RunAppleHost(job, apple.Library, out runtimePackVersion);
            if (options.CustomNativeMain != null)
                return TranspileDriver.RunCustomNativeMain(job, out runtimePackVersion);
            if (options.WindowsLibrary)
                return TranspileDriver.RunWindowsLibrary(job, out runtimePackVersion);
            return TranspileDriver.RunConsole(job, out runtimePackVersion);
        }
        finally
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
        }
    }

    // The driver's default messages name its private work files. Point users
    // at the committed output or suppress the ephemeral report location.
    private sealed class ExportLog(TextWriter sink, string work, string scratch, string? display) : TextWriter
    {
        public override Encoding Encoding => sink.Encoding;
        public override void Write(char value) => sink.Write(value);
        public override void Write(string? value) => sink.Write(Adjust(value));
        public override void WriteLine(string? value) => sink.WriteLine(Adjust(value));

        private string? Adjust(string? line)
        {
            if (line == null || !line.Contains(scratch, StringComparison.Ordinal)) return line;
            int index = line.IndexOf(" -> " + work, StringComparison.Ordinal);
            if (display == null && index >= 0)
                return line[..index] + " (use --report to save)";
            return line.Replace(work, display ?? "<report>", StringComparison.Ordinal)
                .Replace(Path.Combine(scratch, "il"), "<trimmed IL>", StringComparison.Ordinal)
                .Replace(scratch, "<staging>", StringComparison.Ordinal);
        }
    }

    private static bool IsInside(string outer, string inner)
    {
        string relative = Path.GetRelativePath(outer, inner);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
