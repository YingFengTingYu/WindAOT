using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static partial class Program
{
    private static void Run(string[] args)
    {
        if (args.Length != 2 || args[1] is not ("system" or "mbedtls"))
            throw new ArgumentException("Expected a fixture directory and system or mbedtls.");
        directory = args[0];
        using var root = Load("root");
        using var issuer = Load("issuer");
        using var leaf = Load("rsa");
        using var ec = Load("ec");
        using var other = Load("other");
        using var expired = Load("expired");
        using var clientOnly = Load("client-only");
        using var chain = new X509Chain();

        void Valid(X509Certificate2 cert, string label)
        {
            Check(chain.Build(cert) && chain.ChainStatus.Length == 0 && chain.ChainElements.Count == 3 &&
                chain.ChainElements[0].Certificate.RawData.AsSpan().SequenceEqual(cert.RawData) &&
                chain.ChainElements[1].Certificate.RawData.AsSpan().SequenceEqual(issuer.RawData) &&
                chain.ChainElements[2].Certificate.RawData.AsSpan().SequenceEqual(root.RawData), label);
        }
        void Reject(X509Certificate2 cert, X509ChainStatusFlags expected, string label)
        {
            bool valid = chain.Build(cert);
            X509ChainStatusFlags flags = 0;
            foreach (var status in chain.ChainStatus) flags |= status.Status;
            Check(!valid && (flags & expected) != 0, label + " " + flags);
        }

        chain.ChainPolicy = Offline(root);
        chain.ChainPolicy.ExtraStore.Add(issuer);
        Valid(leaf, "RSA certificate path");
        Valid(ec, "EC certificate path");
        chain.ChainPolicy = Offline(other);
        chain.ChainPolicy.ExtraStore.Add(issuer);
        chain.ChainPolicy.ExtraStore.Add(root);
        Reject(leaf, X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain, "untrusted root");

        chain.ChainPolicy = Offline(root);
        // Android's PKIX CertPathBuilder may only report a failed path for expiry.
        var expiryError = X509ChainStatusFlags.NotTimeValid;
        if (OperatingSystem.IsAndroid() && args[1] == "system") expiryError |= X509ChainStatusFlags.PartialChain;
        Reject(expired, expiryError, "expired certificate");
        chain.ChainPolicy.VerificationTime = expired.NotAfter.ToUniversalTime().AddDays(-1);
        Check(chain.Build(expired) && chain.ChainStatus.Length == 0, "historical verification time");

        chain.ChainPolicy = Offline(root);
        chain.ChainPolicy.ExtraStore.Add(issuer);
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1", null));
        if (args[1] == "system")
        {
            Valid(leaf, "server EKU");
            Reject(clientOnly, X509ChainStatusFlags.NotValidForUsage, "client-only EKU");
        }
        else
        {
            try
            {
                chain.Build(leaf);
                throw new InvalidOperationException("Unimplemented application policy silently accepted.");
            }
            catch (PlatformNotSupportedException) { Check(true, "unsupported EKU policy rejected"); }
        }

        chain.ChainPolicy = Offline(root);
        chain.ChainPolicy.ExtraStore.Add(issuer);
        Valid(leaf, "chain reuse");
    }
}
