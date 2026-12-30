using System.Globalization;

namespace Dn2Cpp;

internal enum TargetSystem { Windows, Linux, Android }
internal enum TargetCpu { Auto, X86, X64, Arm32, Arm64, Ppc64, Ppc64le, Armv5, Mips, Mips64 }
internal enum ByteOrder { Toolchain, Little, Big }

/// <summary>
/// Describes the emitted code. The conversion host, SDK version and available
/// runtime packs are deliberately outside the target's identity. Auto leaves
/// the CPU facts open for one desktop export built by several toolchains.
/// </summary>
internal sealed class TargetProfile
{
    internal TargetSystem System { get; }
    internal TargetCpu Cpu { get; }
    internal string Abi { get; }
    internal string InstructionSet { get; }
    internal string? MinOS { get; }
    internal int AndroidApi { get; }
    internal bool Experimental => Cpu is TargetCpu.Armv5 or TargetCpu.Mips or TargetCpu.Mips64;
    internal string Platform => System switch
    {
        TargetSystem.Windows => "windows",
        TargetSystem.Linux => "linux",
        TargetSystem.Android => "android",
        _ => throw new InvalidOperationException()
    };
    internal string Architecture => Cpu switch
    {
        TargetCpu.Auto => "auto",
        TargetCpu.X86 => "x86", TargetCpu.X64 => "x64",
        TargetCpu.Arm32 => "arm32", TargetCpu.Arm64 => "arm64",
        TargetCpu.Ppc64 => "ppc64", TargetCpu.Ppc64le => "ppc64le",
        TargetCpu.Armv5 => "armv5", TargetCpu.Mips => "mips", TargetCpu.Mips64 => "mips64",
        _ => throw new InvalidOperationException()
    };
    internal int? PointerBits => Cpu switch
    {
        TargetCpu.Auto => null,
        TargetCpu.X86 or TargetCpu.Arm32 or TargetCpu.Armv5 or TargetCpu.Mips => 32,
        _ => 64
    };
    internal ByteOrder Endian => Cpu switch
    {
        TargetCpu.Auto => ByteOrder.Toolchain,
        TargetCpu.Ppc64 => ByteOrder.Big,
        _ => ByteOrder.Little
    };
    internal string BaselineKind => System switch
    {
        TargetSystem.Windows => "windows",
        TargetSystem.Linux => "glibc",
        TargetSystem.Android => "android-api",
        _ => throw new InvalidOperationException()
    };
    internal string RidOS => System == TargetSystem.Windows ? "win" : Platform;
    internal string RidArch => Cpu == TargetCpu.Arm32 ? "arm" : Architecture;
    // Do not invent a Microsoft runtime identifier for an experimental ABI.
    internal string? RuntimeIdentifier => Cpu == TargetCpu.Auto || Experimental ? null : RidOS + "-" + RidArch;

    // Experimental CoreLib builds have private identities outside the RID graph.
    internal string? ImplementationIdentifier => Experimental ? "windaot-experimental-android-" + Abi : RuntimeIdentifier;

    private TargetProfile(TargetSystem system, TargetCpu cpu, string abi, string isa,
                          string? minOS, int api = 0)
    {
        System = system;
        Cpu = cpu;
        Abi = abi;
        InstructionSet = isa;
        MinOS = minOS;
        AndroidApi = api;
    }

    internal static TargetProfile Resolve(string platform, string? architecture, string? abi, string? minOS)
    {
        if (platform == "android") return Android(architecture, abi, minOS);
        if (abi != null) throw new ArgumentException("--abi selects an Android ABI. Use --target for desktop architectures.");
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
            "arm32" when !windows => (TargetCpu.Arm32, "aapcs32", "arm"),
            "ppc64" when !windows => (TargetCpu.Ppc64, "ppc64", "powerpc64"),
            "ppc64le" when !windows => (TargetCpu.Ppc64le, "ppc64le", "powerpc64le"),
            _ => throw new ArgumentException($"Unsupported {platform} target '{architecture}'.")
        };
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
        return new TargetProfile(os, cpu, nativeAbi, isa, minOS);
    }

    private static TargetProfile Android(string? architecture, string? abi, string? minOS)
    {
        // One compilation consumes one ABI-specific implementation pack.
        abi ??= architecture switch
        {
            "x86" => "x86", "x64" => "x86_64", "arm32" => "armeabi-v7a", "arm64" => "arm64-v8a",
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
            _ => throw new ArgumentException($"Unknown Android ABI '{abi}'.")
        };
        minOS ??= "24";
        if (!Number(minOS, out int api) || api < 1 || api > 999 ||
            (cpu is TargetCpu.Arm64 or TargetCpu.X64 or TargetCpu.Mips64 && api < 21))
            throw new ArgumentException($"Invalid Android --min-os '{minOS}' for {abi}. Use a supported integer API level.");
        var profile = new TargetProfile(TargetSystem.Android, cpu, abi, isa, minOS, api);
        if (architecture != null && architecture != profile.Architecture)
            throw new ArgumentException($"Android {abi} requires --target {profile.Architecture}, got '{architecture}'.");
        return profile;
    }

    private static bool Number(string value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
        value == number.ToString(CultureInfo.InvariantCulture);
}
