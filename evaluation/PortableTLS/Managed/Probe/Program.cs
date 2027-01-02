using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static partial class Program
{
    private static string _dir = "";
    private static int _checks;
    private static bool _strict;
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.Error.WriteLine("PASS " + name);
        ++_checks;
    }
    private static byte[] FileBytes(string name) => File.ReadAllBytes(Path.Combine(_dir, name));
    private static X509Certificate2 Read(string name) => X509CertificateLoader.LoadCertificate(FileBytes(name + ".der"));
    private static X509ChainPolicy Offline(X509Certificate2 root)
    {
        var policy = new X509ChainPolicy
        {
            RevocationMode = X509RevocationMode.NoCheck,
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            DisableCertificateDownloads = true
        };
        policy.CustomTrustStore.Add(root);
        return policy;
    }
    private static void ExpectUnsupported(Action action, string name)
    {
        try { action(); }
        catch (PlatformNotSupportedException) { Check(true, name); return; }
        throw new InvalidOperationException("Did not reject " + name);
    }
    private static int Main(string[] args)
    {
        if (args.Length < 2) throw new ArgumentException("Probe <fixtures> stock|portable|disabled");
        _dir = args[0];
        _strict = args[1] == "portable";
        if (args[1] is not ("stock" or "portable" or "disabled")) throw new ArgumentException(args[1]);
        try
        {
            if (args.Length == 2 || args[2] == "chain") Chains(args[1] == "disabled");
            else if (args[2] == "policy") StreamPolicy(args[1] == "disabled");
            else if (args[2] == "keys") Keys();
            else if (args[2] is "client" or "server") Wire(args);
            else throw new ArgumentException(args[2]);
            Console.Error.WriteLine($"PASS {_checks} managed checks");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void Chains(bool disabled, bool packaged = false)
    {
        using var leaf = Read("rsa");
        using var root = Read("root");
        using var issuer = Read("issuer");
        using var chain = new X509Chain();
        var policy = chain.ChainPolicy = Offline(root);
        policy.ExtraStore.Add(issuer);
        if (disabled)
        {
            ExpectUnsupported(() => chain.Build(leaf), "disabled X509Chain");
            return;
        }

        Check(chain.Build(leaf), "RSA explicit root");
        Check(chain.ChainElements.Count == 3 && chain.ChainStatus.Length == 0, "full path and aggregate");
        Check(chain.ChainElements[0].Certificate.RawData.AsSpan().SequenceEqual(leaf.RawData) &&
            chain.ChainElements[1].Certificate.RawData.AsSpan().SequenceEqual(issuer.RawData) &&
            chain.ChainElements[2].Certificate.RawData.AsSpan().SequenceEqual(root.RawData), "path order and DER");
        using var copy = chain.ChainElements[0].Certificate;
        chain.Reset();
        Check(chain.ChainStatus.Length == 0 && chain.ChainElements.Count == 0 &&
              copy.RawData.AsSpan().SequenceEqual(leaf.RawData), "independent element and reset");
        using var ec = Read("ec");
        Check(chain.Build(ec), "ECDSA explicit root");
        policy.ExtraStore.Clear();
        Check(!chain.Build(leaf) && chain.ChainStatus.Length > 0, "missing issuer");
        // Windows can report PartialChain only on the aggregate path.
        if (_strict) Check(chain.ChainElements.Count > 0 && chain.ChainElements[0].ChainElementStatus.Length > 0,
            "incomplete path element status");
        policy.ExtraStore.Add(issuer);
        policy.CustomTrustStore.Clear();
        using var other = Read("other");
        policy.CustomTrustStore.Add(other);
        Check(!chain.Build(leaf), "wrong trust root");
        policy.ExtraStore.Add(root);
        Check(!chain.Build(leaf), "ExtraStore cannot grant trust");
        policy.ExtraStore.Remove(root);
        policy.CustomTrustStore.Clear();
        policy.CustomTrustStore.Add(root);
        using var damaged = Read("bad-leaf");
        Check(!chain.Build(damaged), "bad leaf signature");
        using var expired = Read("expired");
        Check(!chain.Build(expired), "expired leaf");
        Check((chain.ChainStatus[0].Status & X509ChainStatusFlags.NotTimeValid) != 0, "time rejection status");
        Check(chain.ChainElements[0].ChainElementStatus.Any(
            s => s.Status == X509ChainStatusFlags.NotTimeValid), "expired element status");
        policy.VerificationTime = expired.NotAfter.ToUniversalTime().AddDays(-1);
        Check(chain.Build(expired), "explicit historical verification time");
        policy.VerificationTime = expired.NotBefore.ToUniversalTime().AddSeconds(-1);
        Check(!chain.Build(expired), "before notBefore");
        policy.VerificationTime = expired.NotBefore.ToUniversalTime();
        Check(chain.Build(expired), "at notBefore");
        policy.VerificationTime = expired.NotAfter.ToUniversalTime().AddSeconds(1);
        Check(!chain.Build(expired), "after notAfter");
        if (_strict)
        {
            policy.VerificationTime = expired.NotAfter.ToUniversalTime();
            Check(!chain.Build(expired), "exclusive notAfter");
        }
        policy.VerificationTimeIgnored = true;
        Check(!chain.Build(expired), "clock scope restored");
        policy.ExtraStore.Clear();
        using var nonCa = Read("not-ca");
        policy.ExtraStore.Add(nonCa);
        Check(!chain.Build(leaf), "issuer must be a CA");
        policy.ExtraStore.Clear();
        policy.ExtraStore.Add(issuer);
        if (!_strict) return;
        using var badRoot = Read("bad-root");
        policy.CustomTrustStore.Clear();
        policy.CustomTrustStore.Add(badRoot);
        Check(!chain.Build(leaf), "anchor self-signature");
        policy.CustomTrustStore.Clear();
        policy.CustomTrustStore.Add(root);
        policy.RevocationMode = X509RevocationMode.Online;
        ExpectUnsupported(() => chain.Build(leaf), "online revocation");
        policy.RevocationMode = X509RevocationMode.Offline;
        ExpectUnsupported(() => chain.Build(leaf), "offline revocation");
        policy.RevocationMode = X509RevocationMode.NoCheck;
        policy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        ExpectUnsupported(() => chain.Build(leaf), "ignore-time policy");
        policy.VerificationFlags = X509VerificationFlags.NoFlag;
        policy.DisableCertificateDownloads = false;
        ExpectUnsupported(() => chain.Build(leaf), "certificate downloads");
        policy.DisableCertificateDownloads = true;
        if (packaged)
        {
            policy.CertificatePolicy.Add(new Oid("1.2.3.4", null));
            ExpectUnsupported(() => chain.Build(leaf), "certificate policy");
        }
        else
        {
            policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
            ExpectUnsupported(() => chain.Build(leaf), "application policy");
        }
        chain.ChainPolicy = new X509ChainPolicy();
        ExpectUnsupported(() => chain.Build(leaf), "system trust");
    }
}
