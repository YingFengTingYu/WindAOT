using System.Security.Cryptography;

internal static partial class Program
{
    private static void Run(string[] args)
    {
        if (args.Length != 0) throw new ArgumentException("No arguments expected.");
        byte[] abc = "abc"u8.ToArray();
        byte[] digest = Convert.FromHexString("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
        Check(SHA256.HashData(abc).AsSpan().SequenceEqual(digest), "SHA-256 abc");
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            hash.AppendData("a"u8);
            hash.AppendData("bc"u8);
            Check(hash.GetHashAndReset().AsSpan().SequenceEqual(digest), "SHA-256 incremental");
            Check(hash.GetHashAndReset().AsSpan().SequenceEqual(SHA256.HashData([])), "SHA-256 reset");
        }

        // RFC 4231 test case 1.
        byte[] key = new byte[20];
        Array.Fill(key, (byte)0x0B);
        Check(Convert.ToHexString(HMACSHA256.HashData(key, "Hi There"u8)) ==
            "B0344C61D8DB38535CA8AFCEAF0BF12B881DC200C9833DA726E9376C2E32CFF7", "HMAC-SHA256");
        // Public test vector only. The single iteration is for compatibility testing.
        byte[] derived = Rfc2898DeriveBytes.Pbkdf2("password"u8, "salt"u8, 1, HashAlgorithmName.SHA256, 32);
        Check(Convert.ToHexString(derived) ==
            "120FB6CFFCF8B32C43E7225256C4F837A86548C92CCC35480805987CB70BE17B", "PBKDF2-SHA256");

        // NIST SP 800-38A F.2.1 and F.2.2, first two blocks.
        using var aes = Aes.Create();
        aes.Key = Convert.FromHexString("2B7E151628AED2A6ABF7158809CF4F3C");
        byte[] iv = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        byte[] plain = Convert.FromHexString("6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E51");
        byte[] cipher = Convert.FromHexString("7649ABAC8119B246CEE98E9B12E9197D5086CB9B507219EE95DB113A917678B2");
        Check(aes.EncryptCbc(plain, iv, PaddingMode.None).AsSpan().SequenceEqual(cipher), "AES-CBC encrypt");
        Check(aes.DecryptCbc(cipher, iv, PaddingMode.None).AsSpan().SequenceEqual(plain), "AES-CBC decrypt");
        byte[] padded = aes.EncryptCbc(Array.Empty<byte>(), iv);
        Check(padded.Length == 16 && aes.DecryptCbc(padded, iv).Length == 0, "empty AES-CBC PKCS7");

        using var rng = RandomNumberGenerator.Create();
        byte[] data = new byte[64];
        rng.GetNonZeroBytes(data);
        Check(Array.IndexOf(data, (byte)0) < 0, "RNG nonzero bytes");
    }
}
