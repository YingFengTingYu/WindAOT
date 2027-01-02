using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

internal static partial class Program
{
    private static void Certificates(bool legacy)
    {
        byte[] der = FileBytes("rsa.der");
        using var file = X509CertificateLoader.LoadCertificateFromFile(Path.Combine(_dir, "rsa.der"));
        byte[] pem = Encoding.ASCII.GetBytes(PemEncoding.WriteString("CERTIFICATE", der));
        using var leaf = X509CertificateLoader.LoadCertificate(pem);
        using var copy = new X509Certificate2(leaf);
        leaf.Dispose();
        Check(file.RawDataMemory.Span.SequenceEqual(der) && copy.Export(X509ContentType.Cert).AsSpan().SequenceEqual(der),
            "DER, PEM, file, independent certificate copy");
        byte[] mutable = copy.RawData;
        mutable[0] ^= 1;
        Check(copy.RawDataMemory.Span.SequenceEqual(der), "independent DER buffer");
        Check(copy.Version == 3 && copy.Subject == "CN=" + Host && copy.Issuer == "CN=Local Issuer" &&
            copy.SubjectName.Name == copy.Subject && copy.IssuerName.Name == copy.Issuer, "X.500 names and version");
        Check(copy.GetNameInfo(X509NameType.DnsName, false) == Host &&
            copy.GetNameInfo(X509NameType.DnsFromAlternativeName, false) == Host &&
            copy.GetNameInfo(X509NameType.SimpleName, true) == "Local Issuer" &&
            copy.GetNameInfo(X509NameType.DnsName, true) == "Local Issuer" &&
            copy.GetNameInfo(X509NameType.EmailName, false) == "" &&
            copy.GetNameInfo(X509NameType.UrlName, false) == "" &&
            copy.GetNameInfo(X509NameType.UpnName, false) == "", "subject and issuer name selection");
        var tbs = new AsnReader(der, AsnEncodingRules.DER).ReadSequence().ReadSequence();
        tbs.ReadEncodedValue(); // v3 version
        byte[] serial = tbs.ReadIntegerBytes().ToArray();
        Check(copy.SerialNumberBytes.Span.SequenceEqual(serial) && copy.SerialNumber == Convert.ToHexString(serial),
            "big-endian serial number");
        Check(copy.Thumbprint == Convert.ToHexString(SHA1.HashData(der)) &&
              copy.GetCertHash(HashAlgorithmName.SHA256).AsSpan().SequenceEqual(SHA256.HashData(der)), "thumbprints");
        Check(copy.GetKeyAlgorithm() == "1.2.840.113549.1.1.1" && copy.SignatureAlgorithm.Value == "1.2.840.113549.1.1.11" &&
            copy.GetKeyAlgorithmParameters().AsSpan().SequenceEqual(new byte[] { 5, 0 }), "RSA algorithm identifiers");
        Check(copy.NotBefore < DateTime.Now && copy.NotAfter > DateTime.Now &&
            copy.Extensions.Count == 5 && copy.Extensions["2.5.29.19"]?.Critical == true &&
            copy.Extensions["2.5.29.17"]?.Critical == false, "validity and extensions");
        using var identity = WithKey(copy, "rsa", ephemeral: true);
        using var privateCopy = new X509Certificate2(identity);
        identity.Dispose();
        using var rsa = privateCopy.GetRSAPrivateKey();
        using var pub = copy.GetRSAPublicKey();
        Check(!copy.HasPrivateKey && privateCopy.HasPrivateKey && rsa != null && pub != null &&
            pub.VerifyData(der, rsa.SignData(der, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), "independent private key copy");
        using var issuer = Read("issuer");
        Expect<ArgumentException>(() => issuer.CopyWithPrivateKey(rsa!), "mismatched key");
        using var chain = new X509Chain();
        if (legacy && !_strict) ExpectUnsupported(() => chain.Build(leaf), "disabled chain with disposed leaf");
        else Expect<ArgumentException>(() => chain.Build(leaf), "disposed leaf");
        Expect<CryptographicException>(() => X509CertificateLoader.LoadCertificate(der.AsSpan(0, der.Length - 1)),
            "truncated DER");
        Expect<CryptographicException>(() => X509CertificateLoader.LoadCertificate(new byte[] { 0x30, 0x00 }),
            "empty certificate sequence");
        if (!legacy) return;
        byte[] trailing = new byte[der.Length + 1];
        der.CopyTo(trailing, 0);
        Expect<CryptographicException>(() => X509CertificateLoader.LoadCertificate(trailing), "trailing DER data");
        Expect<CryptographicException>(() => X509CertificateLoader.LoadCertificate(pem.Concat(pem).ToArray()), "multiple PEM blocks");
        ExpectUnsupported(() => _ = copy.Handle, "no synthetic native handle");
        ExpectUnsupported(() => copy.Export(X509ContentType.Pfx), "unsupported PFX export");
    }

    private static void Expect<T>(Action action, string name) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, name); return; }
        throw new InvalidOperationException("Accepted " + name);
    }
}
