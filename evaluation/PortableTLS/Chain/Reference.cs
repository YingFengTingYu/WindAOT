// Independent stock .NET 11 CoreCLR reference. This is not a WindAOT
// implementation of X509Chain and must not be represented as one.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

static class Reference
{
    static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        byte[] Read(string n) => File.ReadAllBytes(Path.Combine(args[0], n + ".der"));
        byte[] root = Read("root"), other = Read("other"), inter = Read("inter"), leaf = Read("leaf"),
            wrongUsage = Read("wrong-usage"), expired = Read("expired"), nonCa = Read("non-ca"),
            nonCaLeaf = Read("non-ca-leaf");
        byte[] badSignature = (byte[])leaf.Clone();
        badSignature[^1] ^= 1;
        byte[] empty = Array.Empty<byte>(), malformed = {0x30,0x02,0,0};
        int count = 0;
        const string name = "portable.example.test";
        void Check(string label, byte[] l, byte[] i, byte[] r, string? host, bool expected)
        {
            bool accepted;
            try
            {
                using var cert = X509CertificateLoader.LoadCertificate(l);
                using var trust = r.Length == 0 ? null : X509CertificateLoader.LoadCertificate(r);
                using var parent = i.Length == 0 ? null : X509CertificateLoader.LoadCertificate(i);
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                chain.ChainPolicy.DisableCertificateDownloads = true;
                chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
                if (trust != null) chain.ChainPolicy.CustomTrustStore.Add(trust);
                if (parent != null) chain.ChainPolicy.ExtraStore.Add(parent);
                if (host != null) chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1"));
                accepted = chain.Build(cert) && (host == null || cert.MatchesHostname(host));
            }
            catch (CryptographicException) { accepted = false; }
            if (accepted != expected) throw new Exception("FAIL " + label);
            Console.WriteLine("PASS " + label);
            count++;
        }
        Check("valid three-certificate chain",leaf,inter,root,null,true);
        Check("valid DNS server identity",leaf,inter,root,name,true);
        Check("wrong trust root",leaf,inter,other,null,false);
        Check("missing intermediate",leaf,empty,root,null,false);
        Check("empty trust store",leaf,inter,empty,null,false);
        Check("leaf not CA trust anchor",leaf,inter,leaf,null,false);
        Check("non-CA intermediate",nonCaLeaf,nonCa,root,null,false);
        Check("expired certificate",expired,empty,root,null,false);
        Check("modified signature",badSignature,inter,root,null,false);
        Check("malformed DER",malformed,inter,root,null,false);
        Check("wrong DNS hostname",leaf,inter,root,"wrong.example.test",false);
        Check("wrong server EKU",wrongUsage,inter,root,name,false);
        Console.WriteLine(count);
        return 0;
    }
}
