using Dn2Cpp;

static void Require(bool result)
{
    if (!result) throw new InvalidOperationException("Unexpected deployment target.");
}

static void Reject(string os, string? cpu, string? abi, string? min)
{
    try { TargetProfile.Resolve(os, cpu, abi, min); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException($"Unexpectedly accepted {os}/{cpu}/{abi}/{min}.");
}

foreach (var (abi, cpu, width, rid) in new (string, string, int, string?)[]
{
    ("armeabi-v7a", "arm32", 32, "android-arm"),
    ("arm64-v8a", "arm64", 64, "android-arm64"),
    ("x86", "x86", 32, "android-x86"),
    ("x86_64", "x64", 64, "android-x64"),
    ("armeabi", "armv5", 32, null),
    ("mips", "mips", 32, null),
    ("mips64", "mips64", 64, null)
})
{
    var p = TargetProfile.Resolve("android", null, abi, null);
    Require(p.Platform == "android" && p.Architecture == cpu && p.PointerBits == width);
    Require(p.Endian == ByteOrder.Little && p.AndroidApi == 24 && p.RuntimeIdentifier == rid);
    Require(p.CLongBits == width && p.NFloatBits == width && p.Libc == "bionic");
    Require(p.DataModel == (width == 32 ? "ILP32" : "LP64"));
    Require(p.Experimental == (rid == null));
    Require(TargetProfile.Resolve("android", cpu, abi, "26").Abi == abi);
    if (!p.Experimental) Require(TargetProfile.Resolve("android", cpu, null, "26").Abi == abi);
    Reject("android", cpu == "x86" ? "arm64" : "x86", abi, "24");
}
var rvAndroid = TargetProfile.Resolve("android", "riscv64", null, null);
Require(rvAndroid is { Cpu: TargetCpu.RiscV64, Abi: "riscv64", AndroidApi: 35, PointerBits: 64,
    Endian: ByteOrder.Little, Experimental: true, UsesPrivateAndroidPack: true, RuntimeIdentifier: null,
    ImplementationIdentifier: "windaot-experimental-android-riscv64", InstructionSet: "rv64gcv_zba_zbb_zbs" });
Require(TargetProfile.Resolve("android", null, "riscv64", "36").AndroidApi == 36);
Require(TargetProfile.Resolve("linux", "riscv64", null, "2.39") is
    { UsesPrivateAndroidPack: false, RuntimeIdentifier: "linux-riscv64", Abi: "lp64d" });
Reject("android", null, "riscv64", "34");
Reject("android", "arm64", "riscv64", "35");
Reject("android", "riscv64", "x86_64", "35");
Reject("android", null, "riscv32", "35");
foreach (string os in new[] { "windows", "linux" })
{
    var p = TargetProfile.Resolve(os, null, null, null);
    Require(p.Cpu == TargetCpu.Auto && p.MinOS == null && p.PointerBits == null);
    Require(p.RuntimeIdentifier == null && p.Endian == ByteOrder.Toolchain);
    Reject(os, "x64", "x86_64", null);
}
Require(TargetProfile.Resolve("windows", "x86", null, "6.1").RuntimeIdentifier == "win-x86");
Require(TargetProfile.Resolve("windows", "arm64", null, "10.0").PointerBits == 64);
Require(TargetProfile.Resolve("windows", "arm32", null, null) is
    { Experimental: true, RuntimeIdentifier: "win-arm", ArchitectureCode: 2, Abi: "windows-armnt",
      InstructionSet: "armv7-thumb2-vfpv3-d32-neon", MinOS: "10.0", Endian: ByteOrder.Little,
      Libc: "windows-crt", DataModel: "ILP32", PointerBits: 32, CLongBits: 32, NFloatBits: 32 });
Require(TargetProfile.Resolve("linux", "arm32", null, "2.17").RuntimeIdentifier == "linux-arm");
Require(TargetProfile.Resolve("linux", "ppc64", null, null).Endian == ByteOrder.Big);
Require(TargetProfile.Resolve("linux", "ppc64le", null, null).Endian == ByteOrder.Little);
foreach (string cpu in new[] { "x64", "arm64", "x86" })
{
    int bits = cpu == "x86" ? 32 : 64;
    var windows = TargetProfile.Resolve("windows", cpu, null, null);
    var linux = TargetProfile.Resolve("linux", cpu, null, null);
    Require(windows.PointerBits == bits && windows.CLongBits == 32 && windows.NFloatBits == bits);
    Require(windows.DataModel == (bits == 64 ? "LLP64" : "ILP32"));
    Require(linux.PointerBits == bits && linux.CLongBits == bits && linux.NFloatBits == bits);
    Require(linux.DataModel == (bits == 64 ? "LP64" : "ILP32") && linux.Libc == "glibc");
}
foreach (string cpu in new[] { "s390x", "ppc64", "ppc32", "mips32", "mips64", "sparc64" })
    Require(TargetProfile.Resolve("linux", cpu, null, null).Endian == ByteOrder.Big);
foreach (var (cpu, bits, abi, arch) in new[]
{
    ("armv5", 32, "aapcs32-soft", 2), ("mips64", 64, "n64", -1), ("mips64le", 64, "n64", -1),
    ("sh4", 32, "sh4-linux", -1), ("loongarch32", 32, "ilp32d", -1)
})
{
    var p = TargetProfile.Resolve("linux", cpu, null, "2.42");
    Require(p.Experimental && p.Abi == abi && p.ArchitectureCode == arch && p.PointerBits == bits &&
        p.CLongBits == bits && p.NFloatBits == bits && p.ImplementationIdentifier == "linux-" + cpu &&
        p.Endian == (cpu == "mips64" ? ByteOrder.Big : ByteOrder.Little) && p.MinOS == "2.42");
    Reject("windows", cpu, null, null);
}
Require(TargetProfile.Resolve("android", null, "mips64", null) is
    { ArchitectureCode: 102, Endian: ByteOrder.Little, ImplementationIdentifier: "windaot-experimental-android-mips64" });
Require(TargetProfile.Resolve("linux", "ppc64", null, null).ArchitectureCode == -1);
Require(TargetProfile.Resolve("linux", "armv6", null, null) is { ArchitectureCode: 7, Abi: "aapcs32-soft" });
Require(TargetProfile.Resolve("android", null, "armeabi", null).ArchitectureCode == 100);
Require(rvAndroid.ArchitectureCode == 9);
Reject("android", "auto", null, null);
Reject("android", "x64", null, "20");
Reject("android", "arm64", null, "024");
Reject("android", null, "armeabi-v7a", "24.0");
Reject("android", null, "android-x86", null);
Reject("linux", "mips", null, null);
Reject("linux", "arm32", null, "24");
Reject("linux", "x64", null, "2.017");
Reject("windows", "arm32", null, "6.3");
Reject("windows", "arm32", "armeabi-v7a", "10.0");
Reject("windows", "arm64", null, "6.1");
Reject("windows", "x64", null, "5.1");
Reject("windows", "x86", null, "2.17");
Console.WriteLine("PASS desktop and Android target profiles");
