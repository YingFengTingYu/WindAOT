using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

// The portable probe must never open a system store or import a private key.
string mode = args.Single();
if (mode is not ("reference" or "portable" or "portable-proof")) return 2;
int checks = 0;
void Check(bool value, string label)
{
    if (!value) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    checks++;
}
void Unsupported(Action action, string label)
{
    try { action(); }
    catch (PlatformNotSupportedException) { Check(true, label); return; }
    throw new InvalidOperationException(label);
}

try
{
    var folder = Path.Combine(AppContext.BaseDirectory, "certificates");
    string file = Path.Combine(folder, "names.der");
    byte[] der = File.ReadAllBytes(file);
    using var cert = X509CertificateLoader.LoadCertificate(der);
    Check(cert.Subject == "CN=common.example.test" &&
        cert.GetNameInfo(X509NameType.SimpleName, false) == "common.example.test", "common name");
    Check(cert.GetNameInfo(X509NameType.DnsName, false) == "primary.example.test" &&
        cert.GetNameInfo(X509NameType.DnsFromAlternativeName, false) == "primary.example.test", "first DNS SAN");
    Check(cert.GetNameInfo(X509NameType.EmailName, false) == "contact@example.test" &&
        cert.GetNameInfo(X509NameType.UpnName, false) == "user@example.test" &&
        cert.GetNameInfo(X509NameType.UrlName, false) == "https://test.example.test/path", "email, UPN and URI SAN");
    Check(cert.GetNameInfo(X509NameType.DnsName, true) == "common.example.test" &&
        cert.GetNameInfo(X509NameType.UpnName, true) == "", "issuer and subject are independent");
    Check(cert.Extensions["2.5.29.19"] is X509BasicConstraintsExtension
        { Critical: true, CertificateAuthority: false, HasPathLengthConstraint: false }, "basic constraints");
    Check(cert.Extensions["2.5.29.15"] is X509KeyUsageExtension
        { Critical: true, KeyUsages: X509KeyUsageFlags.DigitalSignature }, "key usage");
    Check(cert.Extensions["2.5.29.37"] is X509EnhancedKeyUsageExtension eku &&
        eku.EnhancedKeyUsages.Count == 1 && eku.EnhancedKeyUsages[0].Value == "1.3.6.1.5.5.7.3.1", "server EKU");
    Check(cert.Extensions["2.5.29.14"] is X509SubjectKeyIdentifierExtension ski &&
        ski.SubjectKeyIdentifier == Convert.ToHexString(SHA1.HashData(cert.GetPublicKey())), "subject key identifier");
    Check(cert.Extensions["2.5.29.17"] is X509SubjectAlternativeNameExtension san &&
        san.EnumerateDnsNames().SequenceEqual(new[] { "primary.example.test", "alias.example.test" }), "typed SAN");
    Check(cert.MatchesHostname("ALIAS.EXAMPLE.TEST") && !cert.MatchesHostname("common.example.test") &&
        !cert.MatchesHostname("wrong.example.test"), "DNS SAN takes precedence over CN");
    string pem = cert.ExportCertificatePem();
    var all = new X509Certificate2Collection();
    all.ImportFromPem(pem);
    Check(all.Count == 1 && all[0].RawDataMemory.Span.SequenceEqual(der), "PEM collection");
    foreach (var item in all) item.Dispose();
    Check(X509Certificate2.GetCertContentType(der) == X509ContentType.Cert &&
        X509Certificate2.GetCertContentType(file) == X509ContentType.Cert &&
        X509Certificate2.GetCertContentType(Encoding.ASCII.GetBytes(pem)) == X509ContentType.Cert, "DER, PEM and file content type");
    try
    {
        X509Certificate2.GetCertContentType(new byte[] { 1, 255, 1 });
        throw new InvalidOperationException("accepted invalid certificate");
    }
    catch (CryptographicException) { Check(true, "reject invalid certificate"); }

    string pfx = Path.Combine(folder, "public.pfx");
    byte[] pfxBytes = File.ReadAllBytes(pfx);
    if (mode == "reference")
    {
        using var publicOnly = X509CertificateLoader.LoadPkcs12(pfxBytes, null, X509KeyStorageFlags.EphemeralKeySet);
        Check(!publicOnly.HasPrivateKey && publicOnly.RawDataMemory.Span.SequenceEqual(der), "public-only PFX fixture");
    }
    else
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        Unsupported(() => store.Open(OpenFlags.ReadOnly), "system store unavailable");
        Unsupported(() => X509CertificateLoader.LoadPkcs12(pfxBytes, null), "PFX input");
        Unsupported(() => X509CertificateLoader.LoadPkcs12FromFile(pfx, (string?)null), "PFX file");
        Unsupported(() => X509CertificateLoader.LoadPkcs12Collection(pfxBytes, null), "PFX collection");
        Unsupported(() => X509CertificateLoader.LoadPkcs12CollectionFromFile(pfx, (string?)null), "PFX collection file");
    }
    Console.WriteLine($"PASS {checks} certificate checks");
    return mode == "portable-proof" ? 100 + checks : 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e);
    return 1;
}
