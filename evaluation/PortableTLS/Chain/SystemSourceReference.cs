// Stock .NET, public fixtures only. Does not inspect user keys or modify stores.
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
static class SystemSourceReference
{
    static int Main(string[] args)
    {
        if(args.Length!=1)return 2;
        var expected = new Dictionary<StoreName,string[]> {
            [StoreName.Root]=new[]{"root","other"},
            [StoreName.CertificateAuthority]=new[]{"inter"}
        };
        foreach(var pair in expected)
        {
            using var store = new X509Store(pair.Key,StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly|OpenFlags.OpenExistingOnly);
            var names = new List<string>();
            var actual = store.Certificates;
            foreach(string n in pair.Value)
            {
                using var wanted=X509CertificateLoader.LoadCertificate(File.ReadAllBytes(Path.Combine(args[0],n+".der")));
                if(!actual.Cast<X509Certificate2>().Any(c=>c.RawData.AsSpan().SequenceEqual(wanted.RawData)))
                    throw new Exception("Missing expected fixture "+n);
                names.Add(n);
            }
            if(actual.Count!=pair.Value.Length)
                throw new Exception("Unexpected fixture count: "+pair.Key+" "+actual.Count);
            Console.WriteLine($"PASS CoreCLR {pair.Key}: {actual.Count} ({string.Join(",",names)})");
            foreach(var cert in actual)cert.Dispose();
        }
        return 0;
    }
}
