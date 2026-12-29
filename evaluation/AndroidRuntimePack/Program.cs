using WindAOT;

static void Require(bool condition, string reason)
{
    if (!condition) throw new Exception(reason);
}

static void Reject(Action action, string diagnostic)
{
    try { action(); }
    catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IOException or ArgumentException)
    {
        Require(ex.Message.Contains(diagnostic, StringComparison.OrdinalIgnoreCase),
            $"Expected '{diagnostic}' in diagnostic, got '{ex.Message}'.");
        return;
    }
    throw new Exception($"Expected failure mentioning '{diagnostic}'.");
}

static AndroidRuntimePack Open(string rid, string flavor, string? path = null)
{
    var pack = AndroidRuntimePack.Resolve(rid, 24, path);
    Require(pack.Rid == rid && pack.Flavor == flavor && pack.Version.StartsWith("11.0.", StringComparison.Ordinal),
        $"Wrong target for {rid}: {pack.Flavor} {pack.Version}");
    string runtime = Path.Combine(pack.Root, "runtimes", rid);
    Require(pack.FrameworkDirectory == Path.Combine(runtime, "lib", "net11.0"), "Wrong target framework");
    Require(pack.Assemblies["system.private.corelib"] == pack.CoreLibPath &&
        pack.CoreLibPath == Path.Combine(flavor == "Mono" ? Path.Combine(runtime, "native") :
            pack.FrameworkDirectory, "System.Private.CoreLib.dll"), "Wrong CoreLib path");
    Require(pack.Assemblies["SYSTEM.RUNTIME"] == Path.Combine(pack.FrameworkDirectory, "System.Runtime.dll") &&
        pack.Assemblies.ContainsKey("System.Text.Json"), "Incomplete BCL");
    foreach (var pair in pack.Assemblies)
        Require(Path.IsPathFullyQualified(pair.Value) && Path.GetFileName(pair.Value) == pair.Key + ".dll" &&
            (pair.Value == pack.CoreLibPath || Path.GetDirectoryName(pair.Value) == pack.FrameworkDirectory),
            "Nonlocal assembly " + pair.Value);
    Require(pack.NativeLibraries.Count == 2 &&
        pack.NativeLibraries.All(p => Path.GetDirectoryName(p) == Path.Combine(runtime, "native")),
        "Incomplete PAL");
    pack.Verify();
    Console.WriteLine($"{pack.Rid} {pack.Flavor} {pack.Version} {pack.Assemblies.Count} assemblies");
    return pack;
}

// This is an SDK-hosted acceptance test. It requires the .NET 11 Android
// implementation packs, but neither executes target code nor needs a device.
var arm = Open("android-arm", "CoreCLR");
var arm64 = Open("android-arm64", "CoreCLR");
var x64 = Open("android-x64", "CoreCLR");
var x86 = Open("android-x86", "Mono");
Reject(() => AndroidRuntimePack.Resolve("android-mips", 24, null), "android-mips");
Reject(() => AndroidRuntimePack.Resolve("android-armv5", 24, null), "android-armv5");
Reject(() => AndroidRuntimePack.Resolve("android-arm64", 24, arm.Root), "android-arm64");
Reject(() => AndroidRuntimePack.Resolve("android-x64", 23, x64.Root), "API 24");

// Take an actual Mono ARM pack from the same installation. Both x86 and
// ARM use an IL-only I386 header and 4-byte pointers, but the IL differs.
string monoRoot = Path.GetDirectoryName(Path.GetDirectoryName(x86.Root))!;
string monoArmDir = Path.Combine(monoRoot, "Microsoft.NETCore.App.Runtime.Mono.android-arm", x86.Version);
if (!Directory.Exists(monoArmDir))
    monoArmDir = Path.Combine(monoRoot, "microsoft.netcore.app.runtime.mono.android-arm", x86.Version);
var monoArm = Open("android-arm", "Mono", monoArmDir);

var temp = Directory.CreateTempSubdirectory("WindAOT-AndroidPack-");
try
{
    // Mutate private copies only. The source installation is read-only.
    string root = Path.Combine(temp.FullName, x86.Version);
    string catalogue = Path.Combine(x86.FrameworkDirectory, "Microsoft.NETCore.App.deps.json");
    string stamp = Path.Combine(x86.Root, "Microsoft.NETCore.App.versions.txt");
    string Copy(string source)
    {
        string relative = Path.GetRelativePath(x86.Root, source);
        Require(!Path.IsPathRooted(relative) && !relative.StartsWith("..", StringComparison.Ordinal), relative);
        string dest = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(source, dest, true);
        return dest;
    }
    foreach (string path in x86.Assemblies.Values) Copy(path);
    foreach (string path in x86.NativeLibraries) Copy(path);
    string deps = Copy(catalogue);
    string version = Copy(stamp);
    var captured = Open("android-x86", "Mono", root);
    void Invalid(string why) => Reject(() => AndroidRuntimePack.Resolve("android-x86", 24, root), why);
    void Swap(string original, string other, string why)
    {
        string dest = Copy(original);
        File.Copy(other, dest, true);
        Reject(captured.Verify, Path.GetFileName(original));
        Invalid(why);
        Copy(original);
    }

    Swap(x86.CoreLibPath, monoArm.CoreLibPath, "get_ProcessArchitecture");
    Swap(x86.CoreLibPath, arm64.CoreLibPath, "ReadyToRun");
    Swap(x86.NativeLibraries[0], monoArm.NativeLibraries[0], "ELF");
    Swap(x86.NativeLibraries[1], x86.NativeLibraries[0], "SONAME");
    Swap(x86.Assemblies["System.Runtime"], x86.Assemblies["System.Text.Json"], "identity");

    // Lose the Mono identity without changing any platform getter, version
    // or PE machine. This test does not require a separate NativeAOT pack.
    byte[] core = File.ReadAllBytes(captured.CoreLibPath);
    int marker = core.AsSpan().IndexOf("RuntimeClassHandle\0"u8);
    Require(marker >= 0, "Missing Mono runtime handle name");
    core[marker] = (byte)'X';
    File.WriteAllBytes(captured.CoreLibPath, core);
    Invalid("Mono CoreLib");
    Copy(x86.CoreLibPath);

    string json = File.ReadAllText(catalogue);
    File.WriteAllText(deps, json.Replace("android-x86", "android-x64", StringComparison.Ordinal));
    Invalid("runtimeTarget");
    File.WriteAllText(deps, json.Replace("System.Runtime.dll", "../System.Runtime.dll", StringComparison.Ordinal));
    Invalid("managed asset");
    File.WriteAllText(deps, json.Replace(x86.Version, "11.0.99999", StringComparison.Ordinal));
    Invalid("package");
    Copy(catalogue);
    File.WriteAllText(version, File.ReadAllText(stamp).Replace(x86.Version, "11.0.99999", StringComparison.Ordinal));
    Invalid("version");
    Copy(stamp);
    captured.Verify();
    Console.WriteLine("Android pack checks passed");
}
finally
{
    temp.Delete(recursive: true);
}
