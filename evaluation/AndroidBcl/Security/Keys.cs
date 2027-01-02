using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static partial class Program
{
    private static void Run(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Expected a fixture directory.");
        directory = args[0];
        byte[] data = "Android BCL probe"u8.ToArray();
        byte[] changed = "Different content"u8.ToArray();
        using var rsa = RSA.Create();
        Import(rsa, "rsa");
        using var rsaPublic = Load("rsa-direct");
        using var rsaCert = rsaPublic.CopyWithPrivateKey(rsa);
        Check(!rsaPublic.HasPrivateKey && rsaCert.HasPrivateKey, "RSA certificate association");
        using var signer = rsaCert.GetRSAPrivateKey()!;
        using var verifier = rsaPublic.GetRSAPublicKey()!;
        byte[] signature = signer.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        Check(verifier.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) &&
            !verifier.VerifyData(changed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), "RSA signature");

        using var ec = ECDsa.Create();
        Import(ec, "ec");
        using var ecPublic = Load("ec-direct");
        using var ecCert = ecPublic.CopyWithPrivateKey(ec);
        Check(!ecPublic.HasPrivateKey && ecCert.HasPrivateKey, "EC certificate association");
        using var ecSigner = ecCert.GetECDsaPrivateKey()!;
        using var ecVerifier = ecPublic.GetECDsaPublicKey()!;
        byte[] ecSignature = ecSigner.SignData(data, HashAlgorithmName.SHA256);
        Check(ecVerifier.VerifyData(data, ecSignature, HashAlgorithmName.SHA256) &&
            !ecVerifier.VerifyData(changed, ecSignature, HashAlgorithmName.SHA256), "ECDSA signature");
    }
}
