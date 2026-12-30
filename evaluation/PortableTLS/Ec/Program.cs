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
    throw new Exception("FAILED expected CryptographicException: " + what);
}
static byte[] Data() => "WindAOT named curve ABI regression"u8.ToArray();
static void EcChecks()
{
    foreach (var curve in new[] { ECCurve.NamedCurves.nistP256, ECCurve.NamedCurves.nistP384, ECCurve.NamedCurves.nistP521 })
    {
        using var key = ECDsa.Create(curve);
        var msg = Data(); var wrong = (byte[])msg.Clone(); wrong[0] ^= 1;
        byte[] spki = key.ExportSubjectPublicKeyInfo(); byte[] p8 = key.ExportPkcs8PrivateKey();
        using var pub = ECDsa.Create(); using var priv = ECDsa.Create();
        pub.ImportSubjectPublicKeyInfo(spki, out int n1); priv.ImportPkcs8PrivateKey(p8, out int n2);
        Check(n1 == spki.Length && n2 == p8.Length, "EC exact DER lengths");
        Check(key.KeySize == pub.KeySize && pub.KeySize == priv.KeySize, "EC " + key.KeySize + " bits");
        Check(spki.AsSpan().SequenceEqual(priv.ExportSubjectPublicKeyInfo()), "EC SPKI roundtrip");
        ECParameters parameters = priv.ExportParameters(true);
        using var paramcopy = ECDsa.Create(parameters);
        Check(key.KeySize == paramcopy.KeySize && spki.AsSpan().SequenceEqual(paramcopy.ExportSubjectPublicKeyInfo()), "EC params roundtrip");
        var sig = priv.SignData(msg, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        Check(pub.VerifyData(msg, sig, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence), "ECDSA DER verify");
        Check(!pub.VerifyData(wrong,sig,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence), "ECDSA wrong message rejection");
        sig = paramcopy.SignData(msg,HashAlgorithmName.SHA384,DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Check(sig.Length == (key.KeySize+7)/8 * 2 && pub.VerifyData(msg,sig,HashAlgorithmName.SHA384,DSASignatureFormat.IeeeP1363FixedFieldConcatenation), "ECDSA P1363 verify");
        sig[5] ^= 1;
        Check(!pub.VerifyData(msg,sig,HashAlgorithmName.SHA384,DSASignatureFormat.IeeeP1363FixedFieldConcatenation), "ECDSA wrong signature rejection");
        CryptoFailure(() => pub.SignData(msg,HashAlgorithmName.SHA256), "ECDSA public-only signing rejected");
        CryptoFailure(() => pub.ExportPkcs8PrivateKey(), "ECDSA public-only private export rejected");
        using var a = ECDiffieHellman.Create(curve); using var b = ECDiffieHellman.Create(curve);
        using var apub = a.PublicKey; using var bpub = b.PublicKey;
        byte[] sa = a.DeriveRawSecretAgreement(bpub); byte[] sb = b.DeriveRawSecretAgreement(apub);
        Check(sa.Length == (a.KeySize+7)/8 && sa.AsSpan().SequenceEqual(sb), "ECDH raw shared secret");
        byte[] ka = a.DeriveKeyFromHash(bpub,HashAlgorithmName.SHA256); byte[] kb=b.DeriveKeyFromHash(apub,HashAlgorithmName.SHA256);
        Check(ka.AsSpan().SequenceEqual(kb), "ECDH hash KDF");
    }
}
static void MakeFixture(string root)
{
    using var ec=ECDsa.Create(ECCurve.NamedCurves.nistP256); var msg=Data();
    File.WriteAllBytes(Path.Combine(root,"ec.pub"),ec.ExportSubjectPublicKeyInfo());
    File.WriteAllBytes(Path.Combine(root,"ec.p8"),ec.ExportPkcs8PrivateKey());
    File.WriteAllBytes(Path.Combine(root,"ec.sig.der"),ec.SignData(msg,HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence));
    File.WriteAllBytes(Path.Combine(root,"ec.sig.raw"),ec.SignData(msg,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    Console.WriteLine("PASS: ECDSA fixture written");
}
static void ConsumeFixture(string root)
{
    using var pub=ECDsa.Create(); using var priv=ECDsa.Create(); var msg=Data();
    byte[] spki=File.ReadAllBytes(Path.Combine(root,"ec.pub")); pub.ImportSubjectPublicKeyInfo(spki,out _);
    priv.ImportPkcs8PrivateKey(File.ReadAllBytes(Path.Combine(root,"ec.p8")),out _);
    Check(spki.AsSpan().SequenceEqual(priv.ExportSubjectPublicKeyInfo()),"cross-provider EC key import");
    Check(pub.VerifyData(msg,File.ReadAllBytes(Path.Combine(root,"ec.sig.der")),HashAlgorithmName.SHA256,DSASignatureFormat.Rfc3279DerSequence),"cross-provider DER signature");
    Check(pub.VerifyData(msg,File.ReadAllBytes(Path.Combine(root,"ec.sig.raw")),HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation),"cross-provider P1363 signature");
}
try { if(args.Length==0) EcChecks(); else if(args[0]=="make") MakeFixture(args[1]); else if(args[0]=="consume") ConsumeFixture(args[1]); else return 2; return 0; }
catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
