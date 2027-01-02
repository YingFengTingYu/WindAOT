using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

string mode = args.Single();
if (mode is not ("reference" or "portable" or "portable-proof")) return 2;
int checks = 0;
void Check(bool value, string label)
{
    if (!value) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    checks++;
}
void RejectMismatch(Func<X509Certificate2> copy, string label)
{
    try { using var unexpected = copy(); }
    catch (ArgumentException) { Check(true, label); return; }
    throw new InvalidOperationException(label);
}

try
{
    // DER for CN=Portable Key Test avoids a dependency on OS name encoding.
    var name = new X500DistinguishedName(Convert.FromHexString("301C311A301806035504031311506F727461626C65204B65792054657374"));
    var hash = HashAlgorithmName.SHA256;
    var padding = RSASignaturePadding.Pkcs1;
    byte[] message = "key association"u8.ToArray();
    DateTimeOffset now = DateTimeOffset.UtcNow;
    X509Certificate2 Issue(PublicKey key, X509SignatureGenerator signer, byte serial) =>
        new CertificateRequest(name, key, hash).Create(name, signer, now.AddDays(-1), now.AddDays(1), new byte[] { serial });

    using var rsa = RSA.Create(2048);
    using var otherRsa = RSA.Create(2048);
    var rsaSigner = X509SignatureGenerator.CreateForRSA(rsa, padding);
    foreach (bool absent in new[] { true, false })
    {
        string label = absent ? "RSA absent parameters" : "RSA DER NULL";
        var key = new PublicKey(new Oid("1.2.840.113549.1.1.1", null),
            absent ? null : new AsnEncodedData(new byte[] { 5, 0 }), new AsnEncodedData(rsa.ExportRSAPublicKey()));
        using var cert = Issue(key, rsaSigner, absent ? (byte)1 : (byte)2);
        var der = cert.RawData;
        RejectMismatch(() => cert.CopyWithPrivateKey(otherRsa), label + " rejects another key");
        using var copy = cert.CopyWithPrivateKey(rsa);
        Check(!cert.HasPrivateKey && copy.HasPrivateKey && copy.RawDataMemory.Span.SequenceEqual(der) &&
            cert.RawDataMemory.Span.SequenceEqual(der), label + " preserves certificate");
        Check((absent ? copy.GetKeyAlgorithmParameters() is null : copy.GetKeyAlgorithmParameters() is [5, 0]) &&
            copy.PublicKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo()),
            label + " preserves public key encoding");
        using var pub = cert.GetRSAPublicKey();
        using var priv = copy.GetRSAPrivateKey();
        Check(pub != null && priv != null && pub.VerifyData(message, priv.SignData(message, hash, padding), hash, padding),
            label + " signs and verifies");
    }

    using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    using var otherEc = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var ecSigner = X509SignatureGenerator.CreateForECDsa(ec);
    using var ecCert = Issue(ecSigner.PublicKey, ecSigner, 3);
    RejectMismatch(() => ecCert.CopyWithPrivateKey(otherEc), "P-256 rejects another key");
    using var ecCopy = ecCert.CopyWithPrivateKey(ec);
    Check(!ecCert.HasPrivateKey && ecCopy.HasPrivateKey && ecCopy.RawDataMemory.Span.SequenceEqual(ecCert.RawDataMemory.Span),
        "P-256 preserves certificate");
    using var ecPub = ecCert.GetECDsaPublicKey();
    using var ecPriv = ecCopy.GetECDsaPrivateKey();
    Check(ecPub != null && ecPriv != null && ecPub.VerifyData(message, ecPriv.SignData(message, hash), hash),
        "P-256 signs and verifies");
    Console.WriteLine($"PASS {checks} certificate key checks");
    return mode == "portable-proof" ? 100 + checks : 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e);
    return 1;
}
