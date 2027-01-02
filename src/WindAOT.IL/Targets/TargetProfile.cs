using System.Globalization;

namespace Dn2Cpp;

internal enum TargetSystem { Windows, Linux, Android, MacOS, IOS, MacCatalyst, TvOS, VisionOS, WatchOS }
internal enum TargetCpu
{
    Auto, X86, X64, Arm32, Arm64, Ppc64, Ppc64le, Armv5, Mips, Mips64,
    Armv6, RiscV32, RiscV64, Ppc32, Mips32, Mips32le, Mips64le, S390x, LoongArch64, Sparc64, Sh4, LoongArch32, Armv7k, Arm64_32
}
internal enum ByteOrder { Toolchain, Little, Big }

// Deployment choices do not create new framework RIDs. Keep the OS contract,
// the PE version and the SDK separate (in particular for Windows 10 builds).
internal sealed record WindowsTarget(string Model, string? Sdk, string? Toolset, string? DeviceFamily,
    string? Minimum, string? Subsystem, string? Device)
{
    internal bool Packaged => Model != "desktop";
    internal string Package => Model switch { "desktop" => "none", "phone80" => "xap", _ => "appx" };

    internal static WindowsTarget Resolve(TargetCpu cpu, string? minimum, string? model,
        string? sdk, string? toolset, string? family)
    {
        model = model?.ToLowerInvariant() switch { null => "desktop", "uap" => "uwp", var m => m };
        if (family != null && model != "uwp")
            throw new ArgumentException("--windows-family selects a UWP device family.");
        if (model != "desktop" && cpu == TargetCpu.Auto)
            throw new ArgumentException("A packaged Windows application requires a concrete CPU.");
        if (model is "uwp" or "desktop")
        {
            if (toolset == "v141_xp")
            {
                if (model != "desktop" || cpu is not (TargetCpu.X86 or TargetCpu.X64))
                    throw new ArgumentException("v141_xp requires an x86 or x64 Windows desktop target.");
            }
            else if (toolset is not (null or "v140" or "v141" or "v142" or "v143" or "v145"))
                throw new ArgumentException("Use a Windows 10 MSVC toolset (v140, v141, v142, v143 or v145).");
            if (sdk != null) WindowsVersion(sdk, "--windows-sdk");
            if (model == "desktop")
            {
                minimum ??= cpu switch
                {
                    TargetCpu.X86 or TargetCpu.X64 => "6.1",
                    TargetCpu.Arm32 => "6.2",
                    TargetCpu.Arm64 => "10.0",
                    _ => null // No CPU selected yet.
                };
                return new(model, sdk, toolset, null, minimum, minimum, null);
            }

            string name = family?.ToLowerInvariant() switch
            {
                null or "universal" => "Windows.Universal",
                "desktop" => "Windows.Desktop",
                "mobile" => "Windows.Mobile",
                _ => throw new ArgumentException("Use --windows-family universal, desktop or mobile.")
            };
            bool mobile = name == "Windows.Mobile";
            if (mobile && cpu is not (TargetCpu.X86 or TargetCpu.Arm32))
                throw new ArgumentException("Windows 10 Mobile requires x86 (emulator) or arm32 (device).");
            if (sdk == null)
                throw new ArgumentException("Select the UWP build SDK with --windows-sdk 10.0.<build>.0.");
            if (minimum == null || minimum == "10.0")
                minimum = mobile ? "10.0.10586.0" : "10.0.10240.0";
            var version = WindowsVersion(minimum, "--min-os");
            if (version > WindowsVersion(sdk, "--windows-sdk") || (mobile && version.Build > 15254))
                throw new ArgumentException($"Windows minimum {minimum} exceeds the SDK or selected device family.");
            return new(model, sdk, toolset, name, minimum, "10.0", mobile ? PhoneDevice(cpu) : null);
        }
        if (model is not ("store" or "phone81" or "phone80"))
            throw new ArgumentException("Use --windows-model desktop, uwp (uap), store, phone81 or phone80.");
        if (cpu == TargetCpu.Arm64 || (model != "store" && cpu == TargetCpu.X64))
            throw new ArgumentException($"Unsupported CPU for {model}. Select x86 or arm32, or x64 for Store.");
        string kit = model switch
        {
            "phone80" => "8.0",
            "phone81" => "8.1",
            _ => sdk ?? (minimum == "6.2" ? "8.0" : "8.1")
        };
        string os = kit == "8.0" ? "6.2" : "6.3";
        string required = model switch
        {
            "phone80" => "v110_wp80", "phone81" => "v120_wp81",
            _ => kit == "8.0" ? "v110" : "v120"
        };
        if (kit is not ("8.0" or "8.1") || (sdk != null && sdk != kit) ||
            (minimum != null && minimum != os) || (toolset != null && toolset != required))
            throw new ArgumentException($"Use a matching 8.0 or 8.1 SDK, OS and CRT for {model} " +
                $"(8.0 uses 6.2, 8.1 uses 6.3, required toolset {required}).");
        return new(model, kit, required, null, os, os, model == "store" ? null : PhoneDevice(cpu));
    }

    private static string PhoneDevice(TargetCpu cpu) => cpu == TargetCpu.X86 ? "emulator" : "device";

    private static Version WindowsVersion(string text, string option)
    {
        if (!Version.TryParse(text, out var value) || value.ToString() != text ||
            value is not { Major: 10, Minor: 0, Build: >= 10240 and <= 65535, Revision: >= 0 and <= 65535 })
            throw new ArgumentException($"Use {option} 10.0.<build>.<revision>, e.g. 10.0.22621.0.");
        return value;
    }
}

// One Apple export has one Mach-O platform, CPU and minimum OS. The SDK
// version selects the build tools and is independent of the runtime pack.
// Keep app lifecycle choices out of the ABI (an iOS library has no UIKit host).
internal sealed record AppleTarget(string SdkName, string? SdkVersion, string NativeArchitecture,
    string RidOS, string CMakeSystem, int MachPlatform, bool Simulator)
{
    internal string Sdk => SdkName + SdkVersion;
    internal bool MacBundle => MachPlatform is 1 or 6;
    internal bool HasWorkload => MachPlatform is 1 or 2 or 3 or 6 or 7 or 8;

    internal static TargetSystem? SystemFor(string? platform) => platform switch
    {
        "osx" or "macos" => TargetSystem.MacOS,
        "ios" or "iossimulator" => TargetSystem.IOS,
        "maccatalyst" => TargetSystem.MacCatalyst,
        "tvos" or "tvossimulator" => TargetSystem.TvOS,
        "visionos" or "visionossimulator" => TargetSystem.VisionOS,
        "watchos" or "watchossimulator" => TargetSystem.WatchOS,
        _ => null
    };

    internal static Version VersionNumber(string text, string option)
    {
        if (!Version.TryParse(text, out var value) || value.ToString() != text ||
            value is not { Major: > 0 and <= 65535, Minor: <= 99, Build: <= 99, Revision: -1 })
            throw new ArgumentException($"Use {option} major.minor[.patch], e.g. 15.0.");
        return new Version(value.Major, value.Minor, Math.Max(value.Build, 0));
    }
}

/// <summary>
/// Describes the emitted code. The conversion host and available runtime
/// packs are deliberately outside the target's identity. Auto leaves
/// the CPU facts open for one desktop export built by several toolchains.
/// </summary>
internal sealed class TargetProfile
{
    internal TargetSystem System { get; }
    internal TargetCpu Cpu { get; }
    internal string Abi { get; }
    internal string InstructionSet { get; }
    internal string? MinOS { get; }
    internal WindowsTarget? Windows { get; }
    internal AppleTarget? Apple { get; }
    internal bool IsApple => Apple != null;
    internal int AndroidApi { get; }
    internal bool UsesPrivateAndroidPack => System == TargetSystem.Android &&
        Cpu is TargetCpu.Armv5 or TargetCpu.Mips or TargetCpu.Mips64 or TargetCpu.RiscV64;
    internal bool Experimental => (System == TargetSystem.Linux && Libc != "glibc") || IsApple && PointerBits == 32 || Windows is { Packaged: true } || UsesPrivateAndroidPack || (System == TargetSystem.Windows && Cpu == TargetCpu.Arm32) || Cpu is
        TargetCpu.Armv5 or TargetCpu.Armv6 or TargetCpu.RiscV32 or TargetCpu.RiscV64 or TargetCpu.Ppc32 or TargetCpu.Mips32
        or TargetCpu.Mips32le or TargetCpu.Mips64 or TargetCpu.Mips64le or TargetCpu.S390x or TargetCpu.LoongArch64 or TargetCpu.Sparc64 or TargetCpu.Sh4 or TargetCpu.LoongArch32;
    internal string Platform => System switch
    {
        TargetSystem.Windows => "windows",
        TargetSystem.Linux => "linux",
        TargetSystem.Android => "android",
        TargetSystem.MacOS => "macos",
        TargetSystem.IOS => "ios",
        TargetSystem.MacCatalyst => "maccatalyst",
        TargetSystem.TvOS => "tvos",
        TargetSystem.VisionOS => "visionos",
        TargetSystem.WatchOS => "watchos",
        _ => throw new InvalidOperationException()
    };
    internal string Architecture => Cpu switch
    {
        TargetCpu.Auto => "auto",
        TargetCpu.X86 => "x86", TargetCpu.X64 => "x64",
        TargetCpu.Arm32 => "arm32", TargetCpu.Arm64 => "arm64",
        TargetCpu.Armv7k => "armv7k", TargetCpu.Arm64_32 => "arm64_32",
        TargetCpu.Ppc64 => "ppc64", TargetCpu.Ppc64le => "ppc64le", TargetCpu.Ppc32 => "ppc32",
        TargetCpu.Armv6 => "armv6", TargetCpu.RiscV32 => "riscv32", TargetCpu.RiscV64 => "riscv64",
        TargetCpu.Mips32 => "mips32", TargetCpu.Mips32le => "mips32le", TargetCpu.S390x => "s390x",
        TargetCpu.LoongArch32 => "loongarch32", TargetCpu.LoongArch64 => "loongarch64", TargetCpu.Sparc64 => "sparc64", TargetCpu.Sh4 => "sh4",
        TargetCpu.Armv5 => "armv5", TargetCpu.Mips => "mips", TargetCpu.Mips64 => "mips64", TargetCpu.Mips64le => "mips64le",
        _ => throw new InvalidOperationException()
    };
    internal int? PointerBits => Cpu switch
    {
        TargetCpu.Auto => null,
        TargetCpu.X86 or TargetCpu.Arm32 or TargetCpu.Armv7k or TargetCpu.Arm64_32 or TargetCpu.Armv5 or TargetCpu.Mips or TargetCpu.Armv6
            or TargetCpu.RiscV32 or TargetCpu.Ppc32 or TargetCpu.Mips32 or TargetCpu.Mips32le or TargetCpu.Sh4 or TargetCpu.LoongArch32 => 32,
        _ => 64
    };
    internal ByteOrder Endian => Cpu switch
    {
        TargetCpu.Auto => ByteOrder.Toolchain,
        TargetCpu.Mips64 when System == TargetSystem.Linux => ByteOrder.Big,
        TargetCpu.Ppc64 or TargetCpu.Ppc32 or TargetCpu.Mips32 or TargetCpu.S390x or TargetCpu.Sparc64 => ByteOrder.Big,
        _ => ByteOrder.Little
    };
    // C long is 32 bits on Win64. NFloat follows the pointer size on all
    // supported ABIs, independently of the width of C long.
    internal string DataModel => PointerBits switch
    {
        null => "toolchain", 32 => "ILP32", _ => System == TargetSystem.Windows ? "LLP64" : "LP64"
    };
    internal int? CLongBits => System == TargetSystem.Windows ? 32 : PointerBits;
    internal int? NFloatBits => PointerBits;
    internal string Libc { get; }
    // Keep in step with runtime/core/dn2cpp_process_architecture.h. Several
    // Linux ports have a process RID but no .NET 11 Architecture enum value.
    internal int ArchitectureCode => Cpu switch
    {
        TargetCpu.X86 => 0, TargetCpu.X64 => 1, TargetCpu.Arm32 or TargetCpu.Armv7k => 2, TargetCpu.Arm64 or TargetCpu.Arm64_32 => 3,
        TargetCpu.S390x => 5, TargetCpu.LoongArch64 => 6, TargetCpu.Armv6 => 7,
        TargetCpu.Ppc64le => 8, TargetCpu.RiscV64 => 9,
        TargetCpu.Armv5 when System == TargetSystem.Linux => 2,
        TargetCpu.Armv5 when System == TargetSystem.Android => 100,
        TargetCpu.Mips when System == TargetSystem.Android => 101,
        TargetCpu.Mips64 when System == TargetSystem.Android => 102,
        _ => -1
    };
    internal string BaselineKind => System switch
    {
        TargetSystem.Windows => "windows",
        TargetSystem.Linux => Libc,
        TargetSystem.Android => "android-api",
        _ when IsApple => "apple-deployment-target",
        _ => throw new InvalidOperationException()
    };
    internal string RidOS => System == TargetSystem.Windows ? "win" : Apple?.RidOS ?? Platform;
    internal string RidArch => Cpu == TargetCpu.Arm32 ? "arm" : Architecture;
    // Linux process identifiers describe the target even when Microsoft ships no runtime pack.
    internal string? RuntimeIdentifier => Cpu == TargetCpu.Auto || UsesPrivateAndroidPack ? null : RidOS + (System == TargetSystem.Linux && Libc != "glibc" ? "-" + Libc + "-" : "-") + RidArch;

    // Experimental CoreLib builds have private identities outside the RID graph.
    internal string? ImplementationIdentifier => UsesPrivateAndroidPack ? "windaot-experimental-android-" + Abi : RuntimeIdentifier;

    private TargetProfile(TargetSystem system, TargetCpu cpu, string abi, string isa,
                          string? minOS, int api = 0, WindowsTarget? windows = null, AppleTarget? apple = null,
                          string? linuxLibc = null)
    {
        System = system;
        Cpu = cpu;
        Abi = abi;
        InstructionSet = isa;
        MinOS = minOS;
        AndroidApi = api;
        Libc = system switch
        {
            TargetSystem.Windows => "windows-crt", TargetSystem.Android => "bionic",
            _ when apple != null => "libSystem", _ => linuxLibc ?? "glibc"
        };
        Windows = windows;
        Apple = apple;
    }

    internal static TargetProfile Resolve(string platform, string? architecture, string? abi, string? minOS,
        string? windowsModel = null, string? windowsSdk = null, string? windowsToolset = null, string? windowsFamily = null,
        string? linuxLibc = null, string? appleSdk = null)
    {
        if (linuxLibc != null && (platform != "linux" || linuxLibc is not ("glibc" or "musl" or "bionic")))
            throw new ArgumentException("--linux-libc glibc, musl or bionic requires --platform linux.");
        if (linuxLibc is "musl" or "bionic" && minOS != null)
            throw new ArgumentException("--min-os sets a glibc symbol-version ceiling, not a non-glibc version.");
        if (linuxLibc == "bionic" && architecture is not ("x64" or "arm64" or "x86" or "arm32"))
            throw new ArgumentException("Linux Bionic requires an explicit x64, arm64, x86 or arm32 target.");
        if (linuxLibc == "musl" && architecture is not ("x64" or "arm64" or "x86" or "arm32" or "riscv64" or "s390x" or "ppc64le" or "ppc64" or "loongarch64" or "armv5" or "armv6" or "mips64" or "mips64le" or "mips32le" or "mips32" or "riscv32" or "ppc32" or "sh4"))
            throw new ArgumentException("The experimental musl targets are x64, arm64, x86, arm32, riscv64, s390x, ppc64le, ppc64, loongarch64, armv5, armv6, mips64, mips64le, mips32le, mips32, riscv32, ppc32 and sh4.");
        if (platform != "windows" && (windowsModel ?? windowsSdk ?? windowsToolset ?? windowsFamily) != null)
            throw new ArgumentException("Windows deployment options require --platform windows.");
        if (AppleTarget.SystemFor(platform) is { } appleSystem)
            return ResolveApple(appleSystem, platform, architecture, abi, minOS, appleSdk);
        if (appleSdk != null) throw new ArgumentException("--apple-sdk requires an Apple platform.");
        if (platform == "android") return Android(architecture, abi, minOS);
        if (abi != null) throw new ArgumentException("--abi selects an Android or Apple ABI. Use --target for desktop architectures.");
        TargetSystem os = platform switch
        {
            "windows" => TargetSystem.Windows,
            "linux" => TargetSystem.Linux,
            _ => throw new ArgumentException($"Unsupported target platform '{platform}'.")
        };
        bool windows = os == TargetSystem.Windows;
        (TargetCpu cpu, string nativeAbi, string isa) = architecture switch
        {
            null or "auto" => (TargetCpu.Auto, "toolchain", "toolchain"),
            "x86" => (TargetCpu.X86, windows ? "win32" : "sysv-i386", "x86"),
            "x64" => (TargetCpu.X64, windows ? "win64" : "sysv-amd64", "x86-64"),
            "arm64" => (TargetCpu.Arm64, windows ? "windows-arm64" : "aapcs64", "armv8-a"),
            "arm32" when windows => (TargetCpu.Arm32, "windows-armnt", "armv7-thumb2-vfpv3-d32-neon"),
            "arm32" when linuxLibc == "bionic" => (TargetCpu.Arm32, "aapcs32-softfp", "armv7-a"),
            "arm32" when !windows => (TargetCpu.Arm32, "aapcs32", "arm"),
            "ppc64" when !windows => (TargetCpu.Ppc64, linuxLibc == "musl" ? "ppc64-elfv2" : "ppc64", "powerpc64"),
            "ppc64le" when !windows => (TargetCpu.Ppc64le, "ppc64le", "powerpc64le"),
            "armv5" when !windows => (TargetCpu.Armv5, "aapcs32-soft", "armv5te"),
            "armv6" when !windows => (TargetCpu.Armv6, "aapcs32-soft", "armv6"),
            "riscv32" when !windows => (TargetCpu.RiscV32, "ilp32d", "riscv32"),
            "riscv64" when !windows => (TargetCpu.RiscV64, "lp64d", "riscv64"),
            "ppc32" when !windows => (TargetCpu.Ppc32, "ppc32", "powerpc"),
            "mips32" when !windows => (TargetCpu.Mips32, "o32", "mips32"),
            "mips32le" when !windows => (TargetCpu.Mips32le, "o32", "mips32"),
            "mips64" when !windows => (TargetCpu.Mips64, "n64", "mips64"),
            "mips64le" when !windows => (TargetCpu.Mips64le, "n64", "mips64"),
            "s390x" when !windows => (TargetCpu.S390x, "s390x", "z/Architecture"),
            "loongarch32" when !windows => (TargetCpu.LoongArch32, "ilp32d", "loongarch32"),
            "loongarch64" when !windows => (TargetCpu.LoongArch64, "lp64d", "loongarch64"),
            "sh4" when !windows => (TargetCpu.Sh4, "sh4-linux", "sh4"),
            "sparc64" when !windows => (TargetCpu.Sparc64, "sparcv9", "sparcv9"),
            _ => throw new ArgumentException($"Unsupported {platform} target '{architecture}'.")
        };
        WindowsTarget? deployment = windows ? WindowsTarget.Resolve(cpu, minOS, windowsModel,
            windowsSdk, windowsToolset, windowsFamily) : null;
        if (deployment is { Packaged: true })
            return new TargetProfile(os, cpu, nativeAbi, isa, deployment.Minimum, windows: deployment);
        if (deployment != null) minOS = deployment.Minimum;
        if (windows && cpu == TargetCpu.Arm32 && minOS is not ("6.2" or "6.3" or "10.0"))
            throw new ArgumentException("Windows ARM32 desktop requires --min-os 6.2, 6.3 or 10.0.");
        if (minOS != null)
        {
            if (windows)
            {
                if (minOS is not ("5.1" or "5.2" or "6.0" or "6.1" or "6.2" or "6.3" or "10.0"))
                    throw new ArgumentException("Use a Windows major.minor version for --min-os, for example 10.0.");
                if (cpu == TargetCpu.Arm64 && minOS != "10.0" || cpu == TargetCpu.X64 && minOS == "5.1")
                    throw new ArgumentException($"Windows {minOS} does not provide the selected {architecture} ABI.");
            }
            else if (!minOS.StartsWith("2.", StringComparison.Ordinal) || !Number(minOS[2..], out _))
                throw new ArgumentException("For Linux --min-os specifies a glibc ABI ceiling such as 2.17.");
        }
        return new TargetProfile(os, cpu, nativeAbi, isa, minOS, windows: deployment, linuxLibc: linuxLibc);
    }

    private static TargetProfile ResolveApple(TargetSystem system, string platform, string? architecture, string? abi,
        string? minimum, string? sdk)
    {
        bool mac = system == TargetSystem.MacOS;
        bool catalyst = system == TargetSystem.MacCatalyst;
        bool simulator = platform.EndsWith("simulator", StringComparison.Ordinal);
        string family = simulator ? platform[..^"simulator".Length] : platform;
        static string? CpuName(string? name) => name switch
        {
            "x86_64" => "x64", "i386" => "x86", "arm" or "armv7" => "arm32", _ => name
        };
        architecture = CpuName(architecture);
        // Accept complete RIDs and round-trip the native ABI in windaot.json.
        // Never infer the platform from the CPU in an explicitly selected RID.
        if (abi != null && abi.Contains('-'))
        {
            string[] parts = abi.Split('-', 2);
            if (AppleTarget.SystemFor(parts[0]) != system)
                throw new ArgumentException($"Invalid ABI '{abi}' for {platform}.");
            abi = mac || catalyst ? parts[0] :
                parts[0].EndsWith("simulator", StringComparison.Ordinal) ? "simulator" : "device";
            string cpuName = CpuName(parts[1])!;
            if (cpuName is "" or "auto" || (architecture is not (null or "auto") && architecture != cpuName))
                throw new ArgumentException("The Apple ABI and --target must select the same CPU.");
            architecture = cpuName;
        }
        if (architecture is null or "auto") architecture = "arm64";
        if (mac || catalyst)
        {
            if (abi != null && AppleTarget.SystemFor(abi) != system)
                throw new ArgumentException($"{platform} has no device/simulator ABI. Use --target x64 or arm64.");
        }
        else
        {
            if (abi is not (null or "device" or "simulator") || simulator && abi == "device")
                throw new ArgumentException($"Use --platform {family} with --abi device or simulator.");
            simulator |= abi == "simulator" || abi == null && architecture == "x64";
        }

        // Defaults match the normal pack/toolchain. Earlier deployments are
        // allowed with a compatible SDK, PAL and application host.
        (string defaultMinimum, string earliest) = (system, simulator, architecture) switch
        {
            (TargetSystem.MacOS, _, "x64") => ("14.0", "10.5"),
            (TargetSystem.MacOS, _, "arm64") => ("14.0", "11.0"),
            (TargetSystem.IOS, true, "x64") => ("15.0", "7.0"),
            (TargetSystem.IOS, true, "arm64") => ("15.0", "14.0"),
            (TargetSystem.IOS, false, "arm64") => ("15.0", "7.0"),
            (TargetSystem.MacCatalyst, _, "x64") => ("17.0", "13.1"),
            (TargetSystem.MacCatalyst, _, "arm64") => ("17.0", "14.0"),
            (TargetSystem.TvOS, true, "arm64") => ("15.0", "14.0"),
            (TargetSystem.TvOS, true, "x64") or (TargetSystem.TvOS, false, "arm64") => ("15.0", "9.0"),
            (TargetSystem.VisionOS, _, "arm64") => ("1.0", "1.0"),
            (TargetSystem.WatchOS, true, "x86") => ("2.0", "2.0"),
            (TargetSystem.WatchOS, true, "arm64") => ("9.0", "7.0"),
            (TargetSystem.WatchOS, true, "x64") => ("9.0", "2.0"),
            (TargetSystem.WatchOS, false, "arm64") => ("26.0", "26.0"),
            (TargetSystem.WatchOS, false, "arm64_32") => ("9.0", "5.0"),
            (TargetSystem.WatchOS, false, "armv7k") => ("8.0", "2.0"),
            (TargetSystem.MacOS, _, "x86") => ("10.9", "10.4"),
            (TargetSystem.IOS, false, "arm32") => ("8.0", "3.0"),
            (TargetSystem.IOS, false, "armv6") => ("4.2", "1.0"),
            _ => throw new ArgumentException($"Unsupported {family} {(simulator ? "simulator " : "")}target '{architecture}'.")
        };
        (TargetCpu cpu, string native, string isa) = architecture switch
        {
            "x64" => (TargetCpu.X64, "x86_64", "x86-64"),
            "arm64" => (TargetCpu.Arm64, "arm64", "armv8-a"),
            "arm64_32" => (TargetCpu.Arm64_32, "arm64_32", "armv8-a"),
            "armv7k" => (TargetCpu.Armv7k, "armv7k", "armv7k"),
            "arm32" => (TargetCpu.Arm32, "armv7", "armv7-a"),
            "armv6" => (TargetCpu.Armv6, "armv6", "armv6"),
            "x86" => (TargetCpu.X86, "i386", "i386"),
            _ => throw new InvalidOperationException()
        };
        minimum ??= defaultMinimum;
        var version = AppleTarget.VersionNumber(minimum, "--min-os");
        if (version < Version.Parse(earliest) || mac && cpu == TargetCpu.X86 && version >= new Version(10, 15)
            || cpu == TargetCpu.Arm32 && version.Major >= 11 || cpu == TargetCpu.Armv6 && version.Major >= 5
            || cpu == TargetCpu.Armv7k && version.Major >= 9)
            throw new ArgumentException($"Unsupported --min-os {minimum} for {platform} {native}.");
        // Catalyst deployment is an iOS version, while --apple-sdk names
        // macOS. CMake checks the SDK's own iOSMac version map.
        if (sdk != null && version > AppleTarget.VersionNumber(sdk, "--apple-sdk") && !catalyst)
            throw new ArgumentException($"The Apple SDK {sdk} is older than the deployment target {minimum}.");

        (string sdkName, string cmake, int mach) = system switch
        {
            TargetSystem.MacOS => ("macosx", "Darwin", 1),
            TargetSystem.MacCatalyst => ("macosx", "Darwin", 6),
            TargetSystem.IOS => simulator ? ("iphonesimulator", "iOS", 7) : ("iphoneos", "iOS", 2),
            TargetSystem.TvOS => simulator ? ("appletvsimulator", "tvOS", 8) : ("appletvos", "tvOS", 3),
            TargetSystem.VisionOS => simulator ? ("xrsimulator", "visionOS", 12) : ("xros", "visionOS", 11),
            TargetSystem.WatchOS => simulator ? ("watchsimulator", "watchOS", 9) : ("watchos", "watchOS", 4),
            _ => throw new InvalidOperationException()
        };
        string ridOS = mac ? "osx" : simulator ? family + "simulator" : family;
        var apple = new AppleTarget(sdkName, sdk, native, ridOS, cmake, mach, simulator);
        return new TargetProfile(system, cpu,
            (mac ? "macos" : ridOS) + "-" + native, isa, minimum, apple: apple);
    }

    private static TargetProfile Android(string? architecture, string? abi, string? minOS)
    {
        // One compilation consumes one ABI-specific implementation pack.
        abi ??= architecture switch
        {
            "x86" => "x86", "x64" => "x86_64", "arm32" => "armeabi-v7a", "arm64" => "arm64-v8a",
            "riscv64" => "riscv64",
            _ => throw new ArgumentException("Android requires an explicit --abi or --target architecture.")
        };
        (TargetCpu cpu, string isa) = abi switch
        {
            "armeabi-v7a" => (TargetCpu.Arm32, "armv7-a+neon"),
            "arm64-v8a" => (TargetCpu.Arm64, "armv8-a"),
            "x86" => (TargetCpu.X86, "i686+ssse3"),
            "x86_64" => (TargetCpu.X64, "x86-64-v2"),
            "armeabi" => (TargetCpu.Armv5, "armv5te"),
            "mips" => (TargetCpu.Mips, "mips32"),
            "mips64" => (TargetCpu.Mips64, "mips64r6"),
            // r27d Clang defaults to RVV 1.0 (VLEN >= 128) and these bit-manipulation extensions.
            "riscv64" => (TargetCpu.RiscV64, "rv64gcv_zba_zbb_zbs"),
            _ => throw new ArgumentException($"Unknown Android ABI '{abi}'.")
        };
        minOS ??= cpu == TargetCpu.RiscV64 ? "35" : "24";
        if (!Number(minOS, out int api) || api < 1 || api > 999 ||
            (cpu is TargetCpu.Arm64 or TargetCpu.X64 or TargetCpu.Mips64 && api < 21))
            throw new ArgumentException($"Invalid Android --min-os '{minOS}' for {abi}. Use a supported integer API level.");
        if (cpu == TargetCpu.RiscV64 && api < 35)
            throw new ArgumentException("Experimental Android riscv64 requires --min-os 35 or later.");
        var profile = new TargetProfile(TargetSystem.Android, cpu, abi, isa, minOS, api);
        if (architecture != null && architecture != profile.Architecture)
            throw new ArgumentException($"Android {abi} requires --target {profile.Architecture}, got '{architecture}'.");
        return profile;
    }

    private static bool Number(string value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
        value == number.ToString(CultureInfo.InvariantCulture);
}
