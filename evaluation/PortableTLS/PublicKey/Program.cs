using System.Security.Cryptography;

static void Check(bool ok, string what)
{
    if (!ok) throw new Exception("FAILED: " + what);
    Console.WriteLine("PASS: " + what);
}
static void CryptoFailure(Action action, string what)
{
    try { action(); }
    catch (CryptographicException) { Console.WriteLine("PASS: " + what); return; }
    throw new Exception("FAILED (expected CryptographicException): " + what);
}
static byte[] Data() => "WindAOT public-key ABI regression"u8.ToArray();
static void RsaChecks()
{
    using var rsa = RSA.Create(2048);
    var message = Data();
    Check(rsa.KeySize == 2048, "RSA key size");
    byte[] spki = rsa.ExportSubjectPublicKeyInfo();
    byte[] p8 = rsa.ExportPkcs8PrivateKey();
    using var pub = RSA.Create();
    using var priv = RSA.Create();
    pub.ImportSubjectPublicKeyInfo(spki, out int n1);
    priv.ImportPkcs8PrivateKey(p8, out int n2);
    Check(n1 == spki.Length && n2 == p8.Length, "RSA exact SPKI and PKCS8 lengths");
    Check(spki.AsSpan().SequenceEqual(priv.ExportSubjectPublicKeyInfo()), "RSA SPKI roundtrip");
    Check(pub.KeySize == 2048 && priv.KeySize == 2048, "RSA imported size");
    Check(pub.ExportParameters(false).Modulus!.Length == 256, "RSA public parameters");
    Check(priv.ExportParameters(true).D!.Length == 256, "RSA private parameters");
    var wrong = (byte[])message.Clone(); wrong[0] ^= 1;
    foreach (var hash in new[] { HashAlgorithmName.SHA256, HashAlgorithmName.SHA384, HashAlgorithmName.SHA512 })
    foreach (var padding in new[] { RSASignaturePadding.Pkcs1, RSASignaturePadding.Pss })
    {
        var sig = priv.SignData(message, hash, padding);
        Check(sig.Length == 256 && pub.VerifyData(message, sig, hash, padding), "RSA " + hash.Name + " " + padding.Mode + " sign/verify");
        Check(!pub.VerifyData(wrong, sig, hash, padding), "RSA tampered message");
        sig[10] ^= 1;
        Check(!pub.VerifyData(message, sig, hash, padding), "RSA tampered signature");
        Check(!pub.VerifyData(message, sig.AsSpan(0, sig.Length - 1), hash, padding), "RSA truncated signature");
    }
    foreach (var padding in new[] { RSAEncryptionPadding.Pkcs1, RSAEncryptionPadding.OaepSHA1, RSAEncryptionPadding.OaepSHA256, RSAEncryptionPadding.OaepSHA384, RSAEncryptionPadding.OaepSHA512 })
    {
        var cipher = pub.Encrypt(message, padding);
        Check(cipher.Length == 256 && message.AsSpan().SequenceEqual(priv.Decrypt(cipher, padding)), "RSA " + padding + " encrypt/decrypt");
    }
    var oaep = pub.Encrypt(message, RSAEncryptionPadding.OaepSHA256);
    CryptoFailure(() => priv.Decrypt(oaep, RSAEncryptionPadding.OaepSHA512), "RSA wrong OAEP digest rejected");
    CryptoFailure(() => pub.SignData(message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), "RSA public-only signing rejected");
    CryptoFailure(() => pub.ExportPkcs8PrivateKey(), "RSA public-only private export rejected");
    CryptoFailure(() => pub.ImportSubjectPublicKeyInfo(new byte[] {0x30, 0}, out _), "RSA malformed SPKI rejected");
    CryptoFailure(() => priv.ImportPkcs8PrivateKey(new byte[] {0x30, 0}, out _), "RSA malformed PKCS8 rejected");
}
static void MakeFixture(string root)
{
    using var rsa = RSA.Create(2048); var msg = Data();
    File.WriteAllBytes(Path.Combine(root,"key.pub"), rsa.ExportSubjectPublicKeyInfo());
    File.WriteAllBytes(Path.Combine(root,"key.p8"), rsa.ExportPkcs8PrivateKey());
    File.WriteAllBytes(Path.Combine(root,"sig.pkcs1"), rsa.SignData(msg,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
    File.WriteAllBytes(Path.Combine(root,"sig.pss"), rsa.SignData(msg,HashAlgorithmName.SHA256,RSASignaturePadding.Pss));
    File.WriteAllBytes(Path.Combine(root,"cipher.oaep"), rsa.Encrypt(msg,RSAEncryptionPadding.OaepSHA256));
    Console.WriteLine("PASS: RSA cross-provider fixture written");
}
static void ConsumeFixture(string root)
{
    using var pub = RSA.Create(); using var priv = RSA.Create(); var msg = Data();
    pub.ImportSubjectPublicKeyInfo(File.ReadAllBytes(Path.Combine(root,"key.pub")), out _);
    priv.ImportPkcs8PrivateKey(File.ReadAllBytes(Path.Combine(root,"key.p8")), out _);
    Check(pub.VerifyData(msg, File.ReadAllBytes(Path.Combine(root,"sig.pkcs1")),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1), "cross-provider PKCS1 signature");
    Check(pub.VerifyData(msg, File.ReadAllBytes(Path.Combine(root,"sig.pss")),HashAlgorithmName.SHA256,RSASignaturePadding.Pss), "cross-provider PSS signature");
    Check(msg.AsSpan().SequenceEqual(priv.Decrypt(File.ReadAllBytes(Path.Combine(root,"cipher.oaep")),RSAEncryptionPadding.OaepSHA256)), "cross-provider OAEP ciphertext");
}
try
{
    if (args.Length == 0) RsaChecks();
    else if (args[0] == "make") MakeFixture(args[1]);
    else if (args[0] == "consume") ConsumeFixture(args[1]);
    else return 2;
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex); return 1;
}
