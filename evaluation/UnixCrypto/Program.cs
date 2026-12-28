using System.Security.Cryptography;

// Exercise the SDK provider through real managed APIs. Keep the ephemeral
// key and signature in process. Only deterministic results go to stdout.
byte[] input = "WindAOT Linux 自举"u8.ToArray();
byte[] digest = SHA256.HashData(input);
using (var stream = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
{
    stream.AppendData(input, 0, 3);
    stream.AppendData(input, 3, input.Length - 3);
    if (!stream.GetCurrentHash().AsSpan().SequenceEqual(digest) ||
        !stream.GetHashAndReset().AsSpan().SequenceEqual(digest))
        return 11;
    stream.AppendData(input);
    if (!stream.GetHashAndReset().AsSpan().SequenceEqual(digest))
        return 12;
}
Console.WriteLine(Convert.ToHexString(digest));

using var signer = RSA.Create(2048);
byte[] signature = signer.SignData(input, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
byte[] publicKey = signer.ExportSubjectPublicKeyInfo();
using var verifier = RSA.Create();
verifier.ImportSubjectPublicKeyInfo(publicKey, out int consumed);
if (consumed != publicKey.Length ||
    !verifier.VerifyData(input, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
    return 13;
input[0] ^= 1;
if (verifier.VerifyData(input, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
    return 14;
Console.WriteLine("sign and verify passed");
return 0;
