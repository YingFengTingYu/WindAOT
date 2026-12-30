using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
class Program {
    static int n;
    static void Check(bool b,string s) { if(!b)throw new Exception(s);Console.WriteLine("PASS "+s);n++; }
    static void Main(string[] args) {
        string file=args[0]; var der=File.ReadAllBytes(file);
        using var cert=X509CertificateLoader.LoadCertificate(der);
        Check(cert.RawData.SequenceEqual(der),"DER roundtrip");
        Check(cert.Version==3,"version");
        Check(cert.GetCertHash().SequenceEqual(SHA1.HashData(der)),"SHA1 thumbprint");
        Check(cert.SerialNumber=="12345678","serial number");
        Check(cert.Subject.Contains("CN=WindAOT Portable Test"),"subject");
        Check(cert.IssuerName.RawData.SequenceEqual(cert.SubjectName.RawData),"issuer DER");
        Check(cert.NotBefore<cert.NotAfter,"validity dates");
        Check(!cert.HasPrivateKey,"no private key");
        Check(cert.Extensions.Count>=2,"extensions parsed");
        Check(cert.Extensions.Cast<X509Extension>().Any(x=>x.Oid!.Value=="2.5.29.19"&&x.Critical),"basic constraints");
        Check(cert.SignatureAlgorithm.Value=="1.2.840.113549.1.1.11","signature algorithm");
        Check(cert.GetKeyAlgorithm()=="1.2.840.113549.1.1.1","RSA key algorithm");
        Check(cert.GetKeyAlgorithmParameters().SequenceEqual(new byte[]{5,0}),"RSA parameters");
        using RSA key=cert.GetRSAPublicKey()!;
        Check(key.KeySize==2048,"RSA key size");
        Check(key.VerifyData(File.ReadAllBytes(args[1]),File.ReadAllBytes(args[2]),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1),"certificate public key verification");
        using var duplicate=new X509Certificate2(cert);
        cert.Dispose();
        Check(duplicate.RawData.SequenceEqual(der),"certificate duplicate independent lifetime");
        using var pem=X509Certificate2.CreateFromPem(File.ReadAllText(args[3]));
        Check(pem.RawData.SequenceEqual(der),"PEM loader");
        Console.WriteLine(n);
    }
}
