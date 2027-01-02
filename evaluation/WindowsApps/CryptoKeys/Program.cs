using System;
using System.Security.Cryptography;
#if ADAPTER_TEST
using WindAOT.Security;
static RSA NewRsa() => AppKeys.CreateRSA();
static ECDsa NewEc() => AppKeys.CreateECDsa();
#else
static RSA NewRsa() => RSA.Create();
static ECDsa NewEc() => ECDsa.Create();
#endif

static void Check(bool ok, string name)
{
    if (!ok) throw new CryptographicException(name);
}

static void RoundTrip(AsymmetricAlgorithm source, AsymmetricAlgorithm copy, AsymmetricAlgorithm verifier)
{
    byte[] spki = source.ExportSubjectPublicKeyInfo();
    byte[] secret = source.ExportPkcs8PrivateKey();
    try
    {
        copy.ImportPkcs8PrivateKey(secret, out int consumed);
        Check(consumed == secret.Length && copy.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(spki),
              "PKCS#8 import");
    }
    finally { CryptographicOperations.ZeroMemory(secret); }
    verifier.ImportSubjectPublicKeyInfo(spki, out int n);
    Check(n == spki.Length && verifier.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(spki),
          "public key import");
    try
    {
        byte[] unexpected = verifier.ExportPkcs8PrivateKey();
        CryptographicOperations.ZeroMemory(unexpected);
    }
    catch (CryptographicException) { return; }
    throw new CryptographicException("A public key exported a private key");
}

byte[] data = "Windows app key probe"u8.ToArray();
using (var first = NewRsa())
using (var second = NewRsa())
using (var verifier = NewRsa())
{
    RoundTrip(first, second, verifier);
    Check(verifier.ExportParameters(false).Modulus!.Length == 256, "RSA modulus");
    foreach (var padding in new[] { RSASignaturePadding.Pkcs1, RSASignaturePadding.Pss })
    {
        byte[] sig = second.SignData(data, HashAlgorithmName.SHA256, padding);
        Check(verifier.VerifyData(data, sig, HashAlgorithmName.SHA256, padding), "RSA signature");
        sig[0] ^= 1;
        Check(!verifier.VerifyData(data, sig, HashAlgorithmName.SHA256, padding), "bad RSA signature");
    }
#if ADAPTER_TEST
    using var system = RSA.Create();
    using var systemPublic = RSA.Create();
    RoundTrip(first, system, systemPublic);
    RoundTrip(system, second, verifier);
    foreach (var padding in new[] { RSASignaturePadding.Pkcs1, RSASignaturePadding.Pss })
    {
        byte[] sig = system.SignData(data, HashAlgorithmName.SHA384, padding);
        Check(second.VerifyData(data, sig, HashAlgorithmName.SHA384, padding), "system RSA signature");
        sig = second.SignData(data, HashAlgorithmName.SHA512, padding);
        Check(systemPublic.VerifyData(data, sig, HashAlgorithmName.SHA512, padding), "app RSA signature");
    }
    RSAParameters invalid = first.ExportParameters(true);
    try
    {
        invalid.DP![0] ^= 1;
        bool rejected = false;
        try { second.ImportParameters(invalid); }
        catch (CryptographicException) { rejected = true; }
        Check(rejected && second.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(first.ExportSubjectPublicKeyInfo()),
              "invalid CRT parameters or replacement on failed import");
    }
    finally
    {
        foreach (var field in new[] { invalid.D, invalid.P, invalid.Q, invalid.DP, invalid.DQ, invalid.InverseQ })
            CryptographicOperations.ZeroMemory(field);
    }
#endif
}
Console.WriteLine("RSA PKCS#8, SPKI, PKCS#1 and PSS passed");

using (var first = NewEc())
using (var second = NewEc())
using (var verifier = NewEc())
{
#if !ADAPTER_TEST
    // The desktop system provider can choose a different default curve.
    first.GenerateKey(ECCurve.NamedCurves.nistP256);
#endif
    RoundTrip(first, second, verifier);
    Check(verifier.ExportParameters(false).Q.X!.Length == 32, "P-256 point");
    byte[] secret = first.ExportECPrivateKey();
    try
    {
        second.ImportECPrivateKey(secret, out int consumed);
        Check(consumed == secret.Length, "SEC1 private key length");
    }
    finally { CryptographicOperations.ZeroMemory(secret); }
    byte[] sig = second.SignData(data, HashAlgorithmName.SHA256);
    Check(sig.Length == 64 && verifier.VerifyData(data, sig, HashAlgorithmName.SHA256), "ECDSA signature");
    sig[0] ^= 1;
    Check(!verifier.VerifyData(data, sig, HashAlgorithmName.SHA256), "bad ECDSA signature");
#if ADAPTER_TEST
    using var system = ECDsa.Create();
    using var systemPublic = ECDsa.Create();
    RoundTrip(first, system, systemPublic);
    RoundTrip(system, second, verifier);
    sig = system.SignData(data, HashAlgorithmName.SHA384);
    Check(second.VerifyData(data, sig, HashAlgorithmName.SHA384), "system ECDSA signature");
    sig = second.SignData(data, HashAlgorithmName.SHA512);
    Check(systemPublic.VerifyData(data, sig, HashAlgorithmName.SHA512), "app ECDSA signature");
    using var named = AppKeys.CreateECDsa(ECCurve.NamedCurves.nistP256);
    using var imported = AppKeys.CreateECDsa(named.ExportParameters(false));
    Check(imported.VerifyData(data, named.SignData(data, HashAlgorithmName.SHA256), HashAlgorithmName.SHA256),
          "ECDsa.Create overloads");
    ECParameters invalid = second.ExportParameters(true);
    try
    {
        invalid.Q = named.ExportParameters(false).Q;
        bool rejected = false;
        try { second.ImportParameters(invalid); }
        catch (CryptographicException) { rejected = true; }
        Check(rejected && second.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(first.ExportSubjectPublicKeyInfo()),
              "inconsistent EC private key or replacement on failed import");
    }
    finally { CryptographicOperations.ZeroMemory(invalid.D); }
    bool unsupported = false;
    try { using var unexpected = AppKeys.CreateECDsa(ECCurve.NamedCurves.nistP384); }
    catch (PlatformNotSupportedException) { unsupported = true; }
    Check(unsupported, "unsupported curve");
#endif
}
Console.WriteLine("ECDSA P-256 PKCS#8, SEC1, SPKI and signatures passed");

using (var disposed = NewRsa())
{
    disposed.ExportSubjectPublicKeyInfo();
    disposed.Dispose();
    bool rejected = false;
    try { disposed.ExportSubjectPublicKeyInfo(); }
    catch (ObjectDisposedException) { rejected = true; }
    Check(rejected, "use after disposal");
}
Console.WriteLine("Key disposal passed");
// Some app-family CRTs omit console output even under the PC test host.
// Use a distinct normal exit code only after all assertions have passed.
return args.Length == 1 && args[0] == "proof" ? 73 : 0;
