using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    private static readonly Dictionary<string, string> Drivers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Direct3D11"] = "D3D11GraphicsDriver",
        ["Direct3D12"] = "D3D12GraphicsDriver",
        ["Vulkan"] = "VulkanGraphicsDriver",
        ["OpenGL"] = "OpenGLGraphicsDriver"
    };

    private static string FileHash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string CMake(string root)
    {
        string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "Microsoft Visual Studio", "Installer", "vswhere.exe");
        if (File.Exists(vswhere))
        {
            var vs = Run(root, vswhere, ["-latest", "-products", "*", "-requires",
                "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath", "-utf8"]).Output.Trim();
            var exe = Path.Combine(vs, "Common7", "IDE", "CommonExtensions", "Microsoft", "CMake", "CMake", "bin", "cmake.exe");
            if (File.Exists(exe)) return exe;
        }
        return "cmake";
    }

    private static void CopyAssets(string input, string output, string catalog)
    {
        string assets = Path.Combine(Path.GetDirectoryName(input)!, "wind-assets");
        if (!File.Exists(Path.Combine(assets, catalog)))
            throw new FileNotFoundException($"Expected {catalog} next to the Windows build in wind-assets.");
        foreach (string path in Directory.EnumerateFiles(assets, "*", SearchOption.AllDirectories))
        {
            string copy = Path.Combine(output, "wind-assets", Path.GetRelativePath(assets, path));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            if (!File.Exists(copy) || FileHash(path) != FileHash(copy)) File.Copy(path, copy, true);
        }
    }

    private sealed record FrameResult(string Backend, string Driver, int Frames, long Draws, long Presents, long Updates, long TitleDraws,
        int CalledMethods, long ManagedMilliseconds, long NativeMilliseconds);

    private static Dictionary<string, long> ReadProfile(string tag, string log)
    {
        var hits = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.TrimEnd('\r').Split(' ', 3);
            if (parts.Length != 3 || parts[0] != "[WindAOT]" || !long.TryParse(parts[1], out long count))
                throw new Exception($"{tag} unexpected diagnostic: {line}");
            hits[parts[2]] = hits.GetValueOrDefault(parts[2]) + count;
        }
        return hits;
    }

    private static FrameResult TestFrames(string work, string host, string dll, string exe, string backend, int frames, bool requireTitle)
    {
        string folder = Path.GetDirectoryName(exe)!;
        string tag = $"{backend}-{frames}";
        string root = Path.Combine(work, "userdata", $"验收 {tag} {Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        string[] selection = backend == "Default" ? [] : ["--backend=" + backend];
        string[] options = [.. selection, "--frames", frames.ToString(), "--data-root"];
        int timeout = Math.Clamp(60_000 + frames * 100, 60_000, 900_000);
        var timer = Stopwatch.StartNew();
        var managed = Run(folder, host, [dll, .. options, Path.Combine(root, "managed")], timeout: timeout);
        long managedTime = timer.ElapsedMilliseconds;
        timer.Restart();
        var native = Run(folder, exe, [.. options, Path.Combine(root, "cpp")], new() { ["WINDAOT_PROFILE"] = "1" }, timeout: timeout);
        long nativeTime = timer.ElapsedMilliseconds;
        File.WriteAllText(Path.Combine(work, "logs", $"{tag}.profile.txt"), native.Error);
        var hits = ReadProfile(tag, native.Error);
        if (managed.Error != "" || managed.Output != native.Output)
            throw new Exception($"{tag} output mismatch.\n{managed.Error}{managed.Output}\n{native.Output}");
        long Hits(string name) => hits.Where(kv => kv.Key.Contains(name, StringComparison.Ordinal)).Sum(kv => kv.Value);
        long draws = Hits("Flipside.Client.FlipsideApp::OnDraw(");
        var active = Drivers.Where(d => Hits("." + d.Value + "::Present(") != 0).ToArray();
        if (active.Length != 1 ||
            (Drivers.TryGetValue(backend, out string? requested) && active[0].Value != requested))
            throw new Exception($"{tag} unexpected graphics drivers: {string.Join(", ", active.Select(d => d.Value))}.");
        string driver = active[0].Value;
        long presents = Hits("." + driver + "::Present(");
        long updates = Hits("Flipside.Client.FlipsideApp::OnUpdate(");
        long titleDraws = Hits("::DrawTitle(");
        if (draws != frames || presents != frames || Hits("GraphicsDriver::Present(") != frames ||
            Hits("WindowsHost::Present(") != frames || Hits("FlipsideApp::OnInitialize(") != 1 || Hits("FlipsideApp::OnDispose(") != 1)
            throw new Exception($"{tag} wrong execution path. Draw={draws}, Present={presents}, Update={updates}.");
        if (requireTitle && (titleDraws == 0 || Hits("FlipsideApp::OpenTitle(") == 0))
            throw new Exception($"{tag} did not reach the title demo. Increase --frames.");
        Console.WriteLine($"PASS {tag} driver={driver} draws={draws} presents={presents} updates={updates} title={titleDraws} " +
            $"methods={hits.Count} .NET={managedTime}ms C++={nativeTime}ms");
        return new(backend, driver, frames, draws, presents, updates, titleDraws, hits.Count, managedTime, nativeTime);
    }

    private static void TestInvalidArguments(string work, string host, string dll, string exe)
    {
        string folder = Path.GetDirectoryName(exe)!;
        string[][] cases = [["--backend=invalid"], ["--frames", "0"], ["--frames", "-1"], ["--frames", "bad"],
            ["--backend=Direct3D9"], ["--frames"], ["--data-root", " "], ["--unknown"]];
        foreach (var options in cases)
        {
            string[] all = ["--data-root", Path.Combine(work, "userdata", "invalid"), .. options];
            var managed = Run(folder, host, [dll, .. all], expected: 2, timeout: 15_000);
            var native = Run(folder, exe, all, expected: 2, timeout: 15_000);
            if (managed != native || !native.Error.Contains("--backend=", StringComparison.Ordinal))
                throw new Exception($"Invalid arguments: {string.Join(" ", options)}\n.NET: {managed}\nC++: {native}");
        }
        Console.WriteLine($"PASS {cases.Length} invalid command lines match .NET");
    }


    private sealed record GpuResult(string Backend, string Effects, int PixelComparisons, int ZeroDifferenceComparisons,
        long ManagedMilliseconds, long NativeMilliseconds);

    private static GpuResult TestGpu(string work, string host, string dll, string exe, string backend, bool software)
    {
        string effects = software ? "software" : "GPU";
        string tag = $"{backend}-{effects}";
        string folder = Path.GetDirectoryName(exe)!;
        string[] options = software ? ["--backend=" + backend, "--software-effects"] : ["--backend=" + backend];
        Result Execute(bool managed)
        {
            string subject = managed ? "managed" : "native";
            string temp = Directory.CreateDirectory(Path.Combine(work, "userdata", $"{tag} {subject} {Guid.NewGuid():N}")).FullName;
            var result = Run(managed ? Path.GetDirectoryName(dll)! : folder, managed ? host : exe,
                managed ? [dll, .. options] : options, new() { ["TEMP"] = temp, ["TMP"] = temp });
            File.WriteAllText(Path.Combine(work, "logs", $"{subject}-{tag}.txt"), result.Output + result.Error);
            return result;
        }
        var timer = Stopwatch.StartNew();
        var baseline = Execute(true);
        long managedTime = timer.ElapsedMilliseconds;
        timer.Restart();
        var actual = Execute(false);
        long nativeTime = timer.ElapsedMilliseconds;
        if (actual != baseline || actual.Error != "")
            throw new Exception($"{tag} GPU comparison failed.\n.NET: {baseline}\nC++: {actual}");
        var lines = actual.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (!lines.Any(s => s.StartsWith("Testing WindowsHost " + backend, StringComparison.OrdinalIgnoreCase) &&
                           s.Contains($"with {effects} effects.", StringComparison.Ordinal)) ||
            !lines.Any(s => s.StartsWith("Wide split panes:", StringComparison.Ordinal)) ||
            !lines.Any(s => s.StartsWith("Tall panes:", StringComparison.Ordinal)))
            throw new Exception($"{tag} incomplete GPU test output.");
        var comparisons = lines.Where(s => s.Contains("differing pixels", StringComparison.Ordinal)).ToArray();
        if (comparisons.Length < 8) throw new Exception($"{tag} missing pixel comparisons.");
        int identical = comparisons.Count(s => s.Contains("max 0, 0 differing pixels", StringComparison.Ordinal));
        Console.WriteLine($"PASS {tag} .NET and C++ logs match, {identical}/{comparisons.Length} pixel comparisons identical");
        return new(backend, effects, comparisons.Length, identical, managedTime, nativeTime);
    }

    internal static void RunSuite(string root, string tool, string dll, string[] options, string suite)
    {
        bool gpu = suite == "--flipside-gpu";
        bool residency = suite == "--flipside-residency";
        bool offline = suite == "--flipside-offline";
        bool online = suite == "--flipside-online";
        bool courses = suite == "--flipside-courses";
        bool tools = suite == "--flipside-tools";
        bool peer = suite == "--flipside-peer";
        bool protocol = suite == "--flipside-protocol";
        bool desktop = suite == "--flipside";
        bool engine = suite == "--engine-windows";
        // Desktop and peer checks synchronize on live call counters. The
        // other suites compare external behavior and can use shipping code.
        bool diagnostics = desktop || peer;
        string? relay = null, fixture = null, assets = null, delayProxy = null;
        bool nativePair = false;
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitOperatingSystem)
            throw new PlatformNotSupportedException("The desktop acceptance suites require Windows x64.");
        if (!File.Exists(dll) || !File.Exists(tool)) throw new FileNotFoundException("Build WindAOT and the managed input first.");
        string target = "x64";
        string variant = "";
        int frames = 3;
        string[] backends = engine ? ["Direct3D11"] : Drivers.Keys.ToArray();
        bool requireTitle = false, prebuilt = false, play = false, resize = false, framesSpecified = false, automatic = false, explicitDrivers = false;
        for (int i = 0; i < options.Length; ++i)
        {
            switch (options[i])
            {
                case "--play" when desktop && !resize: play = true; break;
                case "--resize" when desktop && !play: play = true; resize = true; break;
                case "--auto" when desktop: automatic = true; break;
                case "--prebuilt": prebuilt = true; break;
                case "--diagnostics" when !desktop && !peer: diagnostics = true; break;
                case "--frames" when desktop && i + 1 < options.Length && int.TryParse(options[++i], out frames) && frames is > 0 and <= 100_000: framesSpecified = true; break;
                case "--relay" when (online || peer || protocol) && i + 1 < options.Length: relay = Path.GetFullPath(options[++i]); break;
                case "--delay-proxy" when online && i + 1 < options.Length: delayProxy = Path.GetFullPath(options[++i]); break;
                case "--source-assets" when tools && i + 1 < options.Length: assets = Path.GetFullPath(options[++i]); break;
                case "--fixture" when peer && i + 1 < options.Length: fixture = Path.GetFullPath(options[++i]); break;
                case "--native-pair" when peer: nativePair = true; break;
                case "--backends" when (desktop || gpu || engine) && i + 1 < options.Length: explicitDrivers = true; backends = options[++i].Split(','); break;
                case "--variant" when i + 1 < options.Length && options[i + 1].Length is > 0 and <= 32 &&
                    options[i + 1].All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'): variant = "-" + options[++i]; break;
                case "--target" when i + 1 < options.Length && options[i + 1] is "x64" or "x86": target = options[++i]; break;
                case "--require-title" when desktop: requireTitle = true; break;
                default: throw new ArgumentException("Usage: --engine-windows|--flipside|--flipside-gpu|--flipside-residency|--flipside-offline|--flipside-online|--flipside-courses|--flipside-tools|--flipside-peer|--flipside-protocol input.dll [--source-assets path] [--relay Flipside.Server.dll] [--delay-proxy path] [--fixture track1-dual.inputs] [--native-pair] [--target x64|x86] [--variant name] [--prebuilt|--diagnostics] [--play|--resize] [--frames N] [--require-title] [--auto|--backends Direct3D11,Direct3D12,Vulkan,OpenGL]");
            }
        }
        if (play && (framesSpecified || requireTitle)) throw new ArgumentException("Gameplay tests control the frame limit and check rendering independently.");
        if (prebuilt && options.Contains("--diagnostics"))
            throw new ArgumentException("--diagnostics controls compilation. It cannot change a --prebuilt image.");
        if ((online || peer || protocol) && !File.Exists(relay)) throw new ArgumentException("Provide --relay with the path to Flipside.Server.dll.");
        if (delayProxy != null && !File.Exists(delayProxy)) throw new FileNotFoundException("Missing delay proxy", delayProxy);
        if (tools && (assets == null || !File.Exists(Path.Combine(assets, "sprites.json")) ||
            !File.Exists(Path.Combine(assets, "flipside.pack.json"))))
            throw new ArgumentException("Provide --source-assets with the matching Flipside assets directory.");
        if (peer && !File.Exists(fixture)) throw new ArgumentException("Provide --fixture with the track1-dual.inputs recording.");
        if (backends.Any(name => !Drivers.ContainsKey(name))) throw new ArgumentException("Invalid backend.");
        if (automatic && (play || explicitDrivers))
            throw new ArgumentException("--auto tests driver selection and cannot be used with --play, --resize or --backends.");
        if (automatic) backends = ["Default", "Auto"];
        string host = DesktopHost(target, required: true);
        string assembly = engine ? "WindowsWindowSmoke" : protocol ? "Flipside.Network.Checks" :
            residency ? "Flipside.Residency.Checks" : gpu ? "Flipside.Gpu.Checks" :
            peer ? "Flipside.Peer.Checks" : desktop ? "Flipside" : "Flipside.Checks";
        string work = Path.Combine(root, "artifacts", suite[2..] + variant + (target == "x86" ? "-x86" : ""));
        string output = Path.Combine(work, "generated");
        string build = Path.Combine(work, "msvc");
        string native = Path.Combine(work, "native");
        string exe = Path.Combine(native, assembly + ".exe");
        Directory.CreateDirectory(Path.Combine(work, "logs"));
        Directory.CreateDirectory(native);
        string compilerHash = FileHash(tool), inputHash = FileHash(dll);
        if (!prebuilt)
        {
            string[] compiler = [tool, dll, "--platform", "windows", "--target", target];
            Console.WriteLine("Checking the reachable method graph...");
            // Whole-program analysis and C++ generation can take longer than
            // a small fixture, especially while cross-building the other ABI.
            const int generationTimeout = 900_000;
            var check = Run(root, "dotnet", [.. compiler, "--check"], expected: null, timeout: generationTimeout);
            File.WriteAllText(Path.Combine(work, "audit.txt"), check.Output + check.Error);
            if (check.Exit != 0) throw new Exception($"Audit failed. See {work}\\audit.txt\n" + check.Error);
            Console.Write(check.Output);
            Console.Write(Run(root, "dotnet", [.. compiler, "-o", output], timeout: generationTimeout).Output);
            if (compilerHash != FileHash(tool) || inputHash != FileHash(dll))
                throw new InvalidOperationException("The compiler or input changed while generating C++. Retry the check.");
        }
        var manifest = Path.Combine(output, "windaot.json");
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var info = json.RootElement;
        if (info.GetProperty("interpreter").GetBoolean() || info.GetProperty("standard").GetString() != "c++11" ||
            info.GetProperty("platform").GetString() != "windows" || info.GetProperty("assembly").GetString() != assembly)
            throw new InvalidDataException("Wrong output profile.");
        if (info.GetProperty("target").GetProperty("name").GetString() != target)
            throw new InvalidDataException("Wrong target architecture.");
        using (var entry = new PEReader(File.OpenRead(dll)))
        {
            var metadata = entry.GetMetadataReader();
            var mvid = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
            if (!info.TryGetProperty("inputModule", out var moduleId) || moduleId.ValueKind != JsonValueKind.String ||
                !moduleId.TryGetGuid(out var recorded))
                throw new InvalidDataException("Missing input module ID. Regenerate with WindAOT before using --prebuilt.");
            if (mvid != recorded)
                throw new InvalidDataException("The manifest refers to a different input module.");
        }
        if (!prebuilt)
        {
            string cmake = CMake(root);
            Console.WriteLine("Building native Release executable...");
            var configure = Run(root, cmake, ["-S", output, "-B", build, "-A", target == "x64" ? "x64" : "Win32",
                "-DWINDAOT_GC_STATS=OFF", "-DWINDAOT_DIAGNOSTICS=" + (diagnostics ? "ON" : "OFF")]);
            var compile = Run(root, cmake, ["--build", build, "--config", "Release", "--target", "program", "-j", "4"],
                timeout: 3_600_000);
            File.WriteAllText(Path.Combine(work, "msvc.log"), configure.Output + configure.Error + compile.Output + compile.Error);
            File.Copy(Path.Combine(build, "Release", "program.exe"), exe, true);
            File.Copy(Path.Combine(output, "DOTNET-LICENSE.txt"), Path.Combine(native, "DOTNET-LICENSE.txt"), true);
        }
        string[] imports = WindowsImageAudit.CheckNativeImage(exe, target, info.GetProperty("subsystem").GetString());
        int resourceCount = 0;
        if (info.GetProperty("files").TryGetProperty(WindAOT.WindowsResources.FileName, out var resourceHash))
        {
            string resourcePath = Path.Combine(output, WindAOT.WindowsResources.FileName);
            var original = WindAOT.WindowsResources.Read(dll);
            var linked = WindAOT.WindowsResources.Read(exe);
            if (original == null || linked == null || FileHash(resourcePath) != resourceHash.GetString() ||
                !original.Data.AsSpan().SequenceEqual(File.ReadAllBytes(resourcePath)) ||
                !original.Data.AsSpan().SequenceEqual(linked.Data))
                throw new InvalidDataException("Application resources in the input, generated project and native image differ.");
            resourceCount = linked.Count;
            Console.WriteLine($"PASS {resourceCount} Win32 application resources match the input.");
        }
        if (Directory.EnumerateFiles(native, "*.dll").Any())
            throw new Exception($"The native test folder {native} must be independent of .NET libraries.");
        if (!protocol && !prebuilt) CopyAssets(dll, native, engine ? "engine.catalog" : "Flipside.catalog");
        else if (!protocol)
        {
            string expected = Path.Combine(Path.GetDirectoryName(dll)!, "wind-assets");
            foreach (var file in Directory.EnumerateFiles(expected, "*", SearchOption.AllDirectories))
                if (FileHash(file) != FileHash(Path.Combine(native, "wind-assets", Path.GetRelativePath(expected, file))))
                    throw new InvalidDataException("The prebuilt game's assets differ from the managed input.");
        }
        object runs;
        if (play) runs = backends.Select(b => TestPlay(work, host, dll, exe, b, resize)).ToArray();
        else if (courses) runs = TestCourses(work, host, dll, exe);
        else if (tools) runs = TestTools(work, host, dll, exe, assets!);
        else if (engine) runs = TestWindowsHost(work, host, dll, exe, backends);
        else if (residency) runs = TestResidency(work, host, dll, exe);
        else if (peer)
        {
            string other = Path.Combine(root, "artifacts", suite[2..] + variant + (target == "x86" ? "" : "-x86"));
            runs = TestPeers(work, target, dll, exe, relay!, fixture!, nativePair ? other : null);
        }
        else if (protocol) runs = TestProtocol(work, host, dll, exe, relay!);
        else if (online && delayProxy != null) runs = TestLatency(work, host, dll, exe, relay!, delayProxy);
        else if (online) runs = TestOnlineSuite(work, host, dll, exe, relay!);
        else if (offline) runs = TestOfflineSuite(work, host, dll, exe);
        else if (gpu)
        {
            runs = backends.SelectMany(b => new[] { TestGpu(work, host, dll, exe, b, false), TestGpu(work, host, dll, exe, b, true) }).ToArray();
        }
        else
        {
            TestInvalidArguments(work, host, dll, exe);
            runs = backends.Select(b => TestFrames(work, host, dll, exe, b, frames, requireTitle)).ToArray();
        }
        string[] failed = runs switch
        {
            OfflineResult[] results => results.Where(x => x.Failure != null).Select(x => x.Check).ToArray(),
            ToolResult[] results => results.Where(x => x.Failure != null).Select(x => x.Check).ToArray(),
            _ => []
        };
        var report = new
        {
            utc = DateTime.UtcNow,
            passed = failed.Length == 0,
            target,
            suite,
            variant = variant.TrimStart('-'),
            input = new { file = Path.GetFileName(dll), sha256 = inputHash },
            relay = relay == null ? null : new { file = Path.GetFileName(relay), sha256 = FileHash(relay) },
            delayProxy = delayProxy == null ? null : new { file = Path.GetFileName(delayProxy), sha256 = FileHash(delayProxy) },
            dependencies = Directory.EnumerateFiles(Path.GetDirectoryName(dll)!, "*.dll")
                .Order(StringComparer.Ordinal).Select(p => new { file = Path.GetFileName(p), sha256 = FileHash(p) }).ToArray(),
            prebuilt,
            diagnostics = prebuilt ? (bool?)null : diagnostics,
            play,
            resize,
            compiler = prebuilt ? null : new { file = Path.GetFileName(tool), sha256 = compilerHash },
            manifest = FileHash(manifest),
            methods = info.GetProperty("methods").GetArrayLength(),
            types = info.GetProperty("types").GetArrayLength(),
            intrinsics = info.GetProperty("intrinsics").GetArrayLength(),
            imports = info.GetProperty("imports").GetArrayLength(),
            image = new { resources = resourceCount, file = Path.GetFileName(exe), bytes = new FileInfo(exe).Length, sha256 = FileHash(exe), libraries = imports },
            runs
        };
        string reportFile = Path.Combine(work, delayProxy != null ? "latency.json" :
            resize ? "resize.json" : play ? "play.json" : automatic ? "auto.json" : "verification.json");
        File.WriteAllText(reportFile, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        if (failed.Length > 0)
            throw new InvalidDataException($"{(tools ? "Tool" : "Offline")} checks failed ({string.Join(", ", failed)}). Report: {reportFile}");
        Console.WriteLine($"PASS {exe}\nReport: {reportFile}");
    }
}
