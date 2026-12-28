namespace WindAOT;

internal sealed class Arguments
{
    internal string Input { get; private set; } = "";
    internal string? Output { get; private set; }
    internal string? Report { get; private set; }
    internal bool Archive { get; private set; }
    internal bool Check { get; private set; }
    internal bool Closure { get; private set; }
    internal bool Trim { get; private set; } = true;
    internal string? IlcGraph { get; private set; }
    internal string? IlcTool { get; private set; }
    internal string? IlcResponse { get; private set; }
    internal string? IlcRoots { get; private set; }
    internal string? SaveIlcGraph { get; private set; }
    internal bool ExternalIlc { get; private set; }
    internal bool UsesIlc => IlcGraph != null || IlcTool != null;
    internal bool Verbose { get; private set; }
    internal bool CompactConsole { get; private set; }
    internal bool CompactTypeof { get; private set; }
    internal Dn2Cpp.ReflectionTrimLevel ReflectionPolicy { get; private set; } = Dn2Cpp.ReflectionTrimLevel.Aggressive;
    internal int Jobs { get; private set; } = 2;
    internal int CppUnitKiB { get; private set; } = 1024;
    internal string Target { get; private set; } = "auto";
    internal string Platform => OperatingSystem.IsWindows() ? "windows" : "linux";
    internal List<string> References { get; } = [];
    internal List<string> Content { get; } = [];
    internal List<string> ReflectionRoots { get; } = ["System.Enum, System.Private.CoreLib"];

    internal const string Usage = """
        WindAOT 0.3 | dn2cpp | C++11
        windaot <app.dll> --check [--report <new directory>]
        windaot <app.dll> -o <new directory> [--content <directory or file>]
        windaot <app.dll> --windows-project <new archive.zip> [--content <directory or file>]

        -r, --reference <file|directory>   Add a managed assembly or search directory.
        --target <architecture>           Require a matching native compiler at build time.
        --platform <windows|linux>        Match the host framework used for conversion.
        --reflection-root <type>          Keep reflection metadata. Repeatable.
        --reflection-trim-level <mode>    aggressive (default), conservative, or none.
        --compact-typeof                  Allow packed reflection metadata for static typeof sites.
        --compact-console                 Use the smaller UTF-8 console on Windows (fewer overloads).
        --ilc-external                    Use a separate ILC scan process for comparison.
        --ilc-graph <directory>           Consume an existing verified .NET 11 ILC scan.
        --save-ilc-graph <new directory>  Keep the scanner files for exact replay.
        --ilc-scanner <ilc.dll>           Run the pinned scanner (auto-detected under ilc/).
        --ilc-rsp <file>                  Reuse a matching NativeAOT win-x64 response file.
        --ilc-backend-roots <file>        Add verified backend demands through the ILC root provider.
        --no-ildiet                       Skip IL pre-trimming. ILC inputs always keep original tokens.
        --closure                         Trace reachability and identities in the report or generated/closure.
        --jobs <n>                        Maximum parallel code generation jobs (default 2).
        --cpp-unit-kib <n>                Target size for split C++ files in KiB (default 1024).
        --verbose                         Print detailed diagnostics.

        References beside the input are resolved from its assembly dependencies.
        Use .NET 11 on the target OS family, including WSL for Linux cross-builds.
        The native project requires CMake and a C++ toolchain. No .NET runtime is shipped.
        """;

    internal static Arguments Parse(string[] args)
    {
        var result = new Arguments();
        string? platform = null;
        for (int i = 0; i < args.Length; i++)
        {
            string flag = args[i];
            string Next()
            {
                if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]))
                    throw new ArgumentException($"Missing value for {flag}.");
                return args[i];
            }
            switch (flag)
            {
                case "--check": result.Check = true; break;
                case "--closure": result.Closure = true; break;
                case "--no-ildiet": result.Trim = false; break;
                case "--ilc-external": result.ExternalIlc = true; break;
                case "--ilc-graph" when result.IlcGraph == null: result.IlcGraph = Path.GetFullPath(Next()); break;
                case "--ilc-scanner" when result.IlcTool == null: result.IlcTool = Path.GetFullPath(Next()); break;
                case "--save-ilc-graph" when result.SaveIlcGraph == null: result.SaveIlcGraph = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Next())); break;
                case "--ilc-rsp" when result.IlcResponse == null: result.IlcResponse = Path.GetFullPath(Next()); break;
                case "--ilc-backend-roots" when result.IlcRoots == null: result.IlcRoots = Path.GetFullPath(Next()); break;
                case "--verbose": result.Verbose = true; break;
                case "--compact-typeof": result.CompactTypeof = true; break;
                case "--compact-console": result.CompactConsole = true; break;
                case "--reflection-trim-level":
                    result.ReflectionPolicy = Next() switch
                    {
                        "aggressive" => Dn2Cpp.ReflectionTrimLevel.Aggressive,
                        "conservative" => Dn2Cpp.ReflectionTrimLevel.Conservative,
                        "none" => Dn2Cpp.ReflectionTrimLevel.None,
                        _ => throw new ArgumentException("Use --reflection-trim-level aggressive, conservative or none.")
                    };
                    break;
                case "--report" when result.Report is null: result.Report = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Next())); break;
                case "--output" or "-o" or "--windows-project" when result.Output is null:
                    result.Archive = flag == "--windows-project";
                    result.Output = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Next()));
                    break;
                case "--platform" when platform is null: platform = Next(); break;
                case "--target" or "--arch": result.Target = Next(); break;
                case "--cpp-standard":
                    if (Next() != "11") throw new ArgumentException("Only C++11 is supported.");
                    break;
                case "--jobs":
                    if (!int.TryParse(Next(), out int n) || n < 1) throw new ArgumentException("Use a positive job count.");
                    result.Jobs = n;
                    break;
                case "--cpp-unit-kib":
                    if (!int.TryParse(Next(), out int size) || size <= 0 || size > int.MaxValue / 1024)
                        throw new ArgumentException("Use a positive C++ unit size representable in bytes.");
                    result.CppUnitKiB = size;
                    break;
                case "--reflection-root": result.ReflectionRoots.Add(Next()); break;
                case "--reference" or "-r": result.References.Add(Path.GetFullPath(Next())); break;
                case "--content": result.Content.Add(Path.GetFullPath(Next())); break;
                default:
                    if (result.Input.Length != 0 || flag.StartsWith('-'))
                        throw new ArgumentException($"Unexpected argument '{flag}'. See --help.");
                    result.Input = Path.GetFullPath(flag);
                    break;
            }
        }
        if (!File.Exists(result.Input)) throw new FileNotFoundException($"Missing input '{result.Input}'.");
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Use a Windows or Linux .NET 11 host.");
        if (platform != null && platform != result.Platform || result.Archive && result.Platform != "windows")
            throw new ArgumentException("The target OS must match the .NET framework on the conversion host.");
        if (result.CompactConsole && result.Platform != "windows")
            throw new ArgumentException("--compact-console is only applicable to Windows.");
        if (result.Target is not ("auto" or "x64" or "x86") &&
            !(result.Platform == "linux" && result.Target is "arm32" or "arm64" or "ppc64" or "ppc64le"))
            throw new ArgumentException($"Unsupported {result.Platform} target '{result.Target}'.");
        if (result.IlcGraph != null && (result.IlcTool != null || result.IlcResponse != null || result.IlcRoots != null
            || result.ReflectionRoots.Count != 1))
            throw new ArgumentException("Existing ILC scans cannot be combined with a scanner, response file or additional roots.");
        if (result.IlcGraph == null && result.IlcTool == null && result.Platform == "windows"
            && result.Target is "auto" or "x64")
        {
            string bundled = Path.Combine(AppContext.BaseDirectory, "ilc", "ilc.dll");
            if (File.Exists(bundled))
                result.IlcTool = bundled;
        }
        if (result.IlcTool == null && (result.IlcResponse != null || result.IlcRoots != null))
            throw new ArgumentException("A response file or backend roots require the pinned ILC scanner.");
        if (result.SaveIlcGraph is { } saved && (result.IlcTool is null || Path.Exists(saved)))
            throw new ArgumentException("--save-ilc-graph requires a scanner and a new output directory.");
        if (result.ExternalIlc && result.IlcTool == null)
            throw new ArgumentException("--ilc-external requires an ILC scanner.");
        if (result.UsesIlc)
        {
            if (result.Target == "auto") result.Target = "x64";
            if (result.Platform != "windows" || result.Target != "x64")
                throw new ArgumentException("The current ILC frontend requires a Windows x64 scan and target.");
            if (result.ReflectionPolicy != Dn2Cpp.ReflectionTrimLevel.Aggressive)
                throw new ArgumentException("Use ILC reflection roots or a matching ILC response file to change metadata retention.");
            result.Trim = false;
        }
        if (result.Check && (result.Content.Count > 0 || result.Output != null))
            throw new ArgumentException("For --check use --report instead of a project output or --content.");
        if (!result.Check && result.Report != null)
            throw new ArgumentException("--report requires --check.");
        if (result.Check && result.Closure && result.Report == null)
            throw new ArgumentException("--check --closure requires --report.");
        if (!result.Check && result.Output == null)
            result.Output = Path.GetFullPath(Path.Combine("generated", Path.GetFileNameWithoutExtension(result.Input)));
        return result;
    }
}
