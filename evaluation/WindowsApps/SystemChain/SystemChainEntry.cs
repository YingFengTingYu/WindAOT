using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static class SystemChainEntry
{
    private static int Main()
    {
        try { Program.CheckSystemChain(); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}

internal static partial class Program
{
    internal static void CheckSystemChain()
    {
        _dir = Path.Combine(AppContext.BaseDirectory, "fixtures");
        _strict = false;
        Chains(false);
        using var root = Read("root");
        using var leaf = Read("rsa-direct");
        using var clientOnly = Read("client-only");
        using var expired = Read("expired");
        using var chain = new X509Chain();
        bool Has(X509ChainStatusFlags flag) => chain.ChainStatus.Any(s => (s.Status & flag) != 0);

        X509ChainPolicy policy = chain.ChainPolicy;
        policy.RevocationMode = X509RevocationMode.NoCheck;
        policy.DisableCertificateDownloads = true;
        Check(policy.TrustMode == X509ChainTrustMode.System && !chain.Build(leaf) &&
            Has(X509ChainStatusFlags.PartialChain), "system trust rejects unknown issuer");
        policy.ExtraStore.Add(root);
        Check(!chain.Build(leaf) && Has(X509ChainStatusFlags.UntrustedRoot), "extra issuer remains untrusted");

        policy = chain.ChainPolicy = Offline(root);
        policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
        Check(chain.Build(leaf) && chain.ChainElements.Count == 2, "server application policy");
        Check(!chain.Build(clientOnly) && Has(X509ChainStatusFlags.NotValidForUsage), "client-only rejected");
        policy.VerificationFlags = X509VerificationFlags.IgnoreWrongUsage;
        Check(chain.Build(clientOnly) && Has(X509ChainStatusFlags.NotValidForUsage), "explicit EKU exception retains status");

        policy = chain.ChainPolicy = Offline(root);
        policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        Check(chain.Build(clientOnly) && chain.ChainStatus.Length == 0, "client application policy");
        Check(!chain.Build(leaf) && Has(X509ChainStatusFlags.NotValidForUsage), "server-only rejected");
        policy = chain.ChainPolicy = Offline(root);
        policy.VerificationFlags = X509VerificationFlags.IgnoreNotTimeValid;
        Check(chain.Build(expired) && Has(X509ChainStatusFlags.NotTimeValid), "explicit time exception retains status");
        policy.VerificationFlags = X509VerificationFlags.NoFlag;
        Check(!chain.Build(expired) && Has(X509ChainStatusFlags.NotTimeValid), "time validation restored");

        policy.RevocationFlag = X509RevocationFlag.EndCertificateOnly;
        policy.RevocationMode = X509RevocationMode.Offline;
        Check(!chain.Build(leaf) && Has(X509ChainStatusFlags.RevocationStatusUnknown), "no cached revocation proof");
        Console.WriteLine($"PASS SystemChain {_checks}");
    }
}
