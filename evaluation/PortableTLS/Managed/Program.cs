using System.Security.Cryptography;

Console.WriteLine("ordinary startup: 42");
if (args.Length == 0) return 0;
try
{
    byte[] data = "abc"u8.ToArray();
    if (args[0] == "hash")
    {
        byte[] hash = SHA256.HashData(data);
        string hex = Convert.ToHexString(hash);
        if (hex != "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD")
            return 11;
        using var inc = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        inc.AppendData(data.AsSpan(0, 1));
        inc.AppendData(data.AsSpan(1));
        if (!inc.GetCurrentHash().AsSpan().SequenceEqual(hash) ||
            !inc.GetHashAndReset().AsSpan().SequenceEqual(hash))
            return 12;
        if (Convert.ToHexString(SHA1.HashData(data)) != "A9993E364706816ABA3E25717850C26C9CD0D89D" ||
            Convert.ToHexString(SHA384.HashData(data)) != "CB00753F45A35E8BB5A03D699AC65007272C32AB0EDED1631A8B605A43FF5BED8086072BA1E7CC2358BAECA134C825A7" ||
            Convert.ToHexString(SHA512.HashData(data)) != "DDAF35A193617ABACC417349AE20413112E6FA4E89A97EA20A9EEEE64B55D39A2192992A274FC1A836BA3C23A3FEEBBD454D4423643CE80E2A9AC94FA54CA49F" ||
            Convert.ToHexString(MD5.HashData(data)) != "900150983CD24FB0D6963F7D28E17F72" ||
            Convert.ToHexString(HMACSHA256.HashData("key"u8, data)) != "9C196E32DC0175F86F4B1CB89289D6619DE6BEE699E4C378E68309ED97A1A6AB")
            return 16;
        Console.WriteLine("SHA256/SHA1/SHA384/SHA512/MD5 and HMAC PASS");
    }
    else if (args[0] == "rsa")
    {
        using var key = RSA.Create(2048);
        byte[] sig = key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var other = RSA.Create();
        byte[] pub = key.ExportSubjectPublicKeyInfo();
        other.ImportSubjectPublicKeyInfo(pub, out int consumed);
        if (consumed != pub.Length || !other.VerifyData(data, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            return 13;
        data[0] ^= 1;
        if (other.VerifyData(data, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return 14;
        Console.WriteLine("RSA PASS");
    }
    else if (args[0] == "rng")
    {
        byte[] random = new byte[32];
        RandomNumberGenerator.Fill(random);
        if (random.All(x => x == 0)) return 15;
        Console.WriteLine("RNG PASS");
    }
    else return 20;
    return args.Length > 1 && args[1] == "unavailable" ? 21 : 0;
}
catch (Exception ex)
{
    Exception root = ex;
    while (root.InnerException is not null) root = root.InnerException;
    if (args.Length > 1 && args[1] == "unavailable" &&
        root is PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException)
    {
        Console.WriteLine("crypto unavailable: caught " + root.GetType().Name);
        Console.WriteLine("continued after error");
        return 0;
    }
    Console.WriteLine(root.GetType().Name + ": " + root.Message);
    return 22;
}
