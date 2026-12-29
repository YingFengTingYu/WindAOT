namespace WindAOT;

internal sealed class Arguments
{
    internal GlobalizationSettings Globalization { get; private set; }
    internal bool InvariantGlobalization => Globalization.Invariant;
    internal bool PredefinedCulturesOnly => Globalization.PredefinedOnly;
    internal string InvariantGlobalizationSource => Globalization.InvariantSource;
    internal string PredefinedCulturesOnlySource => Globalization.PredefinedSource;

    internal string Input { get; private set; } = "";
    internal string? Output { get; private set; }
    internal string? Report { get; private set; }
    internal bool Archive { get; private set; }
    internal bool Check { get; private set; }
    internal bool Closure { get; private set; }
    internal bool Trim { get; private set; } = true;
    internal bool Verbose { get; private set; }
    internal bool CompactConsole { get; private set; }
    internal bool CompactTypeof { get; private set; }
    private bool PortableHttp { get; set; }
    // The desktop BCL depends on the target's TLS and socket PALs. Keep
    // portable Linux exports usable without a matching NativeAOT pack.
    internal bool FrameworkHttp => !PortableHttp
        && (Platform == "windows" || Target is "auto" or "x64" or "arm64");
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
        --target <architecture>           auto, x64, x86, arm64. Linux also accepts arm32, ppc64, ppc64le, riscv32, riscv64, s390x, armv6, ppc32, mips32, mips32le, loongarch64 and sparc64 (experimental).
        --platform <windows|linux>        Match the host framework used for conversion.
        --invariant-globalization <bool>  Override System.Globalization.Invariant (true or false).
        --predefined-cultures-only <bool> Override System.Globalization.PredefinedCulturesOnly.
        --reflection-root <type>          Keep reflection metadata. Repeatable.
        --reflection-trim-level <mode>    aggressive (default), conservative, or none.
        --compact-typeof                  Allow packed reflection metadata for static typeof sites.
        --compact-console                 Use the smaller UTF-8 console on Windows (fewer overloads).
        --portable-http                   Use the bundled HTTP transport without managed stream callbacks.
        --no-ildiet                       Skip the optional IL pre-trim pass.
        --closure                         Trace reachability and identities in the report or generated/closure.
        --jobs <n>                        Maximum parallel code generation jobs (default 2).
        --cpp-unit-kib <n>                Target size for split C++ files in KiB (default 1024).
        --verbose                         Print detailed diagnostics.

        Each globalization switch overrides the adjacent <app>.runtimeconfig.json setting.
        Invariant defaults to false. PredefinedCulturesOnly defaults to the effective Invariant value.
        References beside the input are resolved from its assembly dependencies.
        Use .NET 11 on the target OS family, including WSL for Linux cross-builds.
        The native project requires CMake and a C++ toolchain. No .NET runtime is shipped.
        """;

    internal static Arguments Parse(string[] args)
    {
        var result = new Arguments();
        string? platform = null;
        bool? invariant = null, predefined = null;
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
                case "--verbose": result.Verbose = true; break;
                case "--compact-typeof": result.CompactTypeof = true; break;
                case "--compact-console": result.CompactConsole = true; break;
                case "--portable-http": result.PortableHttp = true; break;
                case "--invariant-globalization":
                    invariant = GlobalizationSettings.CommandLine(flag, Next(), invariant);
                    break;
                case "--predefined-cultures-only":
                    predefined = GlobalizationSettings.CommandLine(flag, Next(), predefined);
                    break;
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
        if (result.Target is not ("auto" or "x64" or "x86" or "arm64") &&
            !(result.Platform == "linux" && result.Target is "arm32" or "ppc64" or "ppc64le" or "riscv64" or "s390x" or "armv6" or "riscv32" or "ppc32" or "mips32" or "mips32le" or "loongarch64" or "sparc64"))
            throw new ArgumentException($"Unsupported {result.Platform} target '{result.Target}'.");
        if (result.Check && (result.Content.Count > 0 || result.Output != null))
            throw new ArgumentException("For --check use --report instead of a project output or --content.");
        if (!result.Check && result.Report != null)
            throw new ArgumentException("--report requires --check.");
        if (result.Check && result.Closure && result.Report == null)
            throw new ArgumentException("--check --closure requires --report.");
        if (!result.Check && result.Output == null)
            result.Output = Path.GetFullPath(Path.Combine("generated", Path.GetFileNameWithoutExtension(result.Input)));
        result.Globalization = GlobalizationSettings.Resolve(result.Input, invariant, predefined);
        return result;
    }
}
