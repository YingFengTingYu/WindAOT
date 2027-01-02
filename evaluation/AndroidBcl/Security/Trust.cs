using System.Security.Cryptography.X509Certificates;

internal static partial class Program
{
    private static X509ChainPolicy Offline(X509Certificate2 root)
    {
        var policy = new X509ChainPolicy
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            DisableCertificateDownloads = true,
            RevocationMode = X509RevocationMode.NoCheck
        };
        policy.CustomTrustStore.Add(root);
        return policy;
    }
}
