using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

if (args is not ([_] or [_, "--offline-lab" or "--usage"]) || Directory.Exists(args[0]))
    throw new ArgumentException("Supply a new local directory for disposable fixtures and optionally --offline-lab or --usage.");
string output = Directory.CreateDirectory(args[0]).FullName;
var now = DateTimeOffset.UtcNow;
// The offline ARM lab's firmware clock can predate the build host. Keep
// its clock unchanged and make the negative fixture expire before either
// clock. Never install these generated roots or distribute the identities.
var epoch = args.Length == 2 ? new DateTimeOffset(2012, 1, 1, 0, 0, 0, TimeSpan.Zero) : now;
var start = epoch.AddYears(-2);
var end = now.AddYears(2);

CertificateRequest Request(string cn, AsymmetricAlgorithm key, bool ca, bool server = true, string[]? usages = null)
{
    var req = key is RSA rsa
        ? new CertificateRequest("CN=" + cn, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
        : new CertificateRequest("CN=" + cn, (ECDsa)key, HashAlgorithmName.SHA256);
    req.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
    req.CertificateExtensions.Add(new X509KeyUsageExtension(
        ca ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign : X509KeyUsageFlags.DigitalSignature, true));
    req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
    if (!ca)
    {
        var alt = new SubjectAlternativeNameBuilder();
        alt.AddDnsName("server.example.test");
        req.CertificateExtensions.Add(alt.Build());
        usages ??= [server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2"];
    }
    if (usages is { Length: > 0 })
    {
        var purposes = new OidCollection();
        foreach (string id in usages) purposes.Add(new Oid(id, null));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(purposes, false));
    }
    return req;
}
void Write(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(output, name), bytes);
void Key(string name, AsymmetricAlgorithm key)
{
    byte[] secret = key.ExportPkcs8PrivateKey();
    try { Write(name + ".pk8", secret); }
    finally { CryptographicOperations.ZeroMemory(secret); }
}
void Damaged(string name, X509Certificate2 cert)
{
    byte[] bytes = cert.RawData;
    bytes[^1] ^= 1;
    Write(name + ".der", bytes);
}
X509Certificate2 Issue(CertificateRequest r, X509Certificate2 issuer, DateTimeOffset from, DateTimeOffset to)
{
    using var key = issuer.GetRSAPrivateKey()!;
    return r.Create(issuer.SubjectName, X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1),
        from, to, RandomNumberGenerator.GetBytes(16));
}
using var rootKey = RSA.Create(2048);
using var root = Request("Local Test Trust", rootKey, true).CreateSelfSigned(start, end);
using var otherKey = RSA.Create(2048);
using var other = Request("Unrelated Test Root", otherKey, true).CreateSelfSigned(start, end);
using var caKey = RSA.Create(2048);
using var issuerPublic = Issue(Request("Local Issuer", caKey, true), root, start, end);
using var issuer = issuerPublic.CopyWithPrivateKey(caKey);
using var nonCa = Issue(Request("Local Issuer", caKey, false), root, start, end);
Write("root.der", root.RawData);
Write("other.der", other.RawData);
Write("issuer.der", issuer.RawData);
Write("not-ca.der", nonCa.RawData);
Damaged("bad-root", root);

using var leafKey = RSA.Create(2048);
using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
foreach (var (name, key) in new (string, AsymmetricAlgorithm)[] { ("rsa", leafKey), ("ec", ec) })
{
    using var leaf = Issue(Request("server.example.test", key, false), issuer, epoch.AddDays(-4), now.AddMonths(6));
    using var direct = Issue(Request("server.example.test", key, false), root, epoch.AddDays(-4), now.AddMonths(6));
    Write(name + ".der", leaf.RawData);
    Write(name + "-direct.der", direct.RawData);
    if (args.Length < 2 || args[1] != "--usage") Key(name, key);
    if (name == "rsa") Damaged("bad-leaf", leaf);
}
using var expired = Issue(Request("server.example.test", leafKey, false), root, epoch.AddMonths(-6), epoch.AddDays(-2));
using var wrong = Issue(Request("server.example.test", leafKey, false, server: false), root, epoch.AddDays(-1), now.AddDays(2));
Write("expired.der", expired.RawData);
Write("client-only.der", wrong.RawData);
if (args.Length == 2 && args[1] == "--usage")
{
    const string server = "1.3.6.1.5.5.7.3.1", client = "1.3.6.1.5.5.7.3.2";
    // Hold the names and keys constant while changing only the issuer EKU.
    using var limitedRoot = Request("Local Test Trust", rootKey, true, usages: [client]).CreateSelfSigned(start, end);
    using var limitedCA = Issue(Request("Local Issuer", caKey, true, usages: [client]), root, start, end);
    Write("client-root.der", limitedRoot.RawData);
    Write("client-issuer.der", limitedCA.RawData);
    foreach (var (name, purposes) in new (string, string[])[]
            { ("both", [server, client]), ("any", ["2.5.29.37.0"]), ("absent", []), ("private", ["1.2.3.4.5"]) })
    {
        using var leaf = Issue(Request("server.example.test", leafKey, false, usages: purposes), root, start, end);
        Write(name + ".der", leaf.RawData);
    }
    Console.WriteLine("Generated public DER certificates for application policy tests.");
    return;
}
Console.WriteLine("Generated disposable RSA and EC identities, two roots and an intermediate.");
