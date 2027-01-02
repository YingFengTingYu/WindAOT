using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

string mode = args.Single();
if (mode is not ("reference" or "portable" or "portable-proof")) return 2;
int checks = 0;
void Check(bool result, string label)
{
    if (!result) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    checks++;
}

static X509Certificate2 Read(string name) =>
    X509CertificateLoader.LoadCertificateFromFile(Path.Combine(AppContext.BaseDirectory, "offline", name + ".der"));

try
{
    using var root = Read("root");
    using var other = Read("other");
    using var plain = Read("plain");
    using var issuer = Read("issuer");
    using var issuerMeta = Read("issuer-meta");
    using var all = Read("all");
    using var chain = new X509Chain();

    X509ChainPolicy Policy(X509Certificate2 parent, X509Certificate2 anchor)
    {
        var p = chain.ChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        };
        p.CustomTrustStore.Add(anchor);
        p.ExtraStore.Add(parent);
        p.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1", null));
        return p;
    }
    void Accept(string label, X509Certificate2 cert, X509Certificate2 parent)
    {
        Policy(parent, root);
        Check(chain.Build(cert) && chain.ChainStatus.Length == 0 && chain.ChainElements.Count == 3 &&
            chain.ChainElements[0].Certificate.RawDataMemory.Span.SequenceEqual(cert.RawDataMemory.Span) &&
            chain.ChainElements[1].Certificate.RawDataMemory.Span.SequenceEqual(parent.RawDataMemory.Span) &&
            chain.ChainElements[2].Certificate.RawDataMemory.Span.SequenceEqual(root.RawDataMemory.Span), label);
    }
    bool Failed(X509Certificate2 cert, X509ChainStatusFlags reason) =>
        !chain.Build(cert) && chain.ChainStatus.Any(item => (item.Status & reason) != 0);

    Accept("plain", plain, issuer);
    foreach (string name in new[] { "aia", "cdp", "policies", "sct", "metadata" })
    {
        using var cert = Read(name);
        Accept(name, cert, issuer);
    }
    Accept("all leaf metadata", all, issuer);
    Accept("leaf and issuer metadata", all, issuerMeta);
    Policy(issuerMeta, other).ExtraStore.Add(root);
    Check(Failed(all, X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain), "untrusted root");
    using var client = Read("client");
    using var expired = Read("expired");
    Policy(issuerMeta, root);
    Check(Failed(client, X509ChainStatusFlags.NotValidForUsage), "client-only EKU");
    Check(Failed(expired, X509ChainStatusFlags.NotTimeValid), "expired certificate");

    if (mode != "reference")
    {
        void Reject(string name, bool ca)
        {
            try
            {
                using var item = Read(name);
                Policy(ca ? item : issuer, root);
                if (chain.Build(ca ? plain : item)) throw new InvalidOperationException("Accepted " + name);
                Check(true, name + " rejected by chain");
            }
            catch (PlatformNotSupportedException) { Check(true, name + " unsupported"); }
            // These two cases may fail in the certificate parser before chain policy runs.
            catch (CryptographicException) when (name is "critical" or "duplicate")
            {
                Check(true, name + " rejected by provider");
            }
        }
        foreach (string name in new[] { "names", "constraints", "mapping", "inhibit" }) Reject(name, true);
        foreach (string name in new[] { "microsoft", "must-staple", "critical", "duplicate", "duplicate-policy", "truncated-sct" })
            Reject(name, false);

        void Unsupported(string label)
        {
            try { chain.Build(all); }
            catch (PlatformNotSupportedException) { Check(true, label); return; }
            throw new InvalidOperationException("Policy not explicitly rejected: " + label);
        }
        Policy(issuerMeta, root).CertificatePolicy.Add(new Oid("1.3.6.1.4.1.32473.1", null));
        Unsupported("certificate policy requested");
        Policy(issuerMeta, root).RevocationMode = X509RevocationMode.Offline;
        Unsupported("revocation requested");
    }
    Accept("reuse after failure", all, issuerMeta);
    Console.WriteLine($"PASS {checks} offline extension checks");
    return mode == "portable-proof" ? 100 + checks : 0;
}
catch (Exception e)
{
    Console.Error.WriteLine(e);
    return 1;
}
