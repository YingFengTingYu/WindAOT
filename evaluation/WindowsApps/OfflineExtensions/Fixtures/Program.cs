using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

if (args.Length != 1 || Directory.Exists(args[0]))
    throw new ArgumentException("Supply a new local directory for public DER fixtures.");
string output = Directory.CreateDirectory(args[0]).FullName;
const string Policy = "1.3.6.1.4.1.32473.1", Metadata = "1.3.6.1.4.1.32473.2";
const string Server = "1.3.6.1.5.5.7.3.1", Client = "1.3.6.1.5.5.7.3.2";
var hash = HashAlgorithmName.SHA256;
var padding = RSASignaturePadding.Pkcs1;
var now = DateTimeOffset.UtcNow;
var start = new DateTimeOffset(2012, 1, 1, 0, 0, 0, TimeSpan.Zero);
var end = now.AddYears(2);
using var root = RSA.Create(2048);
using var other = RSA.Create(2048);
using var issuer = RSA.Create(2048);
using var leaf = RSA.Create(2048);
var rootName = new X500DistinguishedName("CN=Offline Test Root");
var otherName = new X500DistinguishedName("CN=Unrelated Test Root");
var issuerName = new X500DistinguishedName("CN=Offline Test Issuer");
var leafName = new X500DistinguishedName("CN=server.example.test");
int count = 0;

void Issue(string file, X500DistinguishedName name, RSA key, X500DistinguishedName parent, RSA signer,
    params X509Extension[] extra)
{
    bool ca = key != leaf;
    var request = new CertificateRequest(name, key, hash, padding);
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
    request.CertificateExtensions.Add(new X509KeyUsageExtension(
        ca ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign : X509KeyUsageFlags.DigitalSignature, true));
    request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
    if (!ca)
    {
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("server.example.test");
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid(file == "client" ? Client : Server, null) }, false));
    }
    foreach (var item in extra) request.CertificateExtensions.Add(item);
    var generator = X509SignatureGenerator.CreateForRSA(signer, padding);
    using var cert = request.Create(parent, generator, start, file == "expired" ? start.AddMonths(1) : end,
        RandomNumberGenerator.GetBytes(16));
    byte[] der = file == "duplicate" ? DuplicateLast(cert.RawData, generator) : cert.RawData;
    var document = new AsnReader(der, AsnEncodingRules.DER);
    var certificate = document.ReadSequence();
    document.ThrowIfNotEmpty();
    var tbs = certificate.ReadEncodedValue();
    var algorithm = certificate.ReadEncodedValue();
    byte[] signature = certificate.ReadBitString(out int unused);
    certificate.ThrowIfNotEmpty();
    if (unused != 0 || !algorithm.Span.SequenceEqual(generator.GetSignatureAlgorithmIdentifier(hash)) ||
        !signer.VerifyData(tbs.Span, signature, hash, padding))
        throw new CryptographicException("Invalid fixture signature: " + file);
    // Even the rejection fixtures must load as signed DER on the reference
    // host. Confirm the exact extension OIDs, flags, values and multiplicity.
    using var parsed = X509CertificateLoader.LoadCertificate(der);
    var expected = request.CertificateExtensions;
    if (parsed.HasPrivateKey || parsed.Extensions.Count != expected.Count + (file == "duplicate" ? 1 : 0))
        throw new CryptographicException("Unexpected fixture contents: " + file);
    for (int i = 0; i < parsed.Extensions.Count; i++)
    {
        var actual = parsed.Extensions[i];
        var wanted = expected[Math.Min(i, expected.Count - 1)];
        if (actual.Oid!.Value != wanted.Oid!.Value || actual.Critical != wanted.Critical ||
            !actual.RawData.AsSpan().SequenceEqual(wanted.RawData))
            throw new CryptographicException("Unexpected extension: " + file);
    }
    File.WriteAllBytes(Path.Combine(output, file + ".der"), der);
    count++;
}

static X509Extension Extension(string id, Action<AsnWriter> encode, bool critical = false)
{
    var writer = new AsnWriter(AsnEncodingRules.DER);
    encode(writer);
    return new X509Extension(new Oid(id, null), writer.Encode(), critical);
}

static void PolicyList(AsnWriter w, string oid)
{
    using (w.PushSequence())
    using (w.PushSequence()) w.WriteObjectIdentifier(oid);
}

// Opaque SCT metadata only. The DER OCTET STRING contains one framed test
// entry with placeholder log and signature bytes. No CT log is contacted.
var sct = Extension("1.3.6.1.4.1.11129.2.4.2", w =>
{
    byte[] list = new byte[4 + 47 + 256];
    BinaryPrimitives.WriteUInt16BigEndian(list, (ushort)(list.Length - 2));
    BinaryPrimitives.WriteUInt16BigEndian(list.AsSpan(2), (ushort)(list.Length - 4));
    BinaryPrimitives.WriteInt64BigEndian(list.AsSpan(37), now.ToUnixTimeMilliseconds());
    list[47] = 4;
    list[48] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(list.AsSpan(49), 256);
    w.WriteOctetString(list);
});
var aia = new X509AuthorityInformationAccessExtension(["http://offline.invalid/ocsp"], ["http://offline.invalid/ca.der"], false);
var cdp = CertificateRevocationListBuilder.BuildCrlDistributionPointExtension(["http://offline.invalid/ca.crl"], false);
var policies = Extension("2.5.29.32", w => PolicyList(w, Policy));
var metadata = Extension(Metadata, w => w.WriteInteger(17));
X509Extension[] all = [aia, cdp, policies, sct, metadata];
Issue("root", rootName, root, rootName, root);
Issue("other", otherName, other, otherName, other);
Issue("issuer", issuerName, issuer, rootName, root);
Issue("issuer-meta", issuerName, issuer, rootName, root, aia, cdp, policies, metadata);
Issue("plain", leafName, leaf, issuerName, issuer);
foreach (var (name, item) in new[] { ("aia", aia), ("cdp", cdp), ("policies", policies), ("sct", sct), ("metadata", metadata) })
    Issue(name, leafName, leaf, issuerName, issuer, item);
foreach (var name in new[] { "all", "client", "expired" })
    Issue(name, leafName, leaf, issuerName, issuer, all);

// Use noncritical policy extensions to exercise the offline provider's
// policy gate even when a generic DER parser would skip these extensions.
var zero = new Asn1Tag(TagClass.ContextSpecific, 0);
Issue("names", issuerName, issuer, rootName, root, Extension("2.5.29.30", w =>
{
    using (w.PushSequence())
    using (w.PushSequence(zero))
    using (w.PushSequence())
        w.WriteCharacterString(UniversalTagNumber.IA5String, ".example.test", new Asn1Tag(TagClass.ContextSpecific, 2));
}));
Issue("constraints", issuerName, issuer, rootName, root, Extension("2.5.29.36", w =>
{
    using (w.PushSequence()) w.WriteInteger(1, zero);
}));
Issue("mapping", issuerName, issuer, rootName, root, Extension("2.5.29.33", w =>
{
    using (w.PushSequence())
    using (w.PushSequence())
    {
        w.WriteObjectIdentifier(Policy);
        w.WriteObjectIdentifier("1.3.6.1.4.1.32473.3");
    }
}));
Issue("inhibit", issuerName, issuer, rootName, root, Extension("2.5.29.54", w => w.WriteInteger(1)));
Issue("microsoft", leafName, leaf, issuerName, issuer, Extension("1.3.6.1.4.1.311.21.10", w => PolicyList(w, Server)));
Issue("must-staple", leafName, leaf, issuerName, issuer, Extension("1.3.6.1.5.5.7.1.24", w =>
{
    using (w.PushSequence()) w.WriteInteger(5);
}));
Issue("critical", leafName, leaf, issuerName, issuer, Extension(Metadata, w => w.WriteInteger(17), true));
Issue("duplicate", leafName, leaf, issuerName, issuer, metadata);
Issue("duplicate-policy", leafName, leaf, issuerName, issuer, Extension("2.5.29.32", w =>
{
    using var list = w.PushSequence();
    for (int i = 0; i < 2; i++)
        using (w.PushSequence()) w.WriteObjectIdentifier(Policy);
}));
Issue("truncated-sct", leafName, leaf, issuerName, issuer,
    Extension("1.3.6.1.4.1.11129.2.4.2", w => w.WriteOctetString([0, 3, 0, 2, 0])));
Console.WriteLine($"Generated and verified {count} public DER certificates");

// CertificateRequest forbids duplicate extension OIDs. Repeat only the final
// test metadata extension and sign the resulting TBSCertificate again.
static byte[] DuplicateLast(byte[] original, X509SignatureGenerator signer)
{
    var cert = new AsnReader(original, AsnEncodingRules.DER).ReadSequence();
    var tbs = cert.ReadSequence();
    var wrapper = new Asn1Tag(TagClass.ContextSpecific, 3, true);
    var body = new AsnWriter(AsnEncodingRules.DER);
    using (body.PushSequence())
    {
        while (!tbs.PeekTag().HasSameClassAndValue(wrapper)) body.WriteEncodedValue(tbs.ReadEncodedValue().Span);
        var extensions = tbs.ReadSequence(wrapper).ReadSequence();
        tbs.ThrowIfNotEmpty();
        using (body.PushSequence(wrapper))
        using (body.PushSequence())
        {
            while (extensions.HasData)
            {
                var encoded = extensions.ReadEncodedValue();
                body.WriteEncodedValue(encoded.Span);
                if (!extensions.HasData) body.WriteEncodedValue(encoded.Span);
            }
        }
    }
    byte[] data = body.Encode();
    var result = new AsnWriter(AsnEncodingRules.DER);
    using (result.PushSequence())
    {
        result.WriteEncodedValue(data);
        result.WriteEncodedValue(cert.ReadEncodedValue().Span);
        result.WriteBitString(signer.SignData(data, HashAlgorithmName.SHA256));
    }
    return result.Encode();
}
