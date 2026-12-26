using static ProcessRunner;

internal sealed class NativeToolchain(string target, bool wsl, string? sysroot, bool stress, bool sanitize,
    bool windows = false, bool gcStats = false)
{
    internal Result CheckGcStats(string project, Result result) =>
        gcStats ? GcStats.Check(project, result, windows, stress) : result;

    private static string Latest(string path, string marker)
        => Directory.GetDirectories(path)
            .Where(p => File.Exists(Path.Combine(p, marker)))
            .OrderByDescending(p => Version.TryParse(Path.GetFileName(p), out var v) ? v : new Version())
            .FirstOrDefault() ?? throw new Exception($"No {marker} in {path}.");

    internal void Msvc(string cwd, IEnumerable<string> sources, bool diagnostics = true)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string vswhere = Path.Combine(programFiles, "Microsoft Visual Studio", "Installer", "vswhere.exe");
        var location = Run(cwd, vswhere, ["-latest", "-products", "*", "-requires",
            "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "-property", "installationPath", "-utf8"]).Output.Trim();
        if (location == "") throw new Exception("MSVC tools for x86 and x64 are required.");
        string tools = Latest(Path.Combine(location, "VC", "Tools", "MSVC"), "include/vector");
        string sdk = Path.Combine(programFiles, "Windows Kits", "10");
        string headers = Latest(Path.Combine(sdk, "Include"), "ucrt/stddef.h");
        string libs = Path.Combine(sdk, "Lib", Path.GetFileName(headers));
        string bin = Path.Combine(tools, "bin", "Hostx64", target);
        Dictionary<string, string> env = new()
        {
            ["INCLUDE"] = $"{tools}/include;{headers}/ucrt;{headers}/shared;{headers}/um",
            ["LIB"] = $"{tools}/lib/{target};{libs}/ucrt/{target};{libs}/um/{target}",
            ["PATH"] = bin + ";" + Environment.GetEnvironmentVariable("PATH")
        };
        var args = new List<string> { "/nologo", "/O2", "/permissive-", "/utf-8", "/std:c++14",
            "/GR-", windows ? "/EHsc" : "/EHs-c-", "/Fe:program.exe" };
        if (windows)
        {
            if (diagnostics) args.Add("/DWINDAOT_DIAGNOSTICS");
            args.AddRange(["/bigobj", "ole32.lib", "oleaut32.lib", "user32.lib", "advapi32.lib",
                "shell32.lib", "shlwapi.lib", "xmllite.lib", "bcrypt.lib", "uuid.lib", "urlmon.lib", "winhttp.lib"]);
        }
        if (stress) args.Add("/DWINDAOT_GC_STRESS");
        if (gcStats) args.Add("/DWINDAOT_GC_STATS=1");
        Run(cwd, Path.Combine(bin, "cl.exe"), args.Concat(sources), env);
    }

    private Result Linux(string cwd, string command, IEnumerable<string> args, int? expected = 0, int timeout = 180_000)
    {
        var argv = new List<string>();
        if (sysroot != null)
        {
            argv.Add("PATH=" + sysroot + "/usr/bin:/usr/bin:/bin");
            argv.Add("LD_LIBRARY_PATH=" + sysroot + "/usr/lib/x86_64-linux-gnu");
        }
        argv.Add(command);
        argv.AddRange(args);
        return wsl ? Run(cwd, "wsl.exe", ["--exec", "/usr/bin/env", .. argv], expected: expected, timeout: timeout) :
            Run(cwd, "/usr/bin/env", argv, expected: expected, timeout: timeout);
    }

    internal Result Test(string cwd, bool library, string[] args, int expected = 0)
    {
        string[] sources = library ? ["program.cpp", "driver.cpp"] : ["program.cpp"];
        if (OperatingSystem.IsWindows() && !wsl)
        {
            if (sanitize || target is not ("x86" or "x64")) throw new Exception("Use --wsl for this test.");
            Msvc(cwd, sources);
            return Run(cwd, Path.Combine(cwd, "program.exe"), args, expected: expected);
        }
        string compiler = target switch
        {
            "ppc32" => "powerpc-linux-gnu-g++",
            "ppc64" => "powerpc64-linux-gnu-g++",
            "arm32" => "arm-linux-gnueabihf-g++",
            "arm64" => "aarch64-linux-gnu-g++",
            "x86" => "i686-linux-gnu-g++",
            "x64" when sysroot != null => "x86_64-linux-gnu-g++",
            "x64" => Environment.GetEnvironmentVariable("CXX") ?? "g++",
            _ => throw new Exception($"No test toolchain selected for {target}")
        };
        var flags = new List<string> { "-std=c++11", "-pedantic-errors", "-fno-exceptions", "-fno-rtti", "-ffp-contract=off", "-O2" };
        if (stress) flags.Add("-DWINDAOT_GC_STRESS");
        if (gcStats) flags.Add("-DWINDAOT_GC_STATS=1");
        if (sysroot != null) flags.Add("--sysroot=" + sysroot);
        if (sanitize)
        {
            if (target != "x64") throw new Exception("AddressSanitizer verification uses the x64 host.");
            flags.AddRange(["-O1", "-g", "-fno-omit-frame-pointer", "-fsanitize=address,undefined", "-fno-sanitize-recover=all"]);
        }
        else if (target != "x64" || sysroot != null) flags.Add("-static");
        // Debug information and both sanitizers substantially increase GCC compile time.
        int compileTimeout = sanitize ? 900_000 : 300_000;
        if (wsl)
        {
            // ld updates its output at many small offsets. A Windows-mounted
            // directory can turn each update into a cross-VM round trip.
            // Link on the Linux filesystem, then copy the finished binary once.
            string temporary = Linux(cwd, "/usr/bin/mktemp", ["/tmp/windaot-XXXXXXXXXXXX"]).Output.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(temporary, @"\A/tmp/windaot-[a-zA-Z0-9]{12}\z"))
                throw new InvalidDataException("Unexpected WSL temporary output name.");
            try
            {
                Linux(cwd, compiler, [.. flags, .. sources, "-o", temporary], timeout: compileTimeout);
                Linux(cwd, "/usr/bin/cp", [temporary, "program"]);
            }
            finally
            {
                Linux(cwd, "/usr/bin/unlink", [temporary], expected: null);
            }
        }
        else Linux(cwd, compiler, [.. flags, .. sources, "-o", "program"], timeout: compileTimeout);
        return target switch
        {
            "ppc32" => Linux(cwd, "qemu-ppc", ["./program", .. args], expected),
            "ppc64" => Linux(cwd, "qemu-ppc64", ["./program", .. args], expected),
            "arm32" => Linux(cwd, "qemu-arm", ["./program", .. args], expected),
            "arm64" => Linux(cwd, "qemu-aarch64", ["./program", .. args], expected),
            "x86" => Linux(cwd, "qemu-i386", ["./program", .. args], expected),
            _ => Linux(cwd, "./program", args, expected)
        };
    }
}
