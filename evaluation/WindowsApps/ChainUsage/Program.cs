using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

const string Server = "1.3.6.1.5.5.7.3.1", Client = "1.3.6.1.5.5.7.3.2", Any = "2.5.29.37.0";
const X509ChainStatusFlags WrongUsage = X509ChainStatusFlags.NotValidForUsage;
string mode = args.Single();
if (mode is not ("system" or "portable" or "portable-proof")) return 2;
int checks = 0;
void Check(bool result, string label)
{
    if (!result) throw new InvalidOperationException(label);
    Console.WriteLine("PASS " + label);
    ++checks;
}

static X509Certificate2 Read(string name) =>
    X509CertificateLoader.LoadCertificateFromFile(Path.Combine(AppContext.BaseDirectory, "usage", name + ".der"));
static X509ChainStatusFlags Flags(X509ChainStatus[] entries)
{
    X509ChainStatusFlags result = 0;
    foreach (var entry in entries) result |= entry.Status;
    return result;
}

try
{
    using var root = Read("root");
    using var restricted = Read("client-root");
    using var issuer = Read("issuer");
    using var limited = Read("client-issuer");
    using var chain = new X509Chain();
    X509ChainPolicy Policy(params string[] purposes)
    {
        var policy = chain.ChainPolicy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            RevocationMode = X509RevocationMode.NoCheck,
            DisableCertificateDownloads = true
        };
        policy.CustomTrustStore.Add(root);
        foreach (string id in purposes) policy.ApplicationPolicy.Add(new Oid(id, null));
        return policy;
    }

    // Check the entire path, including unaffected certificates, on the same
    // chain instance. A rejection must not leak into the next Build.
    void PathResult(string label, string name, int length, int affected)
    {
        using var leaf = Read(name);
        bool valid = chain.Build(leaf);
        bool correct = valid == (affected == 0) && chain.ChainElements.Count == length &&
            Flags(chain.ChainStatus) == (affected == 0 ? 0 : WrongUsage);
        for (int i = 0; i < chain.ChainElements.Count; i++)
        {
            var status = Flags(chain.ChainElements[i].ChainElementStatus);
            if (status != (i < affected ? WrongUsage : 0)) correct = false;
        }
        Check(correct, label);
    }
    Policy(Server);
    PathResult("server", "rsa-direct", 2, 0);
    PathResult("wrong leaf", "client-only", 2, 1);
    Policy(Client);
    PathResult("client", "client-only", 2, 0);
    PathResult("server only", "rsa-direct", 2, 1);
    Policy(Server, Client);
    PathResult("both required", "rsa-direct", 2, 1);
    PathResult("both present", "both", 2, 0);
    PathResult("any usage", "any", 2, 0);
    PathResult("no restriction", "absent", 2, 0);
    Policy(Any);
    PathResult("wildcard requested explicitly", "both", 2, 1);
    Policy("1.2.3.4.5");
    PathResult("private purpose", "private", 2, 0);
    PathResult("private purpose mismatch", "both", 2, 1);
    Policy(Server).ExtraStore.Add(issuer);
    PathResult("unrestricted issuer", "rsa", 3, 0);
    Policy(Server).ExtraStore.Add(limited);
    PathResult("restricted issuer", "rsa", 3, 2);
    var atRoot = Policy(Server);
    atRoot.ExtraStore.Add(issuer);
    atRoot.CustomTrustStore.Clear();
    atRoot.CustomTrustStore.Add(restricted);
    PathResult("restricted root", "rsa", 3, 3);
    Policy();
    PathResult("policy reset", "client-only", 2, 0);
    using var expired = Read("expired");
    Policy(Client);
    Check(!chain.Build(expired) && Flags(chain.ChainStatus) == (X509ChainStatusFlags.NotTimeValid | WrongUsage) &&
        Flags(chain.ChainElements[0].ChainElementStatus) == Flags(chain.ChainStatus), "time and purpose failures retained");

    if (mode != "system")
    {
        using var leaf = Read("rsa-direct");
        void Reject(string label, Action action)
        {
            try { action(); }
            catch (PlatformNotSupportedException) { Check(true, label); return; }
            throw new InvalidOperationException(label);
        }
        Policy(Client).VerificationFlags = X509VerificationFlags.IgnoreWrongUsage;
        Reject("no implicit usage exceptions", () => chain.Build(leaf));
        Policy(Server).CertificatePolicy.Add(new Oid("1.2.3.4", null));
        Reject("no certificate policy fallback", () => chain.Build(leaf));
        Policy(Server).RevocationMode = X509RevocationMode.Offline;
        Reject("no revocation fallback", () => chain.Build(leaf));
        Policy("not-an-oid");
        try { chain.Build(leaf); throw new InvalidOperationException("invalid OID accepted"); }
        catch (CryptographicException) { Check(true, "reject malformed OID"); }
    }
    Console.WriteLine($"PASS {checks} application policy checks");
    return mode == "portable-proof" ? 100 + checks : 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    return 1;
}
