using System.Text.Json;
using static ProcessRunner;

internal static partial class Program
{
    private static readonly string Root = FindRoot();
    private static readonly string Configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "WindAOT.slnx"))) return dir.FullName;
        throw new Exception("Run the verification project inside the WindAOT repository.");
    }

    private static string Assembly(string project, string? group = null)
        => Path.Combine(Root, group ?? "tests", project, "bin", Configuration,
            project switch { "Net11" => "net11.0", "Drawing" => "net10.0-windows", _ => "net10.0" },
            project == "FlipsidePortable" ? "Flipside.Checks.dll" : project + ".dll");

    private static Result Compile(string dll, string output, string target, string[] extra, int exit = 0)
        => Run(Root, "dotnet", [Assembly("WindAOT", "src"), dll, "-o", output, "--target", target, .. extra], expected: exit);

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static void ProjectArchive(string directory)
    {
        string tool = Assembly("WindAOT", "src");
        string dll = Assembly("Smoke");
        string temp = Directory.CreateDirectory(Path.Combine(directory, "pack-" + Guid.NewGuid().ToString("N"))).FullName;
        string folder = Directory.CreateDirectory(Path.Combine(temp, "游戏 数据")).FullName;
        string item = Path.Combine(folder, "内容.bin");
        byte[] payload = [0, 1, 10, 13, 255];
        File.WriteAllBytes(item, payload);
        string project = Path.Combine(temp, "Smoke.zip");
        string inside = Path.Combine(folder, "archive.zip");
        string[] options = [tool, dll, "--windows-project", project, "--content", folder];
        try
        {
            Run(Root, "dotnet", [tool, dll, "--windows-project", inside, "--content", folder], expected: 1);
            Run(Root, "dotnet", [.. options, "--target", "x64"], expected: 1);
            Run(Root, "dotnet", [.. options, "--content", folder], expected: 1);
            Assert(!File.Exists(inside) && !File.Exists(project), "Invalid package command created a file.");
            Run(Root, "dotnet", options);
            byte[] original = File.ReadAllBytes(project);
            Run(Root, "dotnet", options, expected: 1);
            Run(Root, "dotnet", [.. options, "--force", "--entry", "Missing::Method"], expected: 1);
            Assert(original.AsSpan().SequenceEqual(File.ReadAllBytes(project)), "A failed conversion damaged the previous package.");
            Run(Root, "dotnet", [.. options, "--force"]);
            Assert(original.AsSpan().SequenceEqual(File.ReadAllBytes(project)), "The same inputs should produce an identical ZIP.");

            using var archive = System.IO.Compression.ZipFile.OpenRead(project);
            byte[] Read(string path)
            {
                var entry = archive.GetEntry(path) ?? throw new InvalidDataException($"Missing {path}");
                using var bytes = new MemoryStream();
                using var reader = entry.Open();
                reader.CopyTo(bytes);
                return bytes.ToArray();
            }
            Assert(payload.SequenceEqual(Read("content/游戏 数据/内容.bin")), "Incorrect content in ZIP.");
            var resources = WindAOT.WindowsResources.Read(dll) ?? throw new InvalidDataException("Smoke lacks Windows metadata.");
            Assert(resources.Count >= 2 && resources.Manifest, "Missing executable manifest or version info.");
            Assert(!archive.Entries.Any(e => e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)), "Input DLL leaked into the project.");
            foreach (var arch in new[] { "x64", "x86" })
            {
                Assert(resources.Data.SequenceEqual(Read(arch + "/application.res")), $"Incorrect application resources for {arch}.");
                using var manifest = JsonDocument.Parse(Read(arch + "/windaot.json"));
                var root = manifest.RootElement;
                Assert(root.GetProperty("target").GetProperty("name").GetString() == arch &&
                       !root.GetProperty("interpreter").GetBoolean(), $"Incorrect {arch} project.");
                foreach (var file in root.GetProperty("files").EnumerateObject())
                {
                    byte[] data = Read(arch + "/" + file.Name);
                    Assert(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data)) == file.Value.GetString(),
                        $"Generated file {file.Name} has incorrect checksum in {arch} project.");
                }
            }
            var sums = System.Text.Encoding.UTF8.GetString(Read("SHA256SUMS")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert(sums.Length == archive.Entries.Count(e => e.Name != "") - 1, "Archive hash list is incomplete.");
            foreach (string line in sums)
                Assert(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Read(line[66..]))) == line[..64], line);
            using var report = JsonDocument.Parse(GeneratedAudit.Inspect(project));
            Assert(report.RootElement.GetArrayLength() == 2 &&
                report.RootElement.EnumerateArray().All(r => r.GetProperty("Definitions").GetInt32() > 0),
                "Project source audit failed.");
            Console.WriteLine("PASS Windows project ZIP, dual ABI, content, reproducibility and overwrite protection");
        }
        finally
        {
            File.Delete(inside);
            File.Delete(item);
            File.Delete(project);
            Directory.Delete(folder);
            Directory.Delete(temp);
        }
    }

    private static void Reject(string directory)
    {
        static string Opening(string pages) =>
            $"PASS budget, cancellation, resize, required loads under pressure and handoff ({pages} atlas pages loaded).";
        string[] loaded = [Opening("5/12")];
        Assert(FlipsideAcceptance.CompareOpening(loaded, loaded).Identical, "Lost identical opening counts.");
        Assert(FlipsideAcceptance.CompareOpening(loaded, [Opening("6/12")]) is
            { Managed: 5, Native: 6, Total: 12, Identical: false }, "Missing atlas sample discrepancy.");
        foreach (var invalid in new string[][] { [], [Opening("0/12")], [Opening("12/12")],
                     [Opening("13/12")], [Opening("5/13")], [Opening("5/12"), "error"], ["PASS"] })
        {
            try
            {
                FlipsideAcceptance.CompareOpening(loaded, invalid);
                throw new Exception("Opening validation accepted " + string.Join(", ", invalid));
            }
            catch (InvalidDataException) { }
        }
        var dll = Assembly("Reject");
        Compile(dll, directory, "x64", ["--entry", "Probe::Good"]);
        var file = Path.Combine(directory, "program.cpp");
        var before = File.ReadAllText(file);
        var bad = Compile(dll, directory, "x64", ["--entry", "Probe::Bad"], 1);
        Assert(bad.Error.Contains("IL_") && bad.Error.Contains("ReadAllText") && bad.Error.Contains("Probe::Bad"), bad.Error);
        Compile(dll, directory, "x64", ["--export", "Probe::BadSignature"], 1);
        Compile(dll, directory, "x64", ["--entry", "Probe::Good", "--cpp-standard", "17"], 1);
        var bytes = Compile(dll, directory, "x64", ["--entry", "Probe::UnsafeBytes"], 1);
        Assert(bytes.Error.Contains("managed references"), bytes.Error);
        Compile(dll, directory, "x64", [], 1);
        Compile(dll, directory, "unknown", [], 1);
        Assert(File.ReadAllText(file) == before, "Compilation failure changed an existing output.");
        Compile(dll, directory, "x64", ["--entry", "Probe::Good", "--endian", "big"], 1);
        Compile(dll, directory, "x64", ["--entry", "Probe::Good"]);
        Assert(File.ReadAllText(file) == before, "Unstable generation.");
        string isolated = Path.Combine(directory, "collision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(isolated);
        try
        {
            CheckRvaInitialization(dll, isolated);
            string existing = Path.Combine(isolated, "CMakeLists.txt");
            File.WriteAllText(existing, "# external build");
            Compile(dll, isolated, "x64", ["--entry", "Probe::Good"], 1);
            Assert(File.ReadAllText(existing) == "# external build" &&
                !File.Exists(Path.Combine(isolated, "program.cpp")), "Unrelated build files changed.");
            Compile(dll, isolated, "x64", ["--entry", "Probe::Good", "--force"]);
            File.AppendAllText(existing, "# local edit");
            Compile(dll, isolated, "x64", ["--entry", "Probe::Good"], 1);
            Assert(File.ReadAllText(existing).EndsWith("# local edit", StringComparison.Ordinal), "Edited output overwritten.");
            Compile(dll, isolated, "x64", ["--export", "Probe::Good", "--force"]);
            Assert(File.Exists(Path.Combine(isolated, "windaot.h")), "Missing exports header.");
            Compile(dll, isolated, "x64", ["--entry", "Probe::Good"]);
            Assert(!File.Exists(Path.Combine(isolated, "windaot.h")), "Obsolete header retained.");
            string manifest = Path.Combine(isolated, "windaot.json");
            string previous = File.ReadAllText(manifest);
            var audit = Compile(dll, isolated, "x64", ["--entry", "Probe::Bad", "--check"], 1);
            Assert(audit.Output.Contains("ReadAllText") && audit.Output.Contains("1 diagnostics"), audit.Output);
            Compile(dll, isolated, "ppc32", ["--platform", "windows", "--entry", "Probe::Good"], 1);
            Compile(dll, isolated, "x64", ["--entry", "Probe::Good", "--unit-size", "1"], 1);
            Compile(dll, isolated, "x64", ["--entry", "Probe::Good", "--check"]);
            Assert(File.ReadAllText(manifest) == previous, "--check or a failed compilation modified the output.");
            string test = Assembly("WinInterop");
            string[] split = ["--platform", "windows", "--unit-size", "3"];
            Compile(test, isolated, "x64", split);
            var units = Directory.GetFiles(isolated, "unit_*.cpp").Order(StringComparer.Ordinal).ToArray();
            Assert(units.Length >= 2, "Missing generated method units.");
            string unit = units[^1];
            string content = File.ReadAllText(unit);
            string validManifest = File.ReadAllText(manifest);
            GeneratedAudit.Inspect(isolated);
            try
            {
                WindowsImageAudit.Inspect(isolated, test);
                throw new Exception("Image audit accepted an input assembly as a native output.");
            }
            catch (InvalidDataException e) when (e.Message.Contains("no CLR header", StringComparison.Ordinal)) { }
            try
            {
                // Updating the checksum must not conceal a missing method.
                var body = System.Text.RegularExpressions.Regex.Match(content, @"(?m)^WA_API [^\r\n(]+ (m\d+_\w+)\(");
                Assert(body.Success, "Expected a method in the last translation unit.");
                File.WriteAllText(unit, content.Insert(body.Groups[1].Index, "deleted_"));
                var changed = System.Text.Json.Nodes.JsonNode.Parse(validManifest)!;
                changed["files"]![Path.GetFileName(unit)] = Convert.ToHexStringLower(
                    System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(unit)));
                File.WriteAllText(manifest, changed.ToJsonString());
                try
                {
                    GeneratedAudit.Inspect(isolated);
                    throw new Exception("Source audit accepted a missing definition.");
                }
                catch (InvalidDataException e) when (e.Message == "Missing definition for " + body.Groups[1].Value) { }
            }
            finally
            {
                File.WriteAllText(manifest, validManifest);
                File.WriteAllText(unit, content);
            }
            File.AppendAllText(unit, "// user edit");
            string intact = File.ReadAllText(manifest);
            Compile(test, isolated, "x64", ["--platform", "windows", "--unit-size", "0"], 1);
            Assert(File.ReadAllText(unit) == content + "// user edit" && File.ReadAllText(manifest) == intact &&
                units.All(File.Exists), "A split regeneration touched local changes.");
            File.WriteAllText(unit, content);
            string custom = Path.Combine(isolated, "unit_custom.cpp");
            File.WriteAllText(custom, "// unrelated");
            Compile(test, isolated, "x64", ["--platform", "windows", "--unit-size", "0"]);
            Assert(!units.Any(File.Exists) && !File.Exists(Path.Combine(isolated, "program.hpp")) &&
                File.ReadAllText(custom) == "// unrelated", "Wrong cleanup of former units.");
        }
        finally
        {
            foreach (string source in Directory.GetFiles(isolated, "unit_*.cpp")) File.Delete(source);
            foreach (string name in new[] { "CMakeLists.txt", "program.cpp", "program.hpp", "windaot.h", "windaot_imports.h", "wind_rt.hpp", "windaot.json", "DOTNET-LICENSE.txt", "rva-input.dll" })
                File.Delete(Path.Combine(isolated, name));
            if (!Directory.EnumerateFileSystemEntries(isolated).Any()) Directory.Delete(isolated);
        }
        Console.WriteLine("PASS diagnostics, trimming and safe regeneration");
        ProjectArchive(directory);
    }

    private static void Check(string project, string target, string root, NativeToolchain tools)
    {
        bool library = project == "Physics";
        var dll = Assembly(project, library ? "samples" : "tests");
        var directory = Path.Combine(root, target, project);
        string[] options = library ? ["--export", "Physics.Motion::Step", "--export", "Physics.Motion::WeightedSum", "--export", "Physics.Motion::Simulate"] : [];
        Compile(dll, directory, target, options);
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "windaot.json")));
        var json = manifest.RootElement;
        Assert(!json.GetProperty("interpreter").GetBoolean(), "Unexpected interpreter flag.");
        Assert(json.GetProperty("target").GetProperty("name").GetString() == target, "Incorrect target.");
        int width = target is "x86" or "ppc32" or "arm32" or "wasm32" ? 4 : 8;
        bool bigEndian = target is "ppc32" or "ppc64";
        Assert(json.GetProperty("target").GetProperty("pointerSize").GetInt32() == width &&
            json.GetProperty("target").GetProperty("endian").GetString() == (bigEndian ? "big" : "little"), "Incorrect target ABI.");
        if (project is "Core" or "Net11")
        {
            string cpp = File.ReadAllText(Path.Combine(directory, "program.cpp"));
            foreach (var name in new[] { "Amount::Add(", "Amount::Read(", "Amount::op_Implicit(",
                "Amount::op_Addition(", "Amount::op_UnaryNegation(" })
            {
                var entry = json.GetProperty("methods").EnumerateArray().Single(m =>
                    m.GetProperty("method").GetString()!.Contains(name, StringComparison.Ordinal));
                string helper = "try_" + entry.GetProperty("symbol").GetString() + "(";
                if (name == "Amount::op_UnaryNegation(")
                    Assert(!cpp.Contains(helper, StringComparison.Ordinal), "NoInlining operator was specialized.");
                else
                    Assert(cpp.Contains("if (!" + helper, StringComparison.Ordinal),
                        $"Expected a guarded value path for {name}");
            }
        }
        if (project == "Abi")
        {
            var packet = json.GetProperty("types").EnumerateArray().Single(t => t.GetProperty("type").GetString() == "Abi:Packet");
            var offsets = packet.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("offset").GetInt32());
            Assert(packet.GetProperty("alignment").GetInt32() == 1 && packet.GetProperty("size").GetInt32() == 11 + width &&
                offsets.SequenceEqual([0, 1, 1 + width, 9 + width]), "Incorrect Pack=1 layout for Packet.");
        }
        foreach (var name in new[] { "program.cpp", "wind_rt.hpp" })
        {
            string cpp = File.ReadAllText(Path.Combine(directory, name));
            Assert(!cpp.Contains("Interpreter::") && !cpp.Contains("RtStackObject"), "Interpreter dependency.");
        }
        string[] argv = project is "Core" or "Net11" ? ["sample"] : [];
        string expected;
        if (library)
        {
            File.WriteAllText(Path.Combine(directory, "driver.cpp"), NativeDriver.Text);
            expected = "exports ok\n";
        }
        else
        {
            expected = Run(Root, "dotnet", [dll, .. argv]).Output;
            if (project == "Smoke")
            {
                var lines = expected.Split('\n');
                lines[2] = width.ToString();
                lines[3] = bigEndian ? "False" : "True";
                expected = string.Join('\n', lines);
            }
        }
        var result = tools.Test(directory, library, argv);
        if (!library) tools.CheckGcStats(project, result);
        Assert(expected == result.Output, $"{project}/{target} mismatch\nExpected:\n{expected}\nActual:\n{result.Output}");
        Console.WriteLine($"PASS {target} {project}: {json.GetProperty("methods").GetArrayLength()} methods, {expected.Count(x => x == '\n')} output lines");
    }

    private static readonly string[] WindowsTests = ["WinInterop", "Workers", "Concurrent", "Wide", "Queries", "Handles", "Transforms", "Streams",
        "AsyncFlow", "ComProvider", "Tracks", "JsonData", "Integrity", "Platform", "SocketFlow"];

    private static void CheckWindows(string root, string[] projects, bool stress, string target, HeapOptions heap, bool diagnostics)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The desktop tests require Windows.");
        Assert(target is "x64" or "x86", "Expected --targets x64 or x86.");
        var tools = new NativeToolchain(target, false, null, stress, false, true, heap);
        foreach (string project in projects)
        {
            Assert(WindowsTests.Contains(project) || project is "Dispatch" or "Drawing", $"Unknown Windows test '{project}'.");
            var directory = Path.Combine(root, "windows", target, project);
            string dll = Assembly(project);
            if (project == "Concurrent")
            {
                var rejected = Compile(dll, directory, target,
                    ["--platform", "windows", "--check", "--entry", "Program::UnsupportedLoopState"], 1);
                Assert(rejected.Output.Contains("System.Threading.Tasks.Parallel::ForEach(", StringComparison.Ordinal) &&
                    rejected.Output.Contains("System.Threading.Tasks.ParallelLoopState", StringComparison.Ordinal), rejected.Output);
            }
            string size = project == "Queries" ? "80" : project == "Workers" ? (heap.Stats ? "5" : "50") : "1000";
            string[] flags = diagnostics ? ["--trace-il"] : [];
            Compile(dll, directory, target, ["--platform", "windows", .. flags, "--unit-size", size]);
            using var metadata = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "windaot.json")));
            string[] sources = metadata.RootElement.GetProperty("files").EnumerateObject()
                .Select(f => f.Name).Where(name => name.EndsWith(".cpp", StringComparison.Ordinal)).ToArray();
            Assert(project != "Queries" || sources.Length > 1, "Expected split method bodies.");
            Assert(!heap.Stats || project != "Workers" || sources.Length > 1, "Expected shared GC statistics across method units.");
            if (project == "Dispatch" && !diagnostics)
            {
                var targetMethod = metadata.RootElement.GetProperty("methods").EnumerateArray().Single(m =>
                    m.GetProperty("method").GetString() == "Rules.DoubleRule::Apply(System.Int32)");
                string code = File.ReadAllText(Path.Combine(directory, "program.cpp"));
                string invocation = "return leaf_" + targetMethod.GetProperty("symbol").GetString() + "(self,";
                Assert(code.Contains(invocation, StringComparison.Ordinal), "Missing optimized virtual switch case.");
            }
            tools.Msvc(directory, sources, diagnostics);
            var native = Path.Combine(directory, "program.exe");
            if (project == "SocketFlow")
                tools.CheckGcStats(project, Run(directory, "dotnet", [Assembly("Loopback"), dll, native]));
            else
            {
                var expected = Run(directory, DesktopHost(target), [dll]);
                var actual = tools.CheckGcStats(project, Run(directory, native, []));
                Assert(expected.Output == actual.Output && expected.Error == actual.Error,
                    $"{project} mismatch\nExpected:\n{expected.Output}{expected.Error}\nActual:\n{actual.Output}{actual.Error}");
                if (project == "Handles")
                {
                    // The pressure threshold is specific to WindAOT. .NET chooses its own collection schedule.
                    var pressure = tools.CheckGcStats(project, Run(directory, native, ["--pressure"]));
                    Assert(pressure.Output == "1\n0\n19\n" && pressure.Error.Length == 0,
                        $"Unexpected collection under memory pressure\n{pressure.Output}{pressure.Error}");
                    // A particular JIT may extend the lifetime beyond the last
                    // use. Check the generated code's own root policy directly.
                    var roots = tools.CheckGcStats(project, Run(directory, native, ["--temporary-roots"]));
                    Assert(roots.Output == "42\nFalse\n" && roots.Error.Length == 0,
                        $"Unexpected temporary root lifetime\n{roots.Output}{roots.Error}");
                }
                if (project == "Workers")
                {
                    CheckLeafPolling(directory + "-release", dll, target, tools);
                    for (int attempt = 0; attempt < 8; ++attempt)
                    {
                        var failed = tools.CheckGcStats(project, Run(directory, native, ["fail"], expected: 134, timeout: 10_000));
                        Assert(failed.Error.Contains("expected worker shutdown", StringComparison.Ordinal) &&
                            !failed.Error.Contains("Native exception", StringComparison.Ordinal),
                            "Unexpected worker shutdown: " + failed.Error);
                    }
                }
            }
            Console.WriteLine($"PASS Windows {target} {project}");
        }
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        try
        {
            if (args is ["--audit-image", string imageProject, string executable])
            {
                Console.WriteLine(WindowsImageAudit.Inspect(Path.GetFullPath(imageProject), Path.GetFullPath(executable)));
                return 0;
            }
            if (args is ["--audit-sources", string sourceProject])
            {
                Console.WriteLine(GeneratedAudit.Inspect(Path.GetFullPath(sourceProject)));
                return 0;
            }
            if (args is ["--prepare-flipside-layout", string layoutSource])
            {
                FlipsideAcceptance.PrepareLayoutActions(Root, Path.GetFullPath(layoutSource));
                return 0;
            }
            if (args is ["--prepare-flipside-protocol", string protocolSource])
            {
                FlipsideAcceptance.PrepareProtocol(Root, Path.GetFullPath(protocolSource));
                return 0;
            }
            if (args is ["--prepare-flipside-online" or "--prepare-flipside-latency", string source])
            {
                FlipsideAcceptance.PrepareOnline(Root, Path.GetFullPath(source), args[0] == "--prepare-flipside-latency");
                return 0;
            }
            if (args is ["--engine-windows" or "--flipside" or "--flipside-gpu" or "--flipside-residency" or "--flipside-offline" or "--flipside-online" or "--flipside-courses" or "--flipside-tools" or "--flipside-peer" or "--flipside-protocol", string dll, .. var options])
            {
                FlipsideAcceptance.RunSuite(Root, Assembly("WindAOT", "src"), Path.GetFullPath(dll), options, args[0]);
                return 0;
            }
            bool wsl = false, stress = false, sanitize = false, windows = false, diagnostics = true;
            HeapOptions heap = default;
            string? sysroot = null, wasiCxx = null, wasmtime = null;
            string[] targets = OperatingSystem.IsWindows() ? ["x64", "x86"] : ["x64"];
            string[] projects = ["Smoke", "Core", "Dispatch", "Buffers", "Abi", "Collections", "Maps", "Numeric", "Physics"];
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--windows": windows = true; break;
                    case "--no-diagnostics": diagnostics = false; break;
                    case "--wsl": wsl = true; break;
                    case "--sanitize": sanitize = true; break;
                    case "--stress": stress = true; break;
                    case "--gc-stats": heap = heap with { Stats = true }; break;
                    case "--small-pool": heap = heap with { SmallPool = true }; break;
                    case "--no-small-pool": heap = heap with { SmallPool = false }; break;
                    case "--interior-range": heap = heap with { InteriorRange = true }; break;
                    case "--sysroot": sysroot = args[++i]; break;
                    case "--wasi-cxx": wasiCxx = args[++i]; break;
                    case "--wasmtime": wasmtime = args[++i]; break;
                    case "--targets": targets = args[++i].Split(','); break;
                    case "--projects": projects = args[++i].Split(','); break;
                    default: throw new ArgumentException($"Unknown option: {args[i]}");
                }
            }
            string verifyRoot = heap.OutputRoot(Path.Combine(Root, "artifacts", "verify-v1"));
            if (!diagnostics)
            {
                if (!windows) throw new ArgumentException("--no-diagnostics requires --windows.");
                verifyRoot = Path.Combine(verifyRoot, "no-diagnostics");
            }
            if (windows)
            {
                if (wsl || sanitize) throw new ArgumentException("--windows selects MSVC.");
                foreach (var winTarget in targets)
                    CheckWindows(Path.Combine(verifyRoot, Configuration),
                        args.Contains("--projects") ? projects : WindowsTests, stress, winTarget, heap, diagnostics);
                return 0;
            }
            foreach (var project in projects)
                Assert(project is "Smoke" or "Core" or "Dispatch" or "Buffers" or "Abi" or "Collections" or "Maps" or
                    "Numeric" or "Wide" or "Physics" or "EngineProbe" or "Net11" or "FlipsidePortable", $"Unknown test project '{project}'.");
            foreach (var target in targets)
                Assert(target is "x64" or "x86" or "arm32" or "arm64" or "ppc32" or "ppc64" or "ppc64le" or "wasm32",
                    $"Unknown test target '{target}'.");
            var dir = Path.Combine(verifyRoot, sanitize ? "asan" : wsl ? "wsl" : "host", Configuration);
            Reject(Path.Combine(dir, "negative"));
            foreach (var target in targets)
            {
                var tools = new NativeToolchain(target, wsl, sysroot, stress, sanitize, heap: heap,
                    wasiCxx: wasiCxx, wasmtime: wasmtime);
                foreach (var project in projects) Check(project, target, dir, tools);
            }
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }
}
