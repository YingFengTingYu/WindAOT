using System.Security.Cryptography;

static void Check(ReadOnlySpan<byte> actual, string expected)
{
    if (Convert.ToHexString(actual) != expected) throw new CryptographicException("digest mismatch");
}

byte[] bytes = "abc"u8.ToArray();
const string sha256 = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
Check(SHA256.HashData(bytes), sha256);
Check(SHA384.HashData(bytes), "CB00753F45A35E8BB5A03D699AC65007272C32AB0EDED1631A8B605A43FF5BED8086072BA1E7CC2358BAECA134C825A7");
Check(SHA512.HashData(bytes), "DDAF35A193617ABACC417349AE20413112E6FA4E89A97EA20A9EEEE64B55D39A" +
    "2192992A274FC1A836BA3C23A3FEEBBD454D4423643CE80E2A9AC94FA54CA49F");
Console.WriteLine("SHA-2 vectors passed");
using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
{
    hash.AppendData(bytes, 0, 1);
    hash.AppendData(bytes, 1, 2);
    Check(hash.GetCurrentHash(), sha256);
    Check(hash.GetHashAndReset(), sha256);
    hash.AppendData(bytes);
    Check(hash.GetHashAndReset(), sha256);
}
Console.WriteLine("Incremental clone and reuse passed");
byte[] key = new byte[20];
Array.Fill<byte>(key, 0x0b);
const string mac = "B0344C61D8DB38535CA8AFCEAF0BF12B881DC200C9833DA726E9376C2E32CFF7";
Check(HMACSHA256.HashData(key, "Hi There"u8), mac);
using (var hmac = new HMACSHA256(key))
{
    Check(hmac.ComputeHash("Hi There"u8.ToArray()), mac);
    Check(hmac.ComputeHash("Hi There"u8.ToArray()), mac);
}
Console.WriteLine("HMAC-SHA256 RFC 4231 case 1 passed");
byte[] random = RandomNumberGenerator.GetBytes(32);
if (random.AsSpan().SequenceEqual(new byte[32]) ||
    random.AsSpan().SequenceEqual(RandomNumberGenerator.GetBytes(32)))
    throw new CryptographicException("RNG output check failed");
Console.WriteLine("Two system RNG calls passed");
