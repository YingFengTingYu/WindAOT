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
    Require(p.Experimental == (rid == null));
    Require(TargetProfile.Resolve("android", cpu, abi, "26").Abi == abi);
    if (!p.Experimental) Require(TargetProfile.Resolve("android", cpu, null, "26").Abi == abi);
    Reject("android", cpu == "x86" ? "arm64" : "x86", abi, "24");
}
foreach (string os in new[] { "windows", "linux" })
{
    var p = TargetProfile.Resolve(os, null, null, null);
    Require(p.Cpu == TargetCpu.Auto && p.MinOS == null && p.PointerBits == null);
    Require(p.RuntimeIdentifier == null && p.Endian == ByteOrder.Toolchain);
    Reject(os, "x64", "x86_64", null);
}
Require(TargetProfile.Resolve("windows", "x86", null, "6.1").RuntimeIdentifier == "win-x86");
Require(TargetProfile.Resolve("windows", "arm64", null, "10.0").PointerBits == 64);
Require(TargetProfile.Resolve("linux", "arm32", null, "2.17").RuntimeIdentifier == "linux-arm");
Require(TargetProfile.Resolve("linux", "ppc64", null, null).Endian == ByteOrder.Big);
Require(TargetProfile.Resolve("linux", "ppc64le", null, null).Endian == ByteOrder.Little);
Reject("android", "auto", null, null);
Reject("android", "x64", null, "20");
Reject("android", "arm64", null, "024");
Reject("android", null, "armeabi-v7a", "24.0");
Reject("android", null, "android-x86", null);
Reject("linux", "mips", null, null);
Reject("linux", "arm32", null, "24");
Reject("linux", "x64", null, "2.017");
Reject("windows", "arm32", null, null);
Reject("windows", "arm64", null, "6.1");
Reject("windows", "x64", null, "5.1");
Reject("windows", "x86", null, "2.17");
Console.WriteLine("PASS desktop and Android target profiles");
