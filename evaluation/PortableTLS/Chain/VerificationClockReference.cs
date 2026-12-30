// Stock .NET 11 reference, independent of WindAOT and Mbed TLS.
// Only caller-provided local fixture trust and explicit verification times.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Security.Cryptography.X509Certificates;

static class VerificationClockReference
{
    static int count;
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception("FAIL " + label);
        Console.WriteLine("PASS " + label);
        ++count;
    }
    static (bool Accepted, X509ChainStatusFlags Status, int Elements) Verify(
        byte[] leaf, byte[] root, byte[]? intermediate, long time)
    {
        using var cert = X509CertificateLoader.LoadCertificate(leaf);
        using var anchor = X509CertificateLoader.LoadCertificate(root);
        using var parent = intermediate is null ? null : X509CertificateLoader.LoadCertificate(intermediate);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(anchor);
        if (parent != null) chain.ChainPolicy.ExtraStore.Add(parent);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;
        chain.ChainPolicy.VerificationTime = DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime;
        bool accepted = chain.Build(cert);
        var status = X509ChainStatusFlags.NoError;
        foreach(var s in chain.ChainStatus) status |= s.Status;
        return (accepted,status,chain.ChainElements.Count);
    }
    static int Main(string[] args)
    {
        if (args.Length != 2) return 2;
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(args[0], name + ".der"));
        var root = Read("root");
        var leaf = Read("leaf");
        var inter = Read("inter");
        foreach (string line in File.ReadLines(args[1]).Where(l => l.StartsWith("CASE ",StringComparison.Ordinal)))
        {
            var parts = line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            string label = parts[1];
            long instant = long.Parse(parts[2]);
            bool expected = parts[3]=="1";
            var result=Verify(root,root,null,instant);
            Check(result.Accepted==expected && result.Elements>=1 &&
                (expected ? result.Status==X509ChainStatusFlags.NoError : (result.Status&X509ChainStatusFlags.NotTimeValid)!=0),
                "CoreCLR boundary "+label);
            Console.WriteLine($"CORECLR {label} {instant} {(result.Accepted?1:0)} {result.Status} {result.Elements}");
        }
        using var leafCert=X509CertificateLoader.LoadCertificate(leaf);
        long leaf_from=new DateTimeOffset(leafCert.NotBefore).ToUnixTimeSeconds();
        var a=Task.Run(()=>Verify(leaf,root,inter,leaf_from));
        var b=Task.Run(()=>Verify(leaf,root,inter,leaf_from-60));
        Task.WaitAll(a,b);
        Check(a.Result.Accepted&&a.Result.Elements==3&&!b.Result.Accepted&&
            (b.Result.Status&X509ChainStatusFlags.NotTimeValid)!=0,"CoreCLR parallel distinct explicit caller times");
        byte[] tampered=(byte[])root.Clone();
        tampered[^1]^=1;
        var bad=Verify(leaf,tampered,inter,leaf_from);
        Console.WriteLine($"CORECLR tampered-root {(bad.Accepted?1:0)} {bad.Status} {bad.Elements}");
        // Record observed platform policy; provider remains fail-closed without changing it.
        if (bad.Accepted) Console.WriteLine("DIFFERENCE explicit trust anchor self-signature not rejected by stock default policy");
        bool invalidMax=false,invalidMin=false;
        try { _=DateTimeOffset.FromUnixTimeSeconds(long.MaxValue); } catch(ArgumentOutOfRangeException) { invalidMax=true; }
        try { _=DateTimeOffset.FromUnixTimeSeconds(long.MinValue); } catch(ArgumentOutOfRangeException) { invalidMin=true; }
        Check(invalidMax&&invalidMin,"CoreCLR out-of-range Unix instant rejected");
        Console.WriteLine("CoreCLR clock: "+count+" checks");
        return 0;
    }
}
