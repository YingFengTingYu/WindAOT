using System.Security.Cryptography;
using Dn2Cpp;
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

static RuntimePack Open(string rid, string flavor, string? path = null)
{
    var pack = RuntimePack.Resolve(rid, 24, path);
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
static string LegacyRoot(string rid)
{
    string id = "Microsoft.NETCore.App.Runtime.Mono." + rid;
    string home = Environment.GetEnvironmentVariable("DOTNET_ROOT") ??
        (OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet")
            : "/usr/share/dotnet");
    string installed = Path.Combine(home, "packs", id, RuntimeBaseline.Version);
    if (Directory.Exists(installed)) return installed;
    string nuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
    return Path.Combine(nuget, id.ToLowerInvariant(), RuntimeBaseline.Version);
}
Reject(() => RuntimePack.Resolve("android-x86", 24, null), "android-x86");
var x86 = Open("android-x86", "Mono", LegacyRoot("android-x86"));
Reject(() => RuntimePack.Resolve("android-mips", 24, null), "android-mips");
Reject(() => RuntimePack.Resolve("android-armv5", 24, null), "android-armv5");
Reject(() => RuntimePack.Resolve("android-riscv64", 35, null), "android-riscv64");
Reject(() => RuntimePack.Resolve("android-arm64", 24, arm.Root), "android-arm64");
Reject(() => RuntimePack.Resolve("android-x64", 23, x64.Root), "API 24");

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
    void Invalid(string why) => Reject(() => RuntimePack.Resolve("android-x86", 24, root), why);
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

// Optional argument: audited evaluation/AndroidHistorical/Pack collection.
// Exercise the same pack resolution used by --check and project generation.
if (args.Length != 0)
{
    bool riscv = args[0] == "--riscv64";
    if (riscv) args = args[1..];
    Require(args.Length == 1 || (args.Length == 2 && args[1] == "--numerics"),
        "Use [--riscv64] <private-Android-pack-collection> [--numerics].");
    bool numbers = args.Length == 2;
    var root = Path.GetFullPath(args[0]);
    string[] abis = riscv ? ["riscv64"] : ["armeabi-v7a", "arm64-v8a", "x86", "x86_64", "armeabi", "mips", "mips64"];
    foreach (string abi in abis)
    {
        var profile = TargetProfile.Resolve("android", null, abi, riscv ? "35" : "21");
        var pack = RuntimePack.ResolveTarget(profile, profile.UsesPrivateAndroidPack ? root : LegacyRoot(profile.RuntimeIdentifier!),
            legacy: !riscv, invariant: true);
        Require(pack.Rid == profile.ImplementationIdentifier && pack.Flavor == "Mono" &&
            pack.NativeLibraries.Count == 0 && pack.GlobalizationLibrary.Length == 0, "Managed-only target " + abi);
        if (profile.UsesPrivateAndroidPack)
        {
            Require(profile.RuntimeIdentifier == null && pack.Assemblies.Count == (numbers ? 180 : 179) &&
                    pack.Assemblies.ContainsKey("System.Runtime.Numerics") == numbers &&
                    !pack.Assemblies.ContainsKey("System.Runtime.InteropServices.JavaScript"),
                "Unexpected common framework for " + abi);
            Reject(() => RuntimePack.ResolveManagedOnly(profile, null), "--runtime-pack");
            Reject(() => RuntimePack.ResolveManagedOnly(profile, x86.FrameworkDirectory), abi);
        }
        pack.Verify();
        Console.WriteLine($"{abi} {pack.Rid} {pack.Version} {pack.Assemblies.Count} assemblies");
    }
    var subject = riscv ? TargetProfile.Resolve("android", "riscv64", null, null)
                        : TargetProfile.Resolve("android", null, "armeabi", "16");
    var x64Target = TargetProfile.Resolve("android", null, "x86_64", "21");
    Reject(() => RuntimePack.ResolveManagedOnly(x64Target, x64.Root), "android-x64");
    var dir = Directory.CreateTempSubdirectory("WindAOT-PrivatePack-");
    try
    {
        string source = Path.Combine(root, subject.Abi, "framework");
        string other = riscv ? x64.FrameworkDirectory : Path.Combine(root, "mips", "framework");
        Reject(() => RuntimePack.ResolveManagedOnly(subject, other), subject.Abi);
        string test = Directory.CreateDirectory(Path.Combine(dir.FullName, "framework")).FullName;
        foreach (var path in Directory.EnumerateFiles(source))
            File.Copy(path, Path.Combine(test, Path.GetFileName(path)));
        var original = RuntimePack.ResolveManagedOnly(subject, test);
        void RejectPack(string why) => Reject(() => RuntimePack.ResolveManagedOnly(subject, test), why);
        string manifest = Path.Combine(test, "windaot-pack.json");
        string json = File.ReadAllText(manifest);
        File.WriteAllText(manifest, "{\"schemaVersion\":1," + json[1..]);
        RejectPack("schemaVersion");
        if (riscv)
        {
            File.WriteAllText(manifest, json.Replace("\"architectureCode\": 9", "\"architectureCode\": 102"));
            RejectPack("audited");
        }
        File.Copy(Path.Combine(source, "windaot-pack.json"), manifest, true);
        // Test another implementation of the same pointer width and a
        // different common DLL under a valid name, even with updated hashes.
        var mismatches = new List<(string, string, string)>
        {
            ("System.Private.CoreLib.dll", Path.Combine(other, "System.Private.CoreLib.dll"), "CoreLib"),
            ("System.Runtime.dll", Path.Combine(source, "System.Console.dll"), "common IL")
        };
        const string numericFile = "System.Runtime.Numerics.dll";
        if (numbers)
        {
            mismatches.Add((numericFile, Path.Combine(other, numericFile), "Numerics"));
            mismatches.Add((numericFile, x86.Assemblies["System.Runtime.Numerics"], "Numerics"));
        }
        foreach (var (file, wrong, diagnostic) in mismatches)
        {
            string dest = Path.Combine(test, file);
            string Digest(string p) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)));
            File.WriteAllText(manifest, json.Replace(Digest(dest), Digest(wrong), StringComparison.Ordinal));
            File.Copy(wrong, dest, true);
            RejectPack(diagnostic);
            Reject(original.Verify, "windaot-pack.json");
            File.Copy(Path.Combine(source, file), dest, true);
            File.Copy(Path.Combine(source, "windaot-pack.json"), manifest, true);
            original.Verify();
        }
        if (numbers)
        {
            File.WriteAllText(manifest, json.Replace("\"numericsDelaySigned\": true", "\"numericsDelaySigned\": false"));
            RejectPack("audited");
            File.WriteAllText(manifest, json.Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1"));
            RejectPack("common IL");
        }
        else
        {
            File.Copy(x86.Assemblies["System.Runtime.Numerics"], Path.Combine(test, numericFile));
            RejectPack("common IL");
        }
        Console.WriteLine(riscv ? "RISC-V pack checks passed" : "Legacy pack checks passed");
    }
    finally
    {
        dir.Delete(recursive: true);
    }
}
