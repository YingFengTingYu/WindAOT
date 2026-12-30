using System.Security.Cryptography;
using System.Text;

static byte[] Hex(string input) => Convert.FromHexString(input);
static void Equal(ReadOnlySpan<byte> expected, ReadOnlySpan<byte> actual, string what)
{
    if (!expected.SequenceEqual(actual)) throw new Exception(what + " mismatch: " + Convert.ToHexString(actual));
}
static void Check(bool condition, string what) { if (!condition) throw new Exception(what); }
static void Reject(Action action, string what) {
    try { action(); }
    catch (CryptographicException) { return; }
    throw new Exception(what + " accepted");
}

if (args.Length == 0) { Console.WriteLine("ordinary startup"); return; }
try {
    string mode = args[0];
    if (mode == "classic") {
        // NIST SP 800-38A examples, AES-128.
        byte[] key = Hex("2B7E151628AED2A6ABF7158809CF4F3C");
        byte[] iv = Hex("000102030405060708090A0B0C0D0E0F");
        byte[] plain = Hex("6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E51");
        using Aes a = Aes.Create(); a.Key = key; a.IV = iv;
        Equal(Hex("3AD77BB40D7A3660A89ECAF32466EF97F5D3D58503B9699DE785895A96FDBAAF"), a.EncryptEcb(plain, PaddingMode.None), "ECB");
        Equal(Hex("7649ABAC8119B246CEE98E9B12E9197D5086CB9B507219EE95DB113A917678B2"), a.EncryptCbc(plain, iv, PaddingMode.None), "CBC");
        Equal(Hex("3B3FD92EB72DAD20333449F8E83CFB4AC8A64537A0B3A93FCDE3CDAD9F1CE58B"), a.EncryptCfb(plain, iv, PaddingMode.None, 128), "CFB128");
        Equal(Hex("3B79424C9C0DD436BACE9E0ED4586A4F32B9DED50AE3BA69D472E88267FB5052"), a.EncryptCfb(plain, iv, PaddingMode.None, 8), "CFB8");
        foreach (int k in new[] { 16,24,32 }) {
            byte[] key2 = Enumerable.Range(1,k).Select(x => (byte)x).ToArray();
            a.Key = key2;
            var p = Encoding.UTF8.GetBytes("cross-runtime AES test 17");
            foreach (int feedback in new[] { 8, 128 }) {
                var c = a.EncryptCfb(p, iv, PaddingMode.PKCS7, feedback);
                Equal(p, a.DecryptCfb(c, iv, PaddingMode.PKCS7, feedback), "CFB roundtrip");
                Console.WriteLine("CFB " + k + " " + feedback + " " + Convert.ToHexString(c));
            }
            var cbc = a.EncryptCbc(p, iv, PaddingMode.PKCS7);
            Equal(p, a.DecryptCbc(cbc, iv, PaddingMode.PKCS7), "CBC roundtrip");
            Console.WriteLine("CBC " + k + " " + Convert.ToHexString(cbc));
            var ecb = a.EncryptEcb(p, PaddingMode.PKCS7);
            Equal(p, a.DecryptEcb(ecb, PaddingMode.PKCS7), "ECB roundtrip");
            Console.WriteLine("ECB " + k + " " + Convert.ToHexString(ecb));
            a.Mode = CipherMode.CBC; a.Padding = PaddingMode.PKCS7;
            using ICryptoTransform enc = a.CreateEncryptor();
            byte[] part1 = new byte[16]; Check(enc.TransformBlock(p,0,16,part1,0)==16,"TransformBlock size");
            byte[] part2 = enc.TransformFinalBlock(p,16,p.Length-16);
            Equal(cbc, part1.Concat(part2).ToArray(), "streaming CBC");
            Equal(cbc, enc.TransformFinalBlock(p,0,p.Length), "CBC transform reuse");
        }
    } else if (mode == "gcm") {
        Check(AesGcm.IsSupported,"GCM IsSupported");
        using var aes = new AesGcm(new byte[16],16);
        byte[] nonce = new byte[12]; byte[] plain = new byte[16]; byte[] cipher = new byte[16]; byte[] tag = new byte[16]; byte[] output = new byte[16];
        aes.Encrypt(nonce, plain, cipher, tag);
        Equal(Hex("0388DACE60B6A392F328C2B971B2FE78"), cipher, "NIST GCM");
        Equal(Hex("AB6E47D42CEC13BDF53A67B21257BDDF"), tag, "NIST GCM tag");
        aes.Decrypt(nonce,cipher,tag,output); Equal(plain,output,"GCM decrypt");
        tag[0]^=1; Array.Fill(output,(byte)1);
        Reject(()=>aes.Decrypt(nonce,cipher,tag,output),"GCM tampered tag"); Equal(new byte[16], output,"GCM cleared plaintext");
        foreach (int k in new[] {16,24,32}) {
            using var a = new AesGcm(Enumerable.Range(1,k).Select(x => (byte)x).ToArray(),12);
            foreach(int length in new[] {0,1,15,16,17,33}) {
                var p = Enumerable.Range(0,length).Select(x=>(byte)x).ToArray(); var c = new byte[length]; var t = new byte[12]; var ad = new byte[]{1,2,3};
                var n = new byte[12]; n[0]=(byte)length;
                a.Encrypt(n,p,c,t,ad); var o = new byte[length]; a.Decrypt(n,c,t,o,ad); Equal(p,o,"GCM varying lengths");
                Console.WriteLine("GCM "+k+" "+length+" "+Convert.ToHexString(c)+" "+Convert.ToHexString(t));
            }
        }
    } else if (mode == "ccm") {
        Check(AesCcm.IsSupported,"CCM IsSupported");
        foreach (int k in new[] {16,24,32}) {
            using var a = new AesCcm(Enumerable.Range(1,k).Select(x => (byte)x).ToArray());
            foreach(int length in new[] {1,15,16,17,33}) {
                var p = Enumerable.Range(0,length).Select(x=>(byte)x).ToArray(); var c = new byte[length]; var t = new byte[8];
                var n = new byte[11]; n[0]=(byte)length;
                foreach(var ad in new byte[][] {[], [1,2,3]}) {
                    n[1]=(byte)ad.Length; a.Encrypt(n,p,c,t,ad); var o = new byte[length]; a.Decrypt(n,c,t,o,ad); Equal(p,o,"CCM varying lengths");
                    Console.WriteLine("CCM "+k+" "+length+" "+ad.Length+" "+Convert.ToHexString(c)+" "+Convert.ToHexString(t));
                    t[0]^=1; Array.Fill(o,(byte)1); Reject(()=>a.Decrypt(n,c,t,o,ad),"CCM tampered tag"); Equal(new byte[length],o,"CCM cleared plaintext");
                }
            }
        }
    } else if (mode == "ccm-guard") {
        // Portable-specific regression: .NET's OpenSSL span marshalling may
        // generate identical NULL/NULL,length=0 calls for an announcement and
        // an actual empty payload. Never accept an unauthenticated decrypt.
        using var a = new AesCcm(new byte[16]);
        byte[] n = new byte[12], tag = new byte[8];
        foreach (var ad in new byte[][] {[],[1,2,3]}) {
            a.Encrypt(n, ReadOnlySpan<byte>.Empty, Span<byte>.Empty, tag, ad);
            tag[0]^=1;
            Reject(()=>a.Decrypt(n,ReadOnlySpan<byte>.Empty,tag,Span<byte>.Empty,ad),
                "CCM default empty span tampered tag");
        }
    } else if (mode == "chacha") {
        Check(ChaCha20Poly1305.IsSupported,"ChaCha20Poly1305 IsSupported");
        using var a = new ChaCha20Poly1305(Enumerable.Range(1,32).Select(x=>(byte)x).ToArray());
        foreach(int length in new[] {0,1,15,16,17,33}) {
            var p = Enumerable.Range(0,length).Select(x=>(byte)x).ToArray(); var c = new byte[length]; var t = new byte[16];
            var n = new byte[12]; n[0]=(byte)length;
            var ad = new byte[]{1,2,3}; a.Encrypt(n,p,c,t,ad); var o = new byte[length]; a.Decrypt(n,c,t,o,ad); Equal(p,o,"ChaCha varying lengths");
            Console.WriteLine("ChaCha "+length+" "+Convert.ToHexString(c)+" "+Convert.ToHexString(t));
            t[0]^=1; Array.Fill(o,(byte)1); Reject(()=>a.Decrypt(n,c,t,o,ad),"ChaCha tampered tag"); Equal(new byte[length],o,"ChaCha cleared plaintext");
        }
    } else if (mode == "kw") {
        using var a = Aes.Create();
        a.Key = Hex("000102030405060708090A0B0C0D0E0F");
        byte[] data = Hex("00112233445566778899AABBCCDDEEFF"); var wrapped = a.EncryptKeyWrap(data);
        Equal(Hex("1FA68B0A8112B447AEF34BD8FB5A7B829D3E862371D2CFE5"), wrapped, "AES-KW RFC 3394");
        Equal(data,a.DecryptKeyWrap(wrapped),"AES-KW roundtrip");
        wrapped[0]^=1; Reject(()=>a.DecryptKeyWrap(wrapped),"AES-KW tamper");
        byte[] p = Hex("C37B7E6492584340BED12207808941155068F738");
        a.Key = Hex("5840DF6E29B02AF1AB493B705BF16EA1AE8338F4DCC176A8");
        byte[] w = a.EncryptKeyWrapPadded(p);
        Equal(Hex("138BDEAA9B8FA7FC61F97742E72248EE5AE6AE5360D1AE6A5F54F373FA543B6A"), w, "AES-KWP RFC 5649");
        Equal(p,a.DecryptKeyWrapPadded(w),"AES-KWP roundtrip");
        Console.WriteLine("KW PASS");
    } else { throw new Exception("unknown test"); }
    Console.WriteLine(mode + " PASS");
} catch (PlatformNotSupportedException) when (args.Length>1 && args[1]=="unavailable") {
    Console.WriteLine("crypto unavailable");
}
