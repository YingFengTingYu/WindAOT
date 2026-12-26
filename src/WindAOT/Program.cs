using System.Globalization;
using System.Reflection;
using System.Text;
using Mono.Cecil;

namespace WindAOT;

internal static class Program
{
    private const string Help = """
        WindAOT 0.2  |  .NET IL to C++11
        windaot <input.dll> [-o <directory>] [--target <target>] [--entry <Type::Method>]
                          [-r <reference-directory>] [--trace-il]
        windaot <library.dll> --export Type::Method[=alias] [--export ...] [-o <directory>] [--target <target>]

        windaot <input.dll> --windows-project <project.zip> [--content <directory>] [-r <directory>]

        Targets: x64, x86, arm64, arm32, ppc32, ppc64, ppc64le, wasm32.
        The default is x64. ppc32 and ppc64 are big-endian.
        --arch aliases --target. --endian big|little checks the selected ABI.
        --force allows overwriting existing generated file names, including manually edited files.
        --platform windows enables the Windows runtime and Windows x86/x64 interop.
        --unit-size N limits methods per C++ file for Windows programs (0 emits a single file).
        --windows-project writes a stand-alone CMake archive with both Windows ABIs.
        --content adds a directory next to the built EXE, including its name. Can be repeated.
        --check reports compilation issues without writing output. A nonzero exit indicates errors.
        --entry selects a static method in a library. Otherwise the assembly entry point is used.
        --trace-il includes source IL offsets in the generated code for diagnostics.
        """;

    internal static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args is ["--version"])
        {
            Console.WriteLine(typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
            return 0;
        }
        if (args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
        {
            Console.WriteLine(Help);
            return args.Length == 0 ? 2 : 0;
        }
        try
        {
            string? input = null, output = null, entry = null, project = null;
            var content = new List<string>();
            bool explicitPlatform = false, singleTarget = false;
            var search = new List<string>();
            var exports = new List<string>();
            var target = Target.Parse("x64");
            bool trace = false, force = false, check = false;
            int? unitSize = null;
            string platform = "portable";
            string? order = null;
            for (int i = 0; i < args.Length; i++)
            {
                string Next() => i + 1 < args.Length ? args[++i] : throw new Diagnostic($"Missing value for {args[i]}.");
                switch (args[i])
                {
                    case "-o": case "--output": output = Next(); break;
                    case "--arch": case "--target": singleTarget = true; target = Target.Parse(Next()); break;
                    case "--windows-project" when project == null: project = Path.GetFullPath(Next()); break;
                    case "--content": content.Add(Path.GetFullPath(Next())); break;
                    case "--endian": order = Next(); break;
                    case "--check": check = true; break;
                    case "--platform": explicitPlatform = true; platform = Next(); break;
                    case "--unit-size":
                        if (!int.TryParse(Next(), out int n) || n < 0) throw new Diagnostic("Expected --unit-size 0 or a positive integer.");
                        unitSize = n;
                        break;
                    case "--force": force = true; break;
                    case "--cpp-standard":
                        if (Next() != "11") throw new Diagnostic("Only C++11 output is supported.");
                        break;
                    case "--entry": entry = Next(); break;
                    case "--export": exports.Add(Next()); break;
                    case "-r": case "--reference": search.Add(Path.GetFullPath(Next())); break;
                    case "--trace-il": trace = true; break;
                    default:
                        if (args[i].StartsWith('-') || input != null)
                            throw new Diagnostic($"Unexpected argument '{args[i]}'. See --help.");
                        input = Path.GetFullPath(args[i]);
                        break;
                }
            }
            if (order != null && order != target.Endian)
                throw new Diagnostic($"The selected ABI '{target.Name}' expects {target.Endian} endian. Select a compatible target.");
            if (input == null || !File.Exists(input)) throw new Diagnostic($"Input file not found: '{input}'.");
            if (platform is not ("windows" or "portable")) throw new Diagnostic($"Unknown platform '{platform}'.");
            if (project != null)
            {
                if (output != null || check || singleTarget || order != null || exports.Count > 0 ||
                    (explicitPlatform && platform != "windows"))
                    throw new Diagnostic("--windows-project accepts an executable and generates both x64 and x86. Omit -o, --target, --endian, --export, --check and --platform portable.");
                platform = "windows";
                WindowsProject.Write(project, Path.GetFileNameWithoutExtension(input), content, force,
                    arch => Compile(Target.Parse(arch)).Files);
                Console.WriteLine($"WindAOT: Windows x64 + x86, C++11\n{project}");
                return 0;
            }
            if (content.Count != 0) throw new Diagnostic("--content requires --windows-project.");
            output = Path.GetFullPath(output ?? Path.Combine("generated", Path.GetFileNameWithoutExtension(input)));
            var result = Compile(target);
            if (check) return result.Exit;
            Output.Write(output, result.Files, force);
            Console.WriteLine($"WindAOT: {result.Count} methods, {target.Name} / {target.Bits}-bit / {target.Endian}, C++11");
            Console.WriteLine(Path.Combine(output, "program.cpp"));
            return 0;

            (int Count, int Exit, GeneratedFiles Files) Compile(Target abi)
            {
                using var resolver = new DefaultAssemblyResolver();
                foreach (var p in resolver.GetSearchDirectories()) resolver.RemoveSearchDirectory(p);
                resolver.AddSearchDirectory(Path.GetDirectoryName(input)!);
                foreach (var p in search) resolver.AddSearchDirectory(p);
                // Used for metadata resolution only. Never load or invoke an input through the CLR.
                var runtime = new DirectoryInfo(Path.GetDirectoryName(typeof(object).Assembly.Location)!);
                resolver.AddSearchDirectory(runtime.FullName);
                // Only use a matching installed desktop pack. An app-local copy
                // or an explicit -r directory has priority over shared metadata.
                if (platform == "windows" && runtime.Parent?.Name == "Microsoft.NETCore.App" &&
                    runtime.Parent.Parent is { } shared)
                {
                    string desktop = Path.Combine(shared.FullName, "Microsoft.WindowsDesktop.App", runtime.Name);
                    if (Directory.Exists(desktop)) resolver.AddSearchDirectory(desktop);
                }
                using var module = ModuleDefinition.ReadModule(input, new ReaderParameters { AssemblyResolver = resolver });
                using var support = ModuleDefinition.ReadModule(typeof(Compiler).Assembly.Location, new ReaderParameters { AssemblyResolver = resolver });
                if (platform == "windows")
                {
                    if (abi.Name is not ("x64" or "x86")) throw new Diagnostic("The Windows runtime requires --target x64 or x86.");
                    // Win32's default native packing gives 64-bit scalars 8-byte alignment.
                    if (abi.Name == "x86") abi = abi with { WideAlignment = 8 };
                }
                if (unitSize > 0 && (platform != "windows" || exports.Count > 0))
                    throw new Diagnostic("Splitting requires a Windows executable.");
                var compiler = new Compiler(module, abi, trace, support)
                    { Windows = platform == "windows", CheckOnly = check, UnitSize = unitSize };
                var files = compiler.Generate(entry, exports);
                return (compiler.MethodCount, check ? compiler.PrintAudit() : 0, files);
            }
        }
        catch (Exception error) when (error is Diagnostic or IOException or UnauthorizedAccessException or
                                       BadImageFormatException or AssemblyResolutionException or ResolutionException or
                                       NotSupportedException or OverflowException or ArgumentException)
        {
            Console.Error.WriteLine($"windaot: error: {error.Message}");
            return 1;
        }
    }
}

internal sealed class Diagnostic(string message) : Exception(message);
