using System.Globalization;

namespace Dn2Cpp;

internal enum TargetSystem { Windows, Linux, Android }
internal enum TargetCpu
{
    Auto, X86, X64, Arm32, Arm64, Ppc64, Ppc64le, Armv5, Mips, Mips64,
    Armv6, RiscV32, RiscV64, Ppc32, Mips32, Mips32le, Mips64le, S390x, LoongArch64, Sparc64, Sh4, LoongArch32
}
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
    internal bool UsesPrivateAndroidPack => System == TargetSystem.Android &&
        Cpu is TargetCpu.Armv5 or TargetCpu.Mips or TargetCpu.Mips64 or TargetCpu.RiscV64;
    internal bool Experimental => UsesPrivateAndroidPack || (System == TargetSystem.Windows && Cpu == TargetCpu.Arm32) || Cpu is
        TargetCpu.Armv5 or TargetCpu.Armv6 or TargetCpu.RiscV32 or TargetCpu.RiscV64 or TargetCpu.Ppc32 or TargetCpu.Mips32
        or TargetCpu.Mips32le or TargetCpu.Mips64 or TargetCpu.Mips64le or TargetCpu.S390x or TargetCpu.LoongArch64 or TargetCpu.Sparc64 or TargetCpu.Sh4 or TargetCpu.LoongArch32;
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
        TargetCpu.X86 or TargetCpu.Arm32 or TargetCpu.Armv5 or TargetCpu.Mips or TargetCpu.Armv6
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
    internal string Libc => System switch
    {
        TargetSystem.Windows => "windows-crt", TargetSystem.Android => "bionic", _ => "glibc"
    };
    // Keep in step with runtime/core/dn2cpp_process_architecture.h. Several
    // Linux ports have a process RID but no .NET 11 Architecture enum value.
    internal int ArchitectureCode => Cpu switch
    {
        TargetCpu.X86 => 0, TargetCpu.X64 => 1, TargetCpu.Arm32 => 2, TargetCpu.Arm64 => 3,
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
        TargetSystem.Linux => "glibc",
        TargetSystem.Android => "android-api",
        _ => throw new InvalidOperationException()
    };
    internal string RidOS => System == TargetSystem.Windows ? "win" : Platform;
    internal string RidArch => Cpu == TargetCpu.Arm32 ? "arm" : Architecture;
    // Linux process identifiers describe the target even when Microsoft ships no runtime pack.
    internal string? RuntimeIdentifier => Cpu == TargetCpu.Auto || UsesPrivateAndroidPack ? null : RidOS + "-" + RidArch;

    // Experimental CoreLib builds have private identities outside the RID graph.
    internal string? ImplementationIdentifier => UsesPrivateAndroidPack ? "windaot-experimental-android-" + Abi : RuntimeIdentifier;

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
            "arm32" when windows => (TargetCpu.Arm32, "windows-armnt", "armv7-thumb2-vfpv3-d32-neon"),
            "arm32" when !windows => (TargetCpu.Arm32, "aapcs32", "arm"),
            "ppc64" when !windows => (TargetCpu.Ppc64, "ppc64", "powerpc64"),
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
        if (windows && cpu == TargetCpu.Arm32)
        {
            // ARMNT denotes an ABI, not a deployment entitlement. The Win32
            // PAL does not implement the restricted Windows RT app model.
            minOS ??= "10.0";
            if (minOS != "10.0")
                throw new ArgumentException("Experimental win-arm requires --min-os 10.0. Windows RT 8.x needs a separate app model.");
        }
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
