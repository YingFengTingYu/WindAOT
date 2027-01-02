using System.Security.Cryptography;

// Public NIST SP 800-38A F.1.1 and F.2.1 interoperability test data.
byte[] iv = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
byte[] input = Convert.FromHexString("6BC1BEE22E409F96E93D7E117393172AAE2D8A571E03AC9C9EB76FAC45AF8E51");
byte[] expected = Convert.FromHexString("7649ABAC8119B246CEE98E9B12E9197D5086CB9B507219EE95DB113A917678B2");
using var aes = Aes.Create();
aes.Key = Convert.FromHexString("2B7E151628AED2A6ABF7158809CF4F3C");
if (!aes.EncryptCbc(input, iv, PaddingMode.None).AsSpan().SequenceEqual(expected) ||
    !aes.DecryptCbc(expected, iv, PaddingMode.None).AsSpan().SequenceEqual(input))
    throw new CryptographicException("CBC vector");
Console.WriteLine("AES-128 CBC vector passed");
byte[] ecb = Convert.FromHexString("3AD77BB40D7A3660A89ECAF32466EF97F5D3D58503B9699DE785895A96FDBAAF");
if (!aes.EncryptEcb(input, PaddingMode.None).AsSpan().SequenceEqual(ecb) ||
    !aes.DecryptEcb(ecb, PaddingMode.None).AsSpan().SequenceEqual(input))
    throw new CryptographicException("ECB vector");
Console.WriteLine("AES-128 ECB vector passed");

aes.IV = iv;
aes.Padding = PaddingMode.None;
using (var enc = aes.CreateEncryptor())
using (var dec = aes.CreateDecryptor())
{
    byte[] blocks = new byte[32];
    if (enc.TransformBlock(input, 0, 16, blocks, 0) != 16 ||
        enc.TransformBlock(input, 16, 16, blocks, 16) != 16 ||
        !blocks.AsSpan().SequenceEqual(expected) ||
        dec.TransformBlock(blocks, 0, 16, blocks, 0) != 16 ||
        dec.TransformBlock(blocks, 16, 16, blocks, 16) != 16 ||
        !blocks.AsSpan().SequenceEqual(input))
        throw new CryptographicException("streamed CBC and in-place decrypt");
}
Console.WriteLine("CBC block chaining and in-place decryption passed");

// Vista retains the caller's object buffer for the lifetime of each key.
// Destroy the first key while another key still has pending work.
ICryptoTransform second;
using (var first = aes.CreateEncryptor())
{
    if (!first.TransformFinalBlock(input, 0, input.Length).AsSpan().SequenceEqual(expected))
        throw new CryptographicException("first key");
    second = aes.CreateDecryptor();
}
using (second)
{
    if (!aes.EncryptEcb(input, PaddingMode.None).AsSpan().SequenceEqual(ecb) ||
        !second.TransformFinalBlock(expected, 0, expected.Length).AsSpan().SequenceEqual(input))
        throw new CryptographicException("independent key lifetime");
}
Console.WriteLine("Independent key lifetimes passed");
foreach (int size in new[] { 16, 24, 32 })
{
    aes.Key = RandomNumberGenerator.GetBytes(size);
    byte[] data = input[..29];
    byte[] encrypted = aes.EncryptCbc(data, iv, PaddingMode.PKCS7);
    if (!aes.DecryptCbc(encrypted, iv, PaddingMode.PKCS7).AsSpan().SequenceEqual(data))
        throw new CryptographicException("AES PKCS7 round trip");
}
Console.WriteLine("AES 128/192/256 PKCS7 round trips passed");
