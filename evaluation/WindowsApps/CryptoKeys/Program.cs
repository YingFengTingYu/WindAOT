using System;
using System.Security.Cryptography;
#if ADAPTER_TEST
using WindAOT.Security;
static RSA NewRsa() => AppKeys.CreateRSA();
static ECDsa NewEc() => AppKeys.CreateECDsa();
static ECDsa FromCurve(ECCurve curve) => AppKeys.CreateECDsa(curve);
static ECDsa FromParameters(ECParameters parameters) => AppKeys.CreateECDsa(parameters);
#else
static RSA NewRsa() => RSA.Create();
static ECDsa NewEc() => ECDsa.Create();
static ECDsa FromCurve(ECCurve curve) => ECDsa.Create(curve);
static ECDsa FromParameters(ECParameters parameters) => ECDsa.Create(parameters);
#endif

static void Check(bool ok, string name)
{
    if (!ok) throw new CryptographicException(name);
}

static void RejectInvalidEc(ECDsa active)
{
    static void Reject(Action operation, string name)
    {
        try { operation(); }
        catch (CryptographicException) { return; }
        throw new CryptographicException("Accepted invalid " + name);
    }

    byte[] before = active.ExportSubjectPublicKeyInfo();
    ECParameters mixed = active.ExportParameters(false);
    mixed.Curve.A = new byte[] { 1 }; // A named curve cannot carry explicit fields.
    Reject(() => { using var key = FromCurve(mixed.Curve); }, "ECDsa.Create(curve)");
    Reject(() => { using var key = FromParameters(mixed); }, "ECDsa.Create(parameters)");
    Reject(() => active.GenerateKey(mixed.Curve), "GenerateKey curve");
    Reject(() => active.ImportParameters(mixed), "ImportParameters curve");
    ECParameters incomplete = active.ExportParameters(false);
    incomplete.Q.Y = null;
    Reject(() => active.ImportParameters(incomplete), "incomplete public point");
    Check(active.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(before), "failed EC replacement changed key");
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

static void Encryption(RSA sender, RSA receiver, RSAEncryptionPadding padding, int maximum)
{
    int size = sender.KeySize / 8;
    byte[] message = new byte[maximum];
    message[0] = 17;
    message[^1] = 99;
    byte[] cipher = sender.Encrypt(message, padding);
    Check(cipher.Length == size && receiver.Decrypt(cipher, padding).AsSpan().SequenceEqual(message),
          "RSA maximum plaintext");
    Check(!sender.TryEncrypt(message, new byte[size - 1], padding, out int n) && n == 0,
          "RSA short ciphertext buffer");
    Check(!receiver.TryDecrypt(cipher, new byte[maximum - 1], padding, out n) && n == 0,
          "RSA short plaintext buffer");
    Check(receiver.TryDecrypt(cipher, cipher, padding, out n) && n == maximum &&
          cipher.AsSpan(0, n).SequenceEqual(message), "RSA in-place decrypt");
    Check(sender.TryEncrypt(Array.Empty<byte>(), cipher, padding, out n) && n == size &&
          receiver.Decrypt(cipher, padding).Length == 0, "RSA empty message");
    bool rejected = false;
    try { sender.Encrypt(new byte[maximum + 1], padding); }
    catch (CryptographicException) { rejected = true; }
    Check(rejected, "RSA oversized message");
}

byte[] data = "Windows app key probe"u8.ToArray();
using (var first = NewRsa())
using (var second = NewRsa())
using (var verifier = NewRsa())
{
    RoundTrip(first, second, verifier);
    Check(verifier.ExportParameters(false).Modulus!.Length == 256, "RSA modulus");
    Encryption(verifier, second, RSAEncryptionPadding.OaepSHA256, 190);
    Encryption(verifier, second, RSAEncryptionPadding.Pkcs1, 245);
    byte[] encrypted = verifier.Encrypt(data, RSAEncryptionPadding.OaepSHA256);
    bool wrongPadding = false;
    try { second.Decrypt(encrypted, RSAEncryptionPadding.OaepSHA384); }
    catch (CryptographicException) { wrongPadding = true; }
    Check(wrongPadding, "RSA mismatched OAEP hashes");
    bool publicDecrypt = false;
    try { verifier.Decrypt(encrypted, RSAEncryptionPadding.OaepSHA256); }
    catch (CryptographicException) { publicDecrypt = true; }
    Check(publicDecrypt, "RSA public-only decrypt");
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
    foreach (var item in new[] {
        (RSAEncryptionPadding.Pkcs1, 245), (RSAEncryptionPadding.OaepSHA1, 214),
        (RSAEncryptionPadding.OaepSHA256, 190), (RSAEncryptionPadding.OaepSHA384, 158),
        (RSAEncryptionPadding.OaepSHA512, 126) })
    {
        Encryption(systemPublic, second, item.Item1, item.Item2);
        Encryption(verifier, system, item.Item1, item.Item2);
    }
    foreach (var item in new[] { encrypted, encrypted[1..] })
    {
        byte[] output = new byte[256];
        Array.Fill(output, (byte)1);
        int written = -1;
        bool rejected = false;
        try { second.TryDecrypt(item, output, RSAEncryptionPadding.OaepSHA384, out written); }
        catch (CryptographicException) { rejected = true; }
        Check(rejected && written == 0 && output.AsSpan().SequenceEqual(new byte[256]), "RSA failure output");
    }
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
Console.WriteLine("RSA PKCS#8, SPKI, PKCS#1, OAEP and PSS passed");

foreach (int bits in new[] { 256, 384, 521 })
{
    using var first = NewEc();
    using var second = NewEc();
    using var verifier = NewEc();
    int width = (bits + 7) / 8;
    ECCurve curve = bits switch
    {
        256 => ECCurve.NamedCurves.nistP256, 384 => ECCurve.NamedCurves.nistP384, _ => ECCurve.NamedCurves.nistP521
    };
#if ADAPTER_TEST
    if (bits != 256) first.GenerateKey(curve);
#else
    // The desktop system provider can choose a different default curve.
    first.GenerateKey(curve);
#endif
    RoundTrip(first, second, verifier);
    Check(verifier.KeySize == bits && verifier.ExportParameters(false).Q.X!.Length == width, "EC point");
    byte[] secret = first.ExportECPrivateKey();
    try
    {
        second.ImportECPrivateKey(secret, out int consumed);
        Check(consumed == secret.Length, "SEC1 private key length");
    }
    finally { CryptographicOperations.ZeroMemory(secret); }
    RejectInvalidEc(second);
    // The original private key must still sign for the previously exported public key.
    byte[] sig = second.SignData(data, HashAlgorithmName.SHA256);
    Check(sig.Length == 2 * width && verifier.VerifyData(data, sig, HashAlgorithmName.SHA256), "ECDSA signature");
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
    using var named = AppKeys.CreateECDsa(curve);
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
#endif
}
#if ADAPTER_TEST
bool unsupported = false;
try { using var unexpected = AppKeys.CreateECDsa(ECCurve.CreateFromValue("1.3.132.0.10")); }
catch (PlatformNotSupportedException) { unsupported = true; }
Check(unsupported, "unsupported curve");
#endif
Console.WriteLine("ECDSA P-256, P-384 and P-521 PKCS#8, SEC1, SPKI and signatures passed");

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
