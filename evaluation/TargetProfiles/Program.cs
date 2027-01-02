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
foreach (var (cpu, defaultOS, oldest) in new[] {
    ("x86", "6.1", "5.1"), ("x64", "6.1", "5.2"), ("arm32", "6.2", "6.2"), ("arm64", "10.0", "10.0")
})
{
    foreach (string? requested in new string?[] { null, oldest, "10.0" })
    {
        var desktop = TargetProfile.Resolve("windows", cpu, null, requested);
        string expected = requested ?? defaultOS;
        Require(desktop.MinOS == expected && desktop.Windows is { Model: "desktop", Package: "none" } target
            && target.Minimum == expected && target.Subsystem == expected);
    }
}
Require(TargetProfile.Resolve("windows", "arm64", null, "10.0").PointerBits == 64);
Require(TargetProfile.Resolve("windows", "arm32", null, null) is
    { Experimental: true, RuntimeIdentifier: "win-arm", ArchitectureCode: 2, Abi: "windows-armnt",
      InstructionSet: "armv7-thumb2-vfpv3-d32-neon", MinOS: "6.2", Endian: ByteOrder.Little,
      Windows: { Model: "desktop", Minimum: "6.2", Subsystem: "6.2" },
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
foreach (string version in new[] { "6.2", "6.3", "10.0" })
{
    var arm = TargetProfile.Resolve("windows", "arm32", null, version);
    Require(arm is { RuntimeIdentifier: "win-arm", Abi: "windows-armnt", Windows.Model: "desktop" }
        && arm.MinOS == version && arm.Windows.Minimum == version && arm.Windows.Subsystem == version);
}
Reject("windows", "arm32", null, "6.1");
Reject("windows", "arm64", null, "6.3");
Reject("windows", "arm32", "armeabi-v7a", "10.0");
Reject("windows", "arm64", null, "6.1");
Reject("windows", "x64", null, "5.1");
Reject("windows", "x86", null, "2.17");
foreach (string cpu in new[] { "x64", "arm64", "x86", "arm32", "riscv64", "s390x", "ppc64le", "ppc64", "loongarch64", "armv5", "armv6", "mips64", "mips64le", "mips32le", "mips32", "riscv32", "ppc32", "sh4" })
{
    var p = TargetProfile.Resolve("linux", cpu, null, null, linuxLibc: "musl");
    Require(p is { Experimental: true, Libc: "musl", BaselineKind: "musl", Platform: "linux" });
    Require(p.RuntimeIdentifier == "linux-musl-" + (cpu == "arm32" ? "arm" : cpu));
    Require(p.Abi == (cpu == "ppc64" ? "ppc64-elfv2" : TargetProfile.Resolve("linux", cpu, null, null).Abi));
}
foreach (string cpu in new[] { "x64", "arm64", "x86", "arm32" })
{
    var p = TargetProfile.Resolve("linux", cpu, null, null, linuxLibc: "bionic");
    Require(p is { Experimental: true, Libc: "bionic", BaselineKind: "bionic", Platform: "linux" });
    int width = cpu is "x86" or "arm32" ? 32 : 64;
    Require(p.PointerBits == width && p.CLongBits == width && p.NFloatBits == width);
    Require(p.RuntimeIdentifier == "linux-bionic-" + (cpu == "arm32" ? "arm" : cpu));
    if (cpu == "arm32") Require(p.Abi == "aapcs32-softfp");
}
foreach (var invalid in new[] { ("windows", "x64", (string?)null, "musl"), ("linux", "x64", "2.17", "musl"),
                                ("linux", "riscv64", (string?)null, "bionic"), ("android", "x64", (string?)null, "bionic"), ("linux", "x64", "2.17", "bionic"), ("linux", "loongarch32", (string?)null, "musl") })
{
    try { TargetProfile.Resolve(invalid.Item1, invalid.Item2, null, invalid.Item3, linuxLibc: invalid.Item4); }
    catch (ArgumentException) { continue; }
    throw new Exception("Unexpected libc combination");
}
Console.WriteLine("PASS desktop and Android target profiles");

static TargetProfile Windows(string cpu, string model, string? sdk = null, string? minimum = null,
    string? toolset = null, string? family = null) =>
    TargetProfile.Resolve("windows", cpu, null, minimum, model, sdk, toolset, family);

static void RejectWindows(string cpu, string model, string? sdk = null, string? minimum = null,
    string? toolset = null, string? family = null)
{
    try { Windows(cpu, model, sdk, minimum, toolset, family); }
    catch (ArgumentException) { return; }
    throw new InvalidOperationException($"Unexpected {model}/{cpu}/{sdk}/{minimum}/{toolset}/{family}.");
}

foreach (string cpu in new[] { "x86", "x64", "arm32", "arm64" })
{
    var desktop = Windows(cpu, "desktop");
    Require(desktop.Windows is { Packaged: false, Package: "none" });
    Require(desktop.MinOS == (cpu switch { "arm32" => "6.2", "arm64" => "10.0", _ => "6.1" }));
    if (cpu is "x86" or "x64")
    {
        string floor = cpu == "x86" ? "5.1" : "5.2";
        foreach (string minimum in new[] { floor, "6.0", "6.1", "6.2", "6.3", "10.0" })
        {
            var xp = Windows(cpu, "desktop", "10.0.17763.0", minimum, "v141_xp");
            Require(xp.MinOS == minimum && xp.Windows?.Subsystem == minimum);
            Require(xp.Windows is { Toolset: "v141_xp", Sdk: "10.0.17763.0" });
            Require(xp.RuntimeIdentifier == desktop.RuntimeIdentifier);
        }
        Require(Windows(cpu, "desktop", minimum: floor, toolset: "v143").Windows?.Toolset == "v143");
    }
    else RejectWindows(cpu, "desktop", toolset: "v141_xp");
    RejectWindows(cpu, "uwp", "10.0.22621.0", "10.0.19041.0", "v141_xp");
    var uwp = Windows(cpu, "uwp", "10.0.22621.0", "10.0.19041.0", "v143");
    Require(uwp.Windows is { Package: "appx", DeviceFamily: "Windows.Universal", Subsystem: "10.0" });
    Require(uwp.Windows == Windows(cpu, "UAP", "10.0.22621.0", "10.0.19041.0", "v143").Windows);
    Require(uwp.MinOS == "10.0.19041.0" && uwp.Abi == desktop.Abi && uwp.RuntimeIdentifier == desktop.RuntimeIdentifier);
    if (cpu != "arm64")
    {
        var store = Windows(cpu, "store", "8.0");
        Require(store.Windows is { Minimum: "6.2", Toolset: "v110", Package: "appx" });
        Require(Windows(cpu, "store", "8.1").Windows is { Minimum: "6.3", Toolset: "v120" });
        Require(store.RuntimeIdentifier == uwp.RuntimeIdentifier && store.PointerBits == uwp.PointerBits);
    }
    if (cpu is "x86" or "arm32")
    {
        string device = cpu == "x86" ? "emulator" : "device";
        var mobile = Windows(cpu, "uwp", "10.0.22621.0", "10.0.14393.0", family: "mobile");
        Require(mobile.Windows is { DeviceFamily: "Windows.Mobile" } && mobile.Windows.Device == device);
        var phone = Windows(cpu, "phone81");
        Require(phone.Windows is { Sdk: "8.1", Toolset: "v120_wp81", Package: "appx" } && phone.Windows.Device == device);
        var native = Windows(cpu, "phone80");
        Require(native.Windows is { Sdk: "8.0", Toolset: "v110_wp80", Package: "xap" } && native.Windows.Device == device);
        Require(native.RuntimeIdentifier == phone.RuntimeIdentifier && phone.RuntimeIdentifier == mobile.RuntimeIdentifier);
    }
}
RejectWindows("auto", "store");
RejectWindows("auto", "desktop", toolset: "v141_xp");
RejectWindows("x64", "desktop", minimum: "5.1", toolset: "v141_xp");
RejectWindows("arm64", "store", "8.1");
RejectWindows("x64", "phone81");
RejectWindows("x86", "phone80", "8.1");
RejectWindows("arm32", "phone81", "8.1", toolset: "v120");
RejectWindows("arm32", "phone80", "8.0", family: "mobile");
RejectWindows("arm32", "store", "8.0", "6.3");
RejectWindows("x86", "store", "8.1", "6.2");
RejectWindows("arm32", "uwp", "10.0.22621.0", "10.0.19041.0", family: "mobile");
RejectWindows("x64", "uwp", "10.0.19041.0", family: "mobile");
RejectWindows("x64", "uwp", "10.0.19041.0", "10.0.22621.0");
RejectWindows("x86", "uwp", "10.0.019041.0");
RejectWindows("x86", "uwp", "10.0.22621.0", "6.3");
RejectWindows("x86", "uwp", "8.1");
RejectWindows("x86", "phone-silverlight");
Console.WriteLine("PASS Windows application profiles");

foreach (var (os, arch, abi, rid, sdk, mach) in new[]
{
    ("macos", "arm64", "macos", "osx-arm64", "macosx", 1),
    ("osx", "x64", "macos", "osx-x64", "macosx", 1),
    ("ios", "arm64", "device", "ios-arm64", "iphoneos", 2),
    ("ios", "arm64", "simulator", "iossimulator-arm64", "iphonesimulator", 7),
    ("ios", "x64", "simulator", "iossimulator-x64", "iphonesimulator", 7)
})
{
    var p = TargetProfile.Resolve(os, arch, abi, "15.0", appleSdk: "16.2");
    Require(p.IsApple && p.RuntimeIdentifier == rid && p.ImplementationIdentifier == rid);
    Require(p.Apple is { SdkVersion: "16.2" } && p.Apple.MachPlatform == mach && p.Apple.SdkName == sdk);
    Require(p.Apple!.Simulator == (abi == "simulator") && p.Libc == "libSystem" && !p.Experimental);
    Require(p.Endian == ByteOrder.Little && p.CLongBits == 64 && p.PointerBits == 64 && p.DataModel == "LP64");
    Require(TargetProfile.Resolve(os, null, rid, null).Abi == p.Abi);
    Require(TargetProfile.Resolve(os, null, p.Abi, null).RuntimeIdentifier == rid);
}
Require(TargetProfile.Resolve("iossimulator", null, null, null).RuntimeIdentifier == "iossimulator-arm64");
Require(TargetProfile.Resolve("ios", "armv7", "ios-arm", null).Abi == "ios-armv7");
Require(TargetProfile.Resolve("ios", "x86_64", "iossimulator-x64", null).Abi == "iossimulator-x86_64");
Require(TargetProfile.Resolve("macos", "i386", "osx-x86", null).Experimental);
Require(TargetProfile.Resolve("ios", "armv7", "device", "9.0") is
    { Experimental: true, PointerBits: 32, RuntimeIdentifier: "ios-arm", Abi: "ios-armv7" });
Require(TargetProfile.Resolve("ios", "armv6", null, null) is
    { Experimental: true, DataModel: "ILP32", RuntimeIdentifier: "ios-armv6", Apple.NativeArchitecture: "armv6" });
Require(TargetProfile.Resolve("macos", "x86", null, null) is
    { Experimental: true, CLongBits: 32, RuntimeIdentifier: "osx-x86", Apple.NativeArchitecture: "i386" });
Reject("ios", "x64", "device", null);
Reject("ios", "arm64", "iossimulator-x64", null);
Reject("ios", "arm64", "simulator", "13.0");
Reject("iossimulator", "arm64", "device", null);
Reject("ios", "arm32", "simulator", null);
Reject("ios", "arm32", null, "11.0");
Reject("ios", "armv6", null, "5.0");
Reject("macos", "x86", null, "10.15");
Reject("macos", "arm64", null, "10.15");
Reject("macos", "x64", "device", null);
Reject("macos", "x64", null, "12.01");
Reject("ios", "arm64", null, "16");
Reject("ios", "arm64", null, "15.1.2.3");
foreach (var (rid, sdk, mach, bits, min) in new[]
{
    ("maccatalyst-arm64", "macosx", 6, 64, "14.0"),
    ("maccatalyst-x64", "macosx", 6, 64, "13.1"),
    ("tvos-arm64", "appletvos", 3, 64, "9.0"),
    ("tvossimulator-arm64", "appletvsimulator", 8, 64, "14.0"),
    ("tvossimulator-x64", "appletvsimulator", 8, 64, "9.0"),
    ("visionos-arm64", "xros", 11, 64, "1.0"),
    ("visionossimulator-arm64", "xrsimulator", 12, 64, "1.0"),
    ("watchos-armv7k", "watchos", 4, 32, "2.0"),
    ("watchos-arm64_32", "watchos", 4, 32, "5.0"),
    ("watchos-arm64", "watchos", 4, 64, "26.0"),
    ("watchossimulator-arm64", "watchsimulator", 9, 64, "7.0"),
    ("watchossimulator-x64", "watchsimulator", 9, 64, "2.0"),
    ("watchossimulator-x86", "watchsimulator", 9, 32, "2.0")
})
{
    string platform = rid.Split('-')[0];
    string family = platform.Replace("simulator", "");
    var p = TargetProfile.Resolve(family, null, rid, min);
    Require(p.IsApple && p.RuntimeIdentifier == rid && p.ImplementationIdentifier == rid && p.MinOS == min);
    Require(p.Apple!.MachPlatform == mach && p.Apple.SdkName == sdk && p.Apple.Simulator == (family != platform));
    Require(p.Apple.HasWorkload == (mach is 3 or 6 or 8) && p.Apple.MacBundle == (mach == 6));
    Require(p.PointerBits == bits && p.NFloatBits == bits && p.CLongBits == bits &&
        p.DataModel == (bits == 32 ? "ILP32" : "LP64") && p.Endian == ByteOrder.Little);
    Require(TargetProfile.Resolve(platform, null, p.Abi, null).RuntimeIdentifier == rid);
    Reject(family, "arm64", "ios-arm64", null);
}
Require(TargetProfile.Resolve("watchos", "arm64_32", "device", null) is
    { ArchitectureCode: 3, InstructionSet: "armv8-a", PointerBits: 32, Apple.NativeArchitecture: "arm64_32" });
Require(TargetProfile.Resolve("maccatalyst", "arm64", null, "17.0", appleSdk: "14.0").MinOS == "17.0");
Reject("maccatalyst", "arm64", "simulator", null);
Reject("maccatalyst", "arm64", null, "13.1");
Reject("tvos", "arm64", "tvossimulator-x64", null);
Reject("tvossimulator", "arm64", "tvos-arm64", null);
Reject("tvos", "x64", "device", null);
Reject("visionos", "x64", "simulator", null);
Reject("visionos", "arm64", "watchos-arm64", null);
Reject("watchos", "arm64_32", "simulator", null);
Reject("watchos", "arm64_32", "device", "4.0");
Reject("watchos", "arm64", "watchos-arm64_32", null);
Reject("watchos", "arm64", "device", "10.0");
Reject("watchos", "armv7k", "device", "9.0");
foreach (string sdk in new[] { "15.0", "16.00", "macosx", "16.0.1.1" })
{
    try { TargetProfile.Resolve("ios", "arm64", "device", "16.0", appleSdk: sdk); }
    catch (ArgumentException) { continue; }
    throw new InvalidOperationException("Accepted incompatible SDK " + sdk);
}
Console.WriteLine("PASS Apple target profiles");
