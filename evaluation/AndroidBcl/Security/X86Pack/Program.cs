using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Dn2Cpp;
using WindAOT;

if (args.Length is not (3 or 5) || Path.Exists(args[2]))
    throw new ArgumentException("X86Pack <JNI only> <original four ABI pack> <new scratch directory> [<ICU only> <both>]");

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidDataException(name);
    Console.WriteLine("PASS " + name);
}

static void Reject(Action action, string reason)
{
    try { action(); }
    catch (InvalidDataException ex) when (ex.Message.Contains(reason, StringComparison.Ordinal))
    {
        Console.WriteLine("PASS rejected " + reason);
        return;
    }
    throw new InvalidDataException("Expected rejection for " + reason);
}

var profile = TargetProfile.Resolve("android", null, "x86", "24");
var newer = Path.GetFullPath(args[0]);
var older = Path.GetFullPath(args[1]);
var work = Directory.CreateDirectory(args[2]).FullName;
var pack = RuntimePack.ResolveTarget(profile, newer, invariant: true);
var baseline = RuntimePack.ResolveTarget(profile, older, invariant: true);
Check(pack.SourceBuilt && baseline.SourceBuilt && pack.Rid == "android-x86" &&
    pack.CoreLibSha256 == baseline.CoreLibSha256 && pack.ManagedSha256 == baseline.ManagedSha256,
    "source CoreLib and IL inventory unchanged");
Check(pack.NativeLibraries.Count == 2 && pack.GlobalizationLibrary.Length == 0 &&
    !pack.MatchesAndroidSdk(pack.Rid, RuntimeBaseline.Version) && !RuntimeBaseline.HasOfficial(pack.Rid),
    "JNI assets only");
Check(pack.Selection(profile)?.Tls == ManagedCryptoRoute.Framework &&
    pack.Selection(profile, tlsProvider: "mbedtls")?.Tls == ManagedCryptoRoute.MbedTls,
    "system default and opt-in Mbed TLS");
Check(baseline.NativeLibraries.Count == 0 && baseline.Selection(profile)?.Tls == ManagedCryptoRoute.Framework,
    "original pack without cryptography");
Reject(() => baseline.Selection(profile, tlsProvider: "mbedtls"), "lacks the Android cryptography PAL");
Reject(() => RuntimePack.ResolveTarget(profile, newer), "No audited globalization PAL");
Reject(() => RuntimePack.ResolveTarget(TargetProfile.Resolve("android", null, "x86", "23"), newer,
    invariant: true), "requires Android API 24");
var legacy = RuntimePack.ResolveTarget(profile, newer, legacy: true, invariant: true);
Check(legacy.NativeLibraries.Count == 0, "legacy target does not acquire a modern PAL");
Reject(() => legacy.Selection(profile, tlsProvider: "mbedtls"), "lacks the Android cryptography PAL");

var imports = new SortedSet<string>(StringComparer.Ordinal);
var globalization = new HashSet<string>(StringComparer.Ordinal);
foreach (string assembly in pack.Assemblies.Values)
{
    using var file = File.OpenRead(assembly);
    using var pe = new PEReader(file);
    var md = pe.GetMetadataReader();
    foreach (var handle in md.MethodDefinitions)
    {
        var method = md.GetMethodDefinition(handle);
        if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
        var import = method.GetImport();
        if (import.Module.IsNil) continue;
        string module = md.GetString(md.GetModuleReference(import.Module).Name);
        if (module is "libSystem.Security.Cryptography.Native.Android" or "System.Security.Cryptography.Native.Android")
            imports.Add(md.GetString(import.Name));
        else if (module is "libSystem.Globalization.Native" or "System.Globalization.Native")
            globalization.Add(md.GetString(import.Name));
    }
}
string manifest = Path.Combine(work, "android-crypto-imports.txt");
File.WriteAllLines(manifest, imports);
pack.ValidateAndroidCrypto(work, profile);
Check(imports.Count == 161, "161 distinct Android cryptography imports");
Reject(() => baseline.ValidateAndroidCrypto(work, profile), "lacks the Android cryptography PAL");
File.AppendAllText(manifest, "MissingTestImport\n");
Reject(() => pack.ValidateAndroidCrypto(work, profile), "MissingTestImport");
string identity = AndroidPackPal.JavaIdentity(File.ReadAllBytes(pack.AndroidCryptoAsset(AndroidPackPal.CryptoJar)));
foreach (string rid in new[] { "android-arm", "android-arm64", "android-x64" })
{
    string jar = Path.Combine(older, "targets", rid, "native", AndroidPackPal.CryptoJar);
    Check(identity == AndroidPackPal.JavaIdentity(File.ReadAllBytes(jar)), "same Java classes as " + rid);
}

if (args.Length == 5)
{
    var icu = RuntimePack.ResolveTarget(profile, Path.GetFullPath(args[3]));
    string combined = Path.GetFullPath(args[4]);
    var both = RuntimePack.ResolveTarget(profile, combined);
    Check(icu.NativeLibraries.Count == 1 && icu.NativeLibraries.Single() == icu.GlobalizationLibrary &&
        both.NativeLibraries.Count == 3 && both.GlobalizationHash == icu.GlobalizationHash,
        "standalone and combined globalization PAL");
    Check(icu.CoreLibSha256 == baseline.CoreLibSha256 && icu.ManagedSha256 == baseline.ManagedSha256 &&
        both.CoreLibSha256 == baseline.CoreLibSha256 && both.ManagedSha256 == baseline.ManagedSha256,
        "identical managed assemblies in all four layouts");
    Check(!both.MatchesAndroidSdk("android-x86", RuntimeBaseline.Version) &&
        both.Selection(profile)?.Tls == ManagedCryptoRoute.Framework &&
        both.Selection(profile, tlsProvider: "mbedtls")?.Tls == ManagedCryptoRoute.MbedTls,
        "combined PAL preserves provider and SDK boundary");
    Check(globalization.Count == 37 && ElfExports.Match(File.ReadAllBytes(icu.GlobalizationLibrary),
        wide: false, big: false, globalization) && globalization.Count == 0,
        "37 distinct Android globalization imports");
    Reject(() => icu.Selection(profile, tlsProvider: "mbedtls"), "lacks the Android cryptography PAL");
    Reject(() => RuntimePack.ResolveTarget(TargetProfile.Resolve("android", null, "x86", "23"), args[3]),
        "requires Android API 24");
    File.WriteAllLines(manifest, imports);
    both.ValidateAndroidCrypto(work, profile);
    Reject(() => icu.ValidateAndroidCrypto(work, profile), "lacks the Android cryptography PAL");
    var oldNdk = RuntimePack.ResolveTarget(profile, combined, legacy: true, invariant: true);
    Check(oldNdk.NativeLibraries.Count == 0 && oldNdk.GlobalizationLibrary.Length == 0,
        "legacy ignores both optional groups");
}
