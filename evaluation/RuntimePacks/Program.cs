using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dn2Cpp;
using WindAOT;

if (args.Length is < 1 or > 2)
    throw new ArgumentException("Supply complete official and/or source runtime bundle directories.");

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static void Reject(Action action, string expected)
{
    try { action(); }
    catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or JsonException)
    {
        Require(error.Message.Contains(expected, StringComparison.OrdinalIgnoreCase),
            $"Expected '{expected}', got '{error.Message}'");
        return;
    }
    throw new InvalidOperationException("Unexpectedly accepted " + expected);
}

static TargetProfile Desktop(string os, string cpu) => TargetProfile.Resolve(os, cpu, null, null);
static TargetProfile Android(string abi) => TargetProfile.Resolve("android", null, abi, null);
static bool Legacy(TargetProfile p) => p.System == TargetSystem.Android &&
    p.Cpu is TargetCpu.Mips or TargetCpu.Mips64 or TargetCpu.Armv5;
static RuntimePack Open(TargetProfile p, string dir) =>
    RuntimePack.ResolveTarget(p, dir, legacy: Legacy(p), invariant: true);

static void CheckApple(string root)
{
    using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "windaot-runtime.json")));
    bool external = doc.RootElement.GetProperty("format").GetString() == RuntimePack.ExternalFormat;
    RuntimePack Read(TargetProfile target) => RuntimePack.ResolveTarget(target, root, external: external);
    var mobile = TargetProfile.Resolve("ios", "arm64", "device", null);
    var simulator = TargetProfile.Resolve("ios", "arm64", "simulator", null);
    var tmp = Directory.CreateTempSubdirectory("WindAOT-apple-");
    try
    {
        string imports = Path.Combine(tmp.FullName, "apple-pal-imports.txt");
        string[] required = ["libSystem.Native\tSystemNative_Read",
            "libSystem.Globalization.Native\tGlobalizationNative_ToAscii",
            "libSystem.Security.Cryptography.Native.Apple\tAppleCryptoNative_GetRandomBytes"];
        const string gss = "libSystem.Net.Security.Native\tNetSecurityNative_AcceptSecContext";
        var targets = doc.RootElement.GetProperty("targets");
        foreach (var (rid, min) in new[] { ("osx-arm64", "14.0"), ("osx-x64", "14.0"),
            ("ios-arm64", "13.0"), ("iossimulator-arm64", "14.0"), ("iossimulator-x64", "13.0"),
            ("maccatalyst-arm64", "17.0"), ("maccatalyst-x64", "17.0"), ("tvos-arm64", "13.0"),
            ("tvossimulator-arm64", "14.0"), ("tvossimulator-x64", "13.0") })
        {
            var p = RuntimePack.ExternalProfile(rid);
            // Preserve the five-target macOS/iOS fixture. Larger bundles
            // also exercise the workload PALs and tvOS's missing GSS library.
            if (p.System is TargetSystem.MacCatalyst or TargetSystem.TvOS && !targets.TryGetProperty(rid, out _))
                continue;
            bool tv = p.System == TargetSystem.TvOS;
            var pack = Read(p);
            Require(pack.NativeLibraries.Count == (tv ? 4 : 5), "Wrong Apple PAL count for " + rid);
            Require(pack.Selection(p)!.AppleSimulator == p.Apple!.Simulator, "Wrong simulator selection " + rid);
            var floor = TargetProfile.Resolve(p.RidOS, p.Architecture, null, min);
            File.WriteAllLines(imports, required);
            pack.ValidateApplePal(tmp.FullName, floor);
            File.AppendAllLines(imports, [gss]);
            if (tv) Reject(() => pack.ValidateApplePal(tmp.FullName, floor), "lacks libSystem.Net.Security.Native.a");
            else pack.ValidateApplePal(tmp.FullName, floor);
            if (rid is not ("iossimulator-arm64" or "tvossimulator-arm64"))
            {
                string lower = $"{Version.Parse(min).Major - 1}.9";
                Reject(() => pack.Selection(TargetProfile.Resolve(p.RidOS, p.Architecture, null, lower)), "--min-os " + min);
            }
            pack.Verify();
        }
        var phone = Read(mobile);
        Reject(() => phone.Selection(simulator), "cannot be used");
        File.WriteAllText(imports, "libSystem.Native\tSystemNative_NotAnExport\n");
        Reject(() => phone.ValidateApplePal(tmp.FullName, mobile), "Missing Apple PAL export");
        File.WriteAllText(imports, "libSystem.Native\tGlobalizationNative_ToAscii\n");
        Reject(() => phone.ValidateApplePal(tmp.FullName, mobile), "Missing Apple PAL export");
        string path = phone.NativeLibraries.Single(p => Path.GetFileName(p) == "libSystem.Native.a");
        var bytes = File.ReadAllBytes(path);
        Reject(() => ApplePackPal.Read(bytes, path, simulator), "Mach-O ABI");
        foreach (string other in new[] { "maccatalyst", "tvos", "tvossimulator", "watchos", "watchossimulator",
                                        "visionos", "visionossimulator" })
        {
            var target = RuntimePack.ExternalProfile(other + "-arm64");
            Reject(() => phone.Selection(target), "cannot be used");
            Reject(() => ApplePackPal.Read(bytes, path, target), "Mach-O ABI");
        }
        Reject(() => ApplePackPal.Read(bytes, path, Desktop("macos", "arm64")), "Mach-O ABI");
        Reject(() => ApplePackPal.Read(bytes, path, Desktop("iossimulator", "x64")), "Mach-O ABI");
        Reject(() => ApplePackPal.Read(bytes.AsSpan(0, bytes.Length - 1), path, mobile), "Mach-O ABI");
        // A compatible first object cannot hide a different final member.
        int last = bytes.AsSpan().LastIndexOf(new byte[] { 0xcf, 0xfa, 0xed, 0xfe, 12, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0 });
        Require(last > 0, "Expected a little-endian arm64 MH_OBJECT member");
        bytes[last + 8] = 2; // arm64e
        Reject(() => ApplePackPal.Read(bytes, path, mobile), "Mach-O ABI");
    }
    finally { tmp.Delete(recursive: true); }
    Console.WriteLine("PASS Apple device and simulator PALs, deployment floors, imports and mixed archives");
}

if (args is ["--apple", var appleRoot])
{
    CheckApple(Path.GetFullPath(appleRoot));
    return;
}

if (args is ["--apple-objects"])
{
    // Exercise LC_BUILD_VERSION and legacy LC_VERSION_MIN_* records with actual compiler output.
    // These freestanding objects need no headers, SDK or runtime library.
    var tmp = Directory.CreateTempSubdirectory("WindAOT-MachO-");
    try
    {
        void Xcrun(params string[] arguments)
        {
            var command = new ProcessStartInfo("xcrun") { WorkingDirectory = tmp.FullName };
            foreach (var arg in arguments) command.ArgumentList.Add(arg);
            using var process = Process.Start(command)!;
            process.WaitForExit();
            Require(process.ExitCode == 0, "Failed to run xcrun " + string.Join(" ", arguments));
        }
        const string archive = "libSystem.Native.a";
        File.WriteAllText(Path.Combine(tmp.FullName, "width.c"),
            "unsigned SystemNative_MeasurePointerWidth(void) { return sizeof(void *); }\n");
        var fixtures = new[]
        {
            ("osx-x86", "i386-apple-macos10.9", "10.9.0"),
            ("ios-armv6", "armv6-apple-ios4.2", "4.2.0"),
            ("ios-arm", "armv7-apple-ios8.0", "8.0.0"),
            ("iossimulator-x64", "x86_64-apple-ios8.0-simulator", "8.0.0"),
            ("osx-arm64", "arm64-apple-macos14.0", "14.0.0"),
            ("ios-arm64", "arm64-apple-ios15.0", "15.0.0"),
            ("iossimulator-arm64", "arm64-apple-ios15.0-simulator", "15.0.0"),
            ("maccatalyst-arm64", "arm64-apple-ios17.0-macabi", "17.0.0"),
            ("maccatalyst-x64", "x86_64-apple-ios13.1-macabi", "13.1.0"),
            ("tvos-arm64", "arm64-apple-tvos9.0", "9.0.0"),
            ("tvossimulator-x64", "x86_64-apple-tvos9.0-simulator", "9.0.0"),
            ("tvossimulator-arm64", "arm64-apple-tvos15.0-simulator", "15.0.0"),
            ("visionos-arm64", "arm64-apple-xros1.0", "1.0.0"),
            ("visionossimulator-arm64", "arm64-apple-xros1.0-simulator", "1.0.0"),
            ("watchos-armv7k", "armv7k-apple-watchos2.0", "2.0.0"),
            ("watchos-arm64_32", "arm64_32-apple-watchos9.0", "9.0.0"),
            ("watchos-arm64", "arm64-apple-watchos26.0", "26.0.0"),
            ("watchossimulator-x86", "i386-apple-watchos2.0-simulator", "2.0.0"),
            ("watchossimulator-x64", "x86_64-apple-watchos9.0-simulator", "9.0.0"),
            ("watchossimulator-arm64", "arm64-apple-watchos9.0-simulator", "9.0.0")
        };
        foreach (var (rid, triple, floor) in fixtures)
        {
            Xcrun("clang", "-target", triple, "-ffreestanding", "-nostdinc", "-isysroot", "/",
                "-c", "width.c", "-o", "width.o");
            Xcrun("ar", "-rcs", archive, "width.o");
            var bytes = File.ReadAllBytes(Path.Combine(tmp.FullName, archive));
            var pal = ApplePackPal.Read(bytes, archive, RuntimePack.ExternalProfile(rid));
            Require(pal.Minimum == Version.Parse(floor) && pal.Symbols.Contains("SystemNative_MeasurePointerWidth"),
                "Wrong Mach-O version or missing test export for " + rid);
            foreach (var (other, _, _) in fixtures)
                if (rid != other)
                    Reject(() => ApplePackPal.Read(bytes, archive, RuntimePack.ExternalProfile(other)), "Mach-O ABI");
            File.Delete(Path.Combine(tmp.FullName, archive));
            Console.WriteLine($"PASS {rid} Mach-O object and archive, min {floor} (no link or execution)");
        }
    }
    finally { tmp.Delete(recursive: true); }
    return;
}

static string? Requested(string json)
{
    using var doc = JsonDocument.Parse(json);
    var request = GlobalizationSettings.ReadRequest(doc.RootElement);
    request?.Validate(RuntimeBaseline.Version);
    return request?.Version;
}

const string reference = """{"name":"Microsoft.NETCore.App","version":"11.0.0"}""";
string options = $$"""{"framework":{{reference}}}""";
Require(Requested(options) == "11.0.0", "Servicing minimum");
Require(Requested($$"""{"frameworks":[{"name":"Microsoft.AspNetCore.App"},{{reference}}]}""") == "11.0.0",
    "Shared frameworks");
Reject(() => Requested(options.Replace("11.0.0", "11.0.2")), "selected runtime");
Reject(() => Requested(options.Replace("11.0.0", "12.0.0")), "selected runtime");
Reject(() => Requested($$"""{"rollForward":"Disable","framework":{{reference}}}"""), "selected runtime");
Reject(() => Requested($$"""{"includedFrameworks":[{{reference}}]}"""), "selected runtime");
Reject(() => Requested($$"""{"frameworks":[{{reference}},{{reference}}]}"""), "Duplicate");

var profiles = new List<TargetProfile>();
foreach (string cpu in new[] { "x86", "x64", "arm64", "arm32" }) profiles.Add(Desktop("windows", cpu));
foreach (string cpu in new[] { "x86", "x64", "arm32", "arm64", "armv6", "ppc64le", "ppc64", "ppc32",
    "s390x", "riscv64", "riscv32", "mips32", "mips32le", "loongarch64", "sparc64",
    "armv5", "mips64", "mips64le", "sh4", "loongarch32" })
{
    profiles.Add(Desktop("linux", cpu));
    if (cpu is not ("sparc64" or "loongarch32"))
        profiles.Add(TargetProfile.Resolve("linux", cpu, null, null, linuxLibc: "musl"));
    if (cpu is "x86" or "x64" or "arm32" or "arm64")
        profiles.Add(TargetProfile.Resolve("linux", cpu, null, null, linuxLibc: "bionic"));
}
foreach (string abi in new[] { "arm64-v8a", "armeabi-v7a", "x86", "x86_64", "armeabi", "mips", "mips64", "riscv64" })
    profiles.Add(Android(abi));
foreach (string rid in new[] { "osx-arm64", "osx-x64", "ios-arm64", "iossimulator-arm64", "iossimulator-x64",
    "osx-x86", "ios-arm", "ios-armv6", "maccatalyst-arm64", "maccatalyst-x64",
    "tvos-arm64", "tvossimulator-arm64", "tvossimulator-x64", "visionos-arm64", "visionossimulator-arm64",
    "watchos-arm64", "watchos-arm64_32", "watchos-armv7k", "watchossimulator-x86", "watchossimulator-x64",
    "watchossimulator-arm64" })
    profiles.Add(RuntimePack.ExternalProfile(rid));

const string Manifest = "windaot-runtime.json";
var win = Desktop("windows", "x64");
var arm = Android("arm64-v8a");
var linux = Desktop("linux", "x64");
foreach (var (cpu, good, bad) in new (TargetCpu, uint, uint)[]
{
    (TargetCpu.Arm32, 0x05000400, 0x05000200), (TargetCpu.Armv6, 0x05000200, 0x05000400),
    (TargetCpu.Ppc64, 1, 2), (TargetCpu.Ppc64le, 2, 1),
    (TargetCpu.RiscV32, 5, 0xd), (TargetCpu.RiscV64, 4, 2),
    (TargetCpu.Mips32, 0x70001007, 0x70001027), (TargetCpu.Mips32le, 0x1000, 0x2000),
    (TargetCpu.LoongArch64, 0x43, 0x42), (TargetCpu.LoongArch32, 0x43, 0x42),
    (TargetCpu.Armv5, 0x05000200, 0x05000400), (TargetCpu.Mips64, 0x80000007, 0x80001007),
    (TargetCpu.Mips64le, 0x80000007, 0x80000027)
})
{
    foreach (bool shared in new[] { true, false })
        Require(ExternalLinuxPal.MatchesFlags(cpu, good, shared) &&
            !ExternalLinuxPal.MatchesFlags(cpu, bad, shared), $"ELF ABI flags {cpu} shared={shared}");
}
Require(ExternalLinuxPal.MatchesFlags(TargetCpu.Arm32, 0x05000000, false) &&
    !ExternalLinuxPal.MatchesFlags(TargetCpu.Arm32, 0x05000000, true) &&
    ExternalLinuxPal.MatchesFlags(TargetCpu.Armv6, 0x05000000, true) &&
    !ExternalLinuxPal.MatchesFlags(TargetCpu.Arm32, 0x04000400, true), "ARM EABI5 relocatable vs shared");
Require(CryptoPolicy.Parse("MbedTLS") == CryptoPolicy.Parse("portable"), "Mbed TLS alias");
Reject(() => CryptoPolicy.Parse("unregistered"), "crypto-backend");
foreach (string os in new[] { "windows", "linux", "android", "macos", "ios", "maccatalyst", "tvos", "watchos", "visionos" })
{
    Require(CryptoProvider.Platform.TlsRoute(os, null) == ManagedCryptoRoute.Framework, "Framework PAL");
    Require(CryptoPolicy.Parse("system").TlsRoute(os, "SYSTEM").NativeTls() == "SYSTEM", "Explicit framework PAL");
    Require(CryptoProvider.Platform.TlsRoute(os, "disabled") == ManagedCryptoRoute.Disabled, "Explicit disabled PAL");
    Reject(() => CryptoProvider.Platform.ChainRoute(os, "system", null, ManagedCryptoRoute.Framework), "packaged Windows");
    if (os != "linux")
        foreach (var alternate in new[] { CryptoProvider.OpenSsl, CryptoProvider.MbedTls, CryptoProvider.Disabled })
            Reject(() => alternate.TlsRoute(os, null), "crypto-backend");
    if (os is not ("linux" or "windows" or "android"))
    {
        Reject(() => CryptoProvider.Platform.TlsRoute(os, "mbedtls"), "system or disabled");
        Reject(() => CryptoProvider.Platform.TlsRoute(os, "openssl"), "tls-provider");
        continue;
    }
    CryptoProvider primitives = os == "linux" ? CryptoProvider.MbedTls : CryptoProvider.Platform;
    Require(primitives.TlsRoute(os, "MbedTLS") == ManagedCryptoRoute.MbedTls, "Explicit portable PAL");
    Reject(() => primitives.TlsRoute(os, "openssl"), "tls-provider");
}
foreach (string model in new[] { "uwp", "store", "phone80", "phone81" })
{
    const ManagedCryptoRoute off = ManagedCryptoRoute.Disabled;
    const ManagedCryptoRoute mbed = ManagedCryptoRoute.MbedTls;
    CryptoProvider keys = model == "uwp" ? CryptoProvider.Platform : CryptoProvider.MbedTls;
    Require(keys.ChainRoute("windows", null, model, off) == off &&
        keys.ChainRoute("windows", null, model, mbed) == mbed, "Default chain follows TLS");
    Require(keys.ChainRoute("windows", "MbedTLS", model, off) == mbed &&
        keys.ChainRoute("windows", "disabled", model, mbed) == off, "Independent chain");
    Reject(() => keys.ChainRoute("windows", "openssl", model, off), "chain-provider");
    Require(CryptoProvider.Platform.TlsRoute("windows", null, model) == ManagedCryptoRoute.Disabled, "Packaged default");
    Reject(() => CryptoProvider.Platform.TlsRoute("windows", "system", model), "tls-provider");
    Reject(() => CryptoProvider.Platform.TlsRoute("windows", "openssl", model), "tls-provider");
    Reject(() => CryptoProvider.OpenSsl.TlsRoute("windows", null, model), "crypto-backend");
    Reject(() => CryptoProvider.Disabled.TlsRoute("windows", null, model), "crypto-backend");
    if (model != "uwp")
    {
        Reject(() => keys.ChainRoute("windows", "system", model, mbed), "chain-provider");
        Reject(() => CryptoProvider.Platform.ChainRoute("windows", "mbedtls", model, off), "crypto-backend portable");
        Require(CryptoProvider.MbedTls.TlsRoute("windows", null, model) == ManagedCryptoRoute.Disabled, "8.x portable defaults");
        Require(CryptoProvider.MbedTls.TlsRoute("windows", "mbedtls", model) == ManagedCryptoRoute.MbedTls, "8.x managed TLS");
        Reject(() => CryptoProvider.Platform.TlsRoute("windows", "mbedtls", model), "crypto-backend portable");
        Reject(() => CryptoProvider.MbedTls.TlsRoute("windows", "system", model), "tls-provider");
    }
    else
    {
        Require(keys.ChainRoute("windows", "system", model, off) == ManagedCryptoRoute.Framework &&
            keys.ChainRoute("windows", "SYSTEM", model, mbed) == ManagedCryptoRoute.Framework, "UWP native chain");
    }
}
Require(CryptoProvider.Platform.TlsRoute("windows", "MbedTLS", "uwp") == ManagedCryptoRoute.MbedTls, "UWP TLS");
Reject(() => CryptoProvider.MbedTls.TlsRoute("windows", null, "uwp"), "crypto-backend");
Require(CryptoProvider.OpenSsl.TlsRoute("linux", null).NativeTls() == "OPENSSL", "Implicit OpenSSL PAL");
Reject(() => CryptoProvider.Platform.TlsRoute("linux", "mbedtls"), "tls-provider");
Reject(() => CryptoProvider.OpenSsl.TlsRoute("linux", "system"), "tls-provider");
Reject(() => CryptoProvider.Disabled.TlsRoute("linux", "system"), "tls-provider");
Require(CryptoProvider.OpenSsl.TlsRoute("linux", "openssl") == ManagedCryptoRoute.OpenSsl, "Real OpenSSL PAL");
Require(CryptoProvider.MbedTls.TlsRoute("linux", null) == ManagedCryptoRoute.Unavailable, "No implicit TLS or chain PAL");
Require(CryptoProvider.Disabled.TlsRoute("linux", null) == ManagedCryptoRoute.Disabled, "Disabled provider");
Require(CryptoProvider.MbedTls.TlsRoute("linux", "disabled") == ManagedCryptoRoute.Disabled, "Disable TLS independently");
Reject(() => CryptoProvider.Disabled.TlsRoute("linux", "mbedtls"), "tls-provider");
Reject(() => CryptoProvider.OpenSsl.TlsRoute("linux", "mbedtls"), "tls-provider");
Reject(() => CryptoProvider.MbedTls.TlsRoute("linux", "system"), "tls-provider");
if (args is ["--crypto"])
{
    Console.WriteLine("PASS managed crypto and TLS provider selection");
    return;
}
if (args is ["--windows-app-r2r"])
{
    foreach (string cpu in new[] { "x86", "x64", "arm64" })
    {
        var app = TargetProfile.Resolve("windows", cpu, null, null, windowsModel: "uwp", windowsSdk: "10.0.26100.0");
        var pack = RuntimePack.ResolveTarget(app, null, invariant: true);
        var target = pack.Selection(app, tlsProvider: "mbedtls")!;
        var desktop = pack.Selection(Desktop("windows", cpu), tlsProvider: "mbedtls")!;
        Require(pack.Origin == "official" && target.OfficialWindowsApp && !desktop.OfficialWindowsApp,
            "Expected a locked Windows runtime and an app-only opt-in");
        foreach (string name in new[] { "System.Security.Cryptography", "System.Net.Security" })
        {
            byte[] bytes = File.ReadAllBytes(target.Paths[name]);
            target.CheckSecurityReadyToRun(name, bytes);
            Reject(() => target.CheckSecurityReadyToRun("System.Private.CoreLib", bytes), "locked Windows");
            Reject(() => desktop.CheckSecurityReadyToRun(name, bytes), "locked Windows");
            // Supply the real image and matching digest to isolate header
            // validation from the separate runtime inventory check.
            TargetFrameworkSelection TestSelection(TargetCpu testCpu, bool official) =>
                new("windows", "test", new Dictionary<string, string> { [name] = target.Paths[name] },
                    new Dictionary<string, string> { [target.Paths[name]] = Convert.ToHexString(SHA256.HashData(bytes)) },
                    CryptoProvider.Platform, "mbedtls", "uwp") { Cpu = testCpu, OfficialWindowsApp = official };
            Reject(() => TestSelection(target.Cpu, false).CheckSecurityReadyToRun(name, bytes), "locked Windows");
            var wrong = target.Cpu == TargetCpu.X64 ? TargetCpu.X86 : TargetCpu.X64;
            Reject(() => TestSelection(wrong, true).CheckSecurityReadyToRun(name, bytes), "ReadyToRun target");
            using var pe = new PEReader(new MemoryStream(bytes, writable: false));
            var header = pe.PEHeaders.CorHeader!.ManagedNativeHeaderDirectory;
            Require(pe.PEHeaders.TryGetDirectoryOffset(header, out int offset), "Missing native header");
            bytes[offset + 8] |= 0x20; // component of a composite image
            Reject(() => target.CheckSecurityReadyToRun(name, bytes), "locked Windows");
            Reject(() => TestSelection(target.Cpu, true).CheckSecurityReadyToRun(name, bytes), "ReadyToRun IL layout");
        }
        Console.WriteLine($"PASS {pack.Rid} locked security IL and refusal cases");
    }
    return;
}
foreach (string root in args.Select(Path.GetFullPath))
{
    var json = File.ReadAllText(Path.Combine(root, Manifest));
    var doc = JsonNode.Parse(json)!.AsObject();
    var targets = doc["targets"]!.AsObject();
    bool source = targets["win-x64"]!["origin"]!.GetValue<string>() == "source";
    int expected = profiles.Count(p => source || RuntimeBaseline.HasOfficial(p.ImplementationIdentifier!));
    Require(targets.Count == expected, "Expected a complete locked target collection");
    CheckApple(root);
    var linuxPack = Open(linux, root);
    var contractVersion = new Version(11, 0, 0, 0);
    linuxPack.RequireReference("app", "System.Runtime", contractVersion, 0xb03f5f7f11d50a3a, true);
    Reject(() => linuxPack.RequireReference("app", "System.Runtime", new Version(12, 0, 0, 0), null, true),
        "Framework reference mismatch");
    Reject(() => linuxPack.RequireReference("app", "System.Runtime", contractVersion, 0x1234, true),
        "Framework reference mismatch");
    Reject(() => linuxPack.RequireReference("app", "System.Private.CoreLib", contractVersion, null, false),
        "Framework reference mismatch");
    Reject(() => linuxPack.Selection(Desktop("linux", "arm64")), "cannot be used");
    foreach (var libc in new[] { "musl", "bionic" })
    {
        var other = TargetProfile.Resolve("linux", "x64", null, null, linuxLibc: libc);
        Reject(() => linuxPack.Selection(other), "cannot be used");
        Reject(() => Open(other, root).Selection(linux), "cannot be used");
    }
    Reject(() => Open(win, root).Selection(win, CryptoProvider.MbedTls), "Linux target");
    Require(linuxPack.Selection(linux, CryptoProvider.MbedTls)!.Identity !=
        linuxPack.Selection(linux, CryptoProvider.OpenSsl)!.Identity, "Distinct provider identities");
    var identities = new HashSet<string>();
    var layerPaths = new HashSet<string>();
    foreach (var p in profiles)
    {
        string rid = p.ImplementationIdentifier!;
        if (!source && !RuntimeBaseline.HasOfficial(rid))
        {
            Require(!targets.ContainsKey(rid), "Unexpected raw target " + rid);
            continue;
        }
        var pack = Open(p, root);
        Require(pack.Rid == rid && pack.Flavor == "CoreCLR" && pack.SourceBuilt == source && pack.Bundled, rid);
        Require(pack.Assemblies.Count == 181 && pack.NativeNotices().All(File.Exists), rid);
        Require(pack.NativeLibraries.Count == (!RuntimeBaseline.HasOfficial(rid) || p.System == TargetSystem.Windows
            ? 0 : p.System == TargetSystem.TvOS ? 4 : p.IsApple ? 5 : p.System == TargetSystem.Linux ? 3 : 4), "Wrong PAL " + rid);
        if (p.System is TargetSystem.WatchOS or TargetSystem.VisionOS)
        {
            // Only the audited IL layer can be reused. watchOS needs the
            // tvOS System.Net.Security build without GSS.framework imports.
            string donor = (p.System == TargetSystem.WatchOS ? "tvos" : "ios")
                + (p.Apple!.Simulator ? "simulator-arm64" : "-arm64");
            Require(JsonNode.DeepEquals(targets[rid]!["layers"], targets[donor]!["layers"]) &&
                    !JsonNode.DeepEquals(targets[rid]!["coreLib"], targets[donor]!["coreLib"]),
                "Wrong Apple IL layer or reused CoreLib " + rid);
        }
        Require(pack.Assemblies.ContainsKey("System.Runtime.Numerics"), "Missing numerics " + rid);
        foreach (string path in pack.Assemblies.Values)
            if (path != pack.CoreLibPath) layerPaths.Add(Path.GetDirectoryName(path)!);
        using var pe = new PEReader(File.OpenRead(pack.CoreLibPath));
        var reader = pe.GetMetadataReader();
        Require(TargetFrameworkAssets.RuntimePackVersion(reader) == pack.Version, "Wrong CoreLib version " + rid);
        var selection = pack.Selection(p)!;
        Require(selection.Cpu == p.Cpu && selection.PointerBits == p.PointerBits, "CPU selection " + rid);
        Require(selection.AppleSimulator == (p.Apple?.Simulator == true), "Simulator ABI " + rid);
        Require(identities.Add(selection.Identity), "Shared target identity " + rid);
        var inputs = new[] { typeof(Program).Assembly.Location, pack.CoreLibPath, pack.Assemblies["System.Console"] };
        Require(selection.Classify(inputs, p.Platform).SetEquals([1, 2]), "Membership " + rid);
        Reject(() => selection.Classify(inputs, "other"), "target OS");
        if (source)
        {
            var meta = new Dictionary<string, string>();
            foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(handle);
                if (!TargetFrameworkAssets.IsReflectionAttribute(reader, attribute, "AssemblyMetadataAttribute")) continue;
                var blob = reader.GetBlobReader(attribute.Value);
                Require(blob.ReadUInt16() == 1, "attribute");
                meta.Add(blob.ReadSerializedString()!, blob.ReadSerializedString()!);
            }
            Require(meta["WindAOT.Target"] == rid && meta["WindAOT.DataModel"] == p.DataModel &&
                int.Parse(meta["WindAOT.PointerBits"]) == p.PointerBits &&
                int.Parse(meta["WindAOT.ArchitectureCode"]) == p.ArchitectureCode &&
                meta["WindAOT.ByteOrder"] == p.Endian.ToString().ToLowerInvariant() &&
                meta["WindAOT.RuntimeCommit"] == RuntimeBaseline.RuntimeCommit &&
                meta["WindAOT.VmrCommit"] == RuntimeBaseline.VmrCommit, "Wrong CoreLib ABI " + rid);
        }
        pack.Verify();
    }
    // visionOS and watchOS share audited IL (never CoreLib or PAL) with the matching iOS family.
    int expectedLayers = source
        ? 1 + profiles.Select(p => RuntimeBaseline.Layer(p.RidOS).GetProperty("source").GetString()).Distinct().Count()
        : expected;
    Require(identities.Count == targets.Count && layerPaths.Count == expectedLayers, "Layer or RID coverage");
    Reject(() => RuntimePack.ResolveTarget(arm, root, sdkVersion: "11.0.999"), "SDK");
    var sdk = RuntimePack.ResolveTarget(arm, root, sdkVersion: RuntimeBaseline.Version);
    Require(sdk.MatchesAndroidSdk("android-arm64", RuntimeBaseline.Version) &&
        !sdk.MatchesAndroidSdk("android-x64", RuntimeBaseline.Version) &&
        !linuxPack.MatchesAndroidSdk("linux-x64", RuntimeBaseline.Version), "SDK target and native PAL");
    var emitted = new Version(11, 0, ushort.MaxValue, ushort.MaxValue);
    const string mismatch = "Framework reference mismatch";
    foreach (string name in new[] { "System.Runtime", "System.Runtime.InteropServices" })
    {
        sdk.RequireReference("map", name, emitted, null, true, sdkTypeMap: true);
        Reject(() => sdk.RequireReference("app", name, emitted, null, true), mismatch);
        Reject(() => linuxPack.RequireReference("map", name, emitted, null, true, true), mismatch);
        Reject(() => sdk.RequireReference("map", name, emitted, null, false, true), mismatch);
        Reject(() => sdk.RequireReference("map", name, emitted, 0x1234, true, true), mismatch);
        Reject(() => sdk.RequireReference("map", name, new Version(12, 0, 65535, 65535), null, true, true), mismatch);
        Reject(() => sdk.RequireReference("map", name, new Version(11, 0, 1, 65535), null, true, true), mismatch);
    }
    Reject(() => sdk.RequireReference("map", "System.Console", emitted, null, true, true), mismatch);
    if (source)
    {
        Reject(() => RuntimePack.ResolveTarget(arm, root, legacy: true, sdkVersion: RuntimeBaseline.Version), "SDK");
        Reject(() => RuntimePack.ResolveTarget(Android("x86"), root), "globalization PAL");
    }
    else
    {
        Reject(() => Open(Desktop("linux", "ppc64"), root), "linux-ppc64");
        Reject(() => Open(Android("x86"), root), "android-x86");
    }
    Reject(() => Open(TargetProfile.Resolve("android", null, "arm64-v8a", "23"), root), "API 24");

    // Only mutate scratch copies. Manifest tampering must fail even if its new
    // hash is consistent with the substituted DLL and the selected host SDK.
    var tmp = Directory.CreateTempSubdirectory("WindAOT-runtime-");
    try
    {
        string dest = tmp.FullName;
        string tool = Directory.CreateDirectory(Path.Combine(dest, "test tool")).FullName;
        string installed = Path.Combine(tool, "packs");
        Require(RuntimePack.FindInstalledPack(tool) == null, "No installed bundle");
        File.WriteAllText(installed, "incomplete");
        Reject(() => RuntimePack.FindInstalledPack(tool), "pack directory");
        File.Delete(installed);
        Directory.CreateDirectory(installed);
        Reject(() => RuntimePack.FindInstalledPack(tool), "Incomplete installed");
        File.WriteAllText(Path.Combine(installed, Manifest), json);
        Require(RuntimePack.FindInstalledPack(tool) == installed, "Installed bundle discovery");
        Reject(() => Open(win, installed), "layers");
        string manifest = Path.Combine(dest, Manifest);
        void Invalid(string changed, string message)
        {
            File.WriteAllText(manifest, changed);
            Reject(() => Open(win, dest), message);
        }
        Invalid("{\"version\":\"11.0.1\"," + json[1..], "version");
        Invalid(json.Replace("11.0.1", "11.0.999"), "baseline");
        Invalid(json.Replace(RuntimeBaseline.RuntimeCommit, new string('0', 40)), "baseline");
        Invalid(json.Replace("win-x86", "../win-x86"), "target");
        Invalid(json.Replace(targets["win-x64"]!["coreLib"]!.ToString(), targets["win-x86"]!["coreLib"]!.ToString()),
            "locked CoreLib");
        var selected = Open(win, root);
        string Copy(string path)
        {
            var file = Path.Combine(dest, Path.GetRelativePath(root, path));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.Copy(path, file, true);
            return file;
        }
        foreach (var asset in selected.Assemblies.Values.Concat(selected.NativeNotices())) Copy(asset);
        Copy(Path.Combine(root, Manifest));
        var relocated = Open(win, dest);
        Require(relocated.Selection(win)!.Identity == selected.Selection(win)!.Identity, "Host paths changed identity");
        string local = relocated.Assemblies["System.Console"];
        byte[] changed = File.ReadAllBytes(local);
        changed[^1] ^= 1;
        File.WriteAllBytes(local, changed);
        Reject(relocated.Verify, "changed");
        Reject(() => relocated.Selection(win)!.Classify([local], win.Platform), "changed");
        Reject(() => Open(win, dest), "inventory");
        Copy(selected.Assemblies["System.Console"]);
        File.Copy(Open(Desktop("windows", "x86"), root).CoreLibPath, relocated.CoreLibPath, true);
        Reject(() => Open(win, dest), source ? "digest" : "inventory");
        Copy(selected.CoreLibPath);
        File.Delete(local);
        Reject(() => Open(win, dest), "inventory");
        var android = Open(arm, root);
        foreach (var file in android.Assemblies.Values.Concat(android.NativeNotices()).Concat(android.NativeLibraries))
            Copy(file);
        var global = Open(arm, dest).GlobalizationLibrary;
        File.WriteAllBytes(global, [0, 1, 2]);
        Reject(() => Open(arm, dest), "digest");
    }
    finally { tmp.Delete(recursive: true); }
    Console.WriteLine($"PASS {identities.Count} targets, {layerPaths.Count} layers, profile alignment, relocation and tampering");
}
