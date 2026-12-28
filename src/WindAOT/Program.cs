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
        var inputs = Inputs.Resolve(options);
        string? output = options.Check ? options.Report : options.Output;
        if (output != null && (File.Exists(output) || Directory.Exists(output)))
            throw new IOException($"Output already exists. Choose a new location: {output}");
        if (output != null && options.SaveIlcGraph is { } graphFolder &&
            (string.Equals(output, graphFolder, StringComparison.OrdinalIgnoreCase)
                || IsInside(output, graphFolder) || IsInside(graphFolder, output)))
            throw new ArgumentException("Use separate output and ILC scan directories.");
        foreach (string item in options.Content)
        {
            if (!Directory.Exists(item) && !File.Exists(item))
                throw new FileNotFoundException($"Missing content: {item}");
            if (output != null && Directory.Exists(item) && IsInside(item, output))
                throw new IOException("Do not place project output inside a content directory.");
        }

        string parent = output == null ? Path.GetTempPath() : Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(parent);
        string temp = Path.Combine(parent, ".windaot-" + Guid.NewGuid().ToString("N"));
        string project = Path.Combine(temp, "project");
        string work = options.Check ? Path.Combine(temp, "report") : Path.Combine(project, "generated");
        Directory.CreateDirectory(work);
        try
        {
            Console.WriteLine($"WindAOT {Version} | {inputs.Main.Name} | {inputs.Libraries.Length} local references");
            var feedback = options.UsesIlc ? new IlcFeedback(inputs, temp) : null;
            string? scan = options.IlcGraph;
            string? extra = options.IlcRoots;
            var pending = options.UsesIlc ? new List<IlcBackendDemand>() : null;
            string[] diet = ["--no-output-path"];
            if (options.Closure && options.Trim)
            {
                string closure = Directory.CreateDirectory(Path.Combine(work, "closure")).FullName;
                diet = [.. diet, "--token-map", Path.Combine(closure, "tokens.tsv")];
            }
            var job = new TranspileOptions
            {
                Input = inputs.Main.File,
                References = inputs.Libraries.Select(i => i.File).ToArray(),
                OutDir = work,
                TargetOS = options.Platform,
                AutoRef = true,
                UseILDiet = options.Trim,
                IlcDemands = pending,
                ILDietArguments = diet,
                TraceClosure = options.Closure,
                ILDietOutput = options.Trim ? Path.Combine(temp, "il") : null,
                ReflectionRoots = options.ReflectionRoots,
                ReflectionTrimLevel = options.ReflectionPolicy,
                CompactConsole = options.CompactConsole,
                CompactTypeof = options.CompactTypeof,
                MaxDegreeOfParallelism = options.Jobs,
                SplitBytes = checked(options.CppUnitKiB * 1024),
                // The generated CMake project supports native Windows and
                // Linux toolchains. Neither uses Binaryen's pointer spiller.
                EmitWebGcLiveness = false,
                Verbose = options.Verbose,
                Measure = options.Check
            };
            for (;;)
            {
                // Enum is a C++ runtime contract. Do not turn its implicit
                // metadata requirement into a NativeAOT all-members root.
                IlcScanGraph? live = null;
                if (options.IlcTool is { } scanner)
                    scan = IlcScanner.Run(inputs, scanner, options.IlcResponse, temp, options.Target,
                        options.Jobs, out live, options.ExternalIlc, options.SaveIlcGraph != null,
                        options.Verbose, options.ReflectionRoots.Skip(1).ToArray(), extra);
                pending?.Clear();
                int status = Transpile(job with { IlcScanDirectory = live == null ? scan : null, IlcGraph = live }, temp, options);
                if (status != 0) return status;
                inputs.Verify();
                if (pending is not { Count: > 0 }) break;
                if (options.IlcTool is null)
                    throw new InvalidDataException($"This ILC replay is missing {pending.Count} backend dependencies. "
                        + "Run --ilc-scanner with --save-ilc-graph to close the graph.");
                extra = feedback!.Expand(pending, options.IlcRoots);
                // Each attempt has its own private destination. Neither a
                // partial export nor obsolete translation units can escape.
                Staging.Clean(work);
                Directory.CreateDirectory(work);
            }
            if (options.Closure && feedback?.FileName is { } roots)
                File.Copy(roots, Path.Combine(work, "closure", "ilc-backend-roots.tsv"));
            if (options.SaveIlcGraph is { } saved)
                SaveScan(scan!, saved);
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
                        Inspection.Write(work, inputs, options, passed, report);
                    Staging.Publish(work, output);
                    Console.WriteLine($"Report: {output}");
                }
                Console.WriteLine(passed ? "PASS static analysis" : "FAIL static analysis");
                return passed ? 0 : 1;
            }
            string archive = Path.Combine(temp, "export.zip");
            Project.Write(project, inputs, options, options.Archive ? archive : null);
            Staging.Publish(options.Archive ? archive : project, output!, options.Archive);
            Console.WriteLine($"C++11 AOT project: {output}");
            return 0;
        }
        finally
        {
            Staging.Clean(temp);
        }
    }

    private static void SaveScan(string source, string destination)
    {
        var parent = Path.GetDirectoryName(destination)!;
        string stage = Path.Combine(parent, ".windaot-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            foreach (string file in new[] { "scan.inputs.tsv", "scan.ids.tsv", "scan.edges.tsv", "scan.roots.tsv", "scan.json" })
                File.Copy(Path.Combine(source, file), Path.Combine(stage, file));
            Staging.Publish(stage, destination);
        }
        finally
        {
            Staging.Clean(stage);
        }
    }

    private static int Transpile(TranspileOptions job, string scratch, Arguments options)
    {
        string? display = options.Check ? options.Report : options.Archive
            ? options.Output + "!/generated" : Path.Combine(options.Output!, "generated");
        var stdout = Console.Out;
        var stderr = Console.Error;
        try
        {
            Console.SetOut(new ExportLog(stdout, job.OutDir, scratch, display));
            Console.SetError(new ExportLog(stderr, job.OutDir, scratch, display));
            return TranspileDriver.RunConsole(job);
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
