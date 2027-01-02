using System;
using System.Security.Cryptography;

// Smoke check the system path, including a non-word-aligned tail on WP8.
byte[] first = RandomNumberGenerator.GetBytes(37);
if (first.AsSpan().SequenceEqual(new byte[37]) ||
    first.AsSpan().SequenceEqual(RandomNumberGenerator.GetBytes(37)))
    throw new CryptographicException("RNG output");
Console.WriteLine("System RNG passed");

#if !RANDOM_ONLY
static void Equal(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected, string operation)
{
    if (!actual.SequenceEqual(expected)) throw new CryptographicException(operation);
}

byte[] abc = "abc"u8.ToArray();
byte[] sha = Convert.FromHexString("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
Equal(SHA256.HashData(abc), sha, "SHA-256");
using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
{
    hash.AppendData(abc, 0, 1);
    hash.AppendData(abc, 1, 2);
#if !SYSTEM_SUBSET
    Equal(hash.GetCurrentHash(), sha, "SHA-256 snapshot");
#endif
    Equal(hash.GetHashAndReset(), sha, "SHA-256 split");
    hash.AppendData(abc);
    Equal(hash.GetHashAndReset(), sha, "SHA-256 reuse");
}

byte[] key = new byte[20];
Array.Fill(key, (byte)0x0b);
byte[] mac = Convert.FromHexString("B0344C61D8DB38535CA8AFCEAF0BF12B881DC200C9833DA726E9376C2E32CFF7");
Equal(HMACSHA256.HashData(key, "Hi There"u8), mac, "RFC 4231 case 1");
Equal(HMACSHA256.HashData(Array.Empty<byte>(), Array.Empty<byte>()),
    Convert.FromHexString("B613679A0814D9EC772F95D778C35FC5FF1697C493715653C6C712144292C5AD"), "HMAC empty key and message");
using (var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key))
{
    hmac.AppendData("Hi "u8);
#if !SYSTEM_SUBSET
    using var copy = hmac.Clone();
    copy.AppendData("There"u8);
    Equal(copy.GetHashAndReset(), mac, "HMAC clone");
#endif
    hmac.AppendData("There"u8);
    Equal(hmac.GetHashAndReset(), mac, "HMAC split");
    Equal(hmac.GetHashAndReset(),
        Convert.FromHexString("999A901219F032CD497CADB5E6051E97B6A29AB297BD6AE722BD6062A2F59542"), "HMAC after reset");
    hmac.AppendData("Hi There"u8);
    Equal(hmac.GetHashAndReset(), mac, "HMAC reuse");
}
Console.WriteLine("SHA-256 and HMAC-SHA256 passed");
#if !SYSTEM_SUBSET
if (SHA3_256.IsSupported && HMACSHA3_256.IsSupported)
{
    Equal(SHA3_256.HashData(abc),
        Convert.FromHexString("3A985DA74FE225B2045C172D6BD390BD855F086E3E9D525B46BFE24511431532"), "SHA3-256");
    Equal(HMACSHA3_256.HashData("test HMAC key"u8, abc),
        Convert.FromHexString("E9CA541D3561B9FE6104CD1814392D0ACFB2AFE3FAD5AB5319E64B33006DEDD3"), "HMAC-SHA3-256");
    Console.WriteLine("SHA3-256 and HMAC-SHA3-256 passed");
}
#endif

// NIST SP 800-38A examples F.1, F.2 and F.3.
byte[] iv = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
byte[] input = Convert.FromHexString("6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E51");
byte[] expected = Convert.FromHexString("7649ABAC8119B246CEE98E9B12E9197D5086CB9B507219EE95DB113A917678B2");
using (var aes = Aes.Create())
{
    aes.Key = Convert.FromHexString("2B7E151628AED2A6ABF7158809CF4F3C");
    aes.IV = iv;
    aes.Padding = PaddingMode.None;
    Equal(aes.EncryptEcb(input, PaddingMode.None),
        Convert.FromHexString("3AD77BB40D7A3660A89ECAF32466EF97F5D3D58503B9699DE785895A96FDBAAF"), "AES ECB");
    Equal(aes.EncryptCbc(input, iv, PaddingMode.None), expected, "AES CBC");
    using var dec = aes.CreateDecryptor();
    byte[] blocks = (byte[])expected.Clone();
    if (dec.TransformBlock(blocks, 0, 16, blocks, 0) != 16 ||
        dec.TransformBlock(blocks, 16, 16, blocks, 16) != 16)
        throw new CryptographicException("CBC block size");
    Equal(blocks, input, "CBC in-place chaining");
#if !SYSTEM_SUBSET
    Equal(aes.EncryptCfb(input, iv, PaddingMode.None, 128),
        Convert.FromHexString("3B3FD92EB72DAD20333449F8E83CFB4AC8A64537A0B3A93FCDE3CDAD9F1CE58B"), "AES CFB128");
    Equal(aes.EncryptCfb(input, iv, PaddingMode.None, 8),
        Convert.FromHexString("3B79424C9C0DD436BACE9E0ED4586A4F32B9DED50AE3BA69D472E88267FB5052"), "AES CFB8");
#endif
}
Console.WriteLine("AES block modes passed");

byte[] nonce = new byte[12], data = new byte[16], tag = new byte[16];
using (var gcm = new AesGcm(new byte[16], tag.Length))
{
    gcm.Encrypt(nonce, data, data, tag);
    Equal(data, Convert.FromHexString("0388DACE60B6A392F328C2B971B2FE78"), "GCM ciphertext");
    Equal(tag, Convert.FromHexString("AB6E47D42CEC13BDF53A67B21257BDDF"), "GCM tag");
    byte[] plain = new byte[16];
    gcm.Decrypt(nonce, data, tag, plain);
    Equal(plain, new byte[16], "GCM plaintext");
    tag[0] ^= 1;
    Array.Fill(plain, (byte)1);
    try
    {
        gcm.Decrypt(nonce, data, tag, plain);
        throw new CryptographicException("GCM accepted the wrong tag");
    }
    catch (AuthenticationTagMismatchException) { }
    Equal(plain, new byte[16], "GCM failed-decrypt buffer");
}
using (var ccm = new AesCcm(new byte[24]))
{
    ccm.Encrypt(nonce, input, expected, tag, abc);
    ccm.Decrypt(nonce, expected, tag, expected, abc);
    Equal(expected, input, "CCM in-place decrypt");
    nonce[0] = 1;
    ccm.Encrypt(nonce, Array.Empty<byte>(), Array.Empty<byte>(), tag, abc);
    ccm.Decrypt(nonce, Array.Empty<byte>(), tag, Array.Empty<byte>(), abc);
    tag[0] ^= 1;
    try
    {
        ccm.Decrypt(nonce, Array.Empty<byte>(), tag, Array.Empty<byte>(), abc);
        throw new CryptographicException("CCM accepted the wrong tag for an empty message");
    }
    catch (AuthenticationTagMismatchException) { }
}
Console.WriteLine("AES GCM and CCM passed");
Equal(Rfc2898DeriveBytes.Pbkdf2("password"u8, "salt"u8, 2, HashAlgorithmName.SHA256, 32),
    Convert.FromHexString("AE4D0C95AF6B46D32D0ADFF928F06DD02A303F8EF3C251DFD6E2D85A95474C43"), "PBKDF2-SHA256");
Console.WriteLine("PBKDF2 passed");
#endif
