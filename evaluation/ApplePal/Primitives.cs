using System.Security.Cryptography;

internal static partial class Program
{
    private static void Primitives()
    {
        HashAndKdf();
        Check(AesGcm.IsSupported && AesGcm.TagByteSizes.MinSize == 16 && AesGcm.TagByteSizes.MaxSize == 16,
            "CryptoKit GCM tag sizes");
        try
        {
            using var invalid = new AesGcm(new byte[16], 12);
            throw new InvalidOperationException("Apple GCM accepted a short tag");
        }
        catch (ArgumentException) { }
        Check(!AesCcm.IsSupported, "Apple CCM capabilities");
        Unsupported(() => new AesCcm(new byte[16]).Dispose(), "AES-CCM");
        AuthenticatedEncryption(false);
        AuthenticatedEncryption(true);
        KeyWrap();
    }

    private static void DigestChecks()
    {
        Check(Convert.ToHexString(SHA256.HashData("abc"u8)) ==
            "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", "SHA-256");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("ab"u8);
        using var copy = hash.Clone();
        Check(hash.GetCurrentHash().AsSpan().SequenceEqual(SHA256.HashData("ab"u8)), "digest snapshot");
        hash.AppendData("c"u8);
        Check(hash.GetHashAndReset().AsSpan().SequenceEqual(SHA256.HashData("abc"u8)) &&
            copy.GetHashAndReset().AsSpan().SequenceEqual(SHA256.HashData("ab"u8)), "independent digest clone");
        hash.AppendData("next"u8);
        Check(hash.GetHashAndReset().AsSpan().SequenceEqual(SHA256.HashData("next"u8)), "digest reuse");
    }

    private static void HmacChecks()
    {
        byte[] key = new byte[22];
        Array.Fill(key, (byte)0x0b);
        // RFC 4231, first SHA-256 example.
        Check(Convert.ToHexString(HMACSHA256.HashData(key.AsSpan(0, 20), "Hi There"u8)) ==
            "B0344C61D8DB38535CA8AFCEAF0BF12B881DC200C9833DA726E9376C2E32CFF7", "HMAC-SHA-256");
        using var mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key.AsSpan(0, 20));
        mac.AppendData("Hi "u8);
        using var macCopy = mac.Clone();
        mac.AppendData("There"u8);
        byte[] shortBuffer = new byte[31];
        Array.Fill(shortBuffer, (byte)0x5a);
        Check(!mac.TryGetHashAndReset(shortBuffer, out int bytesWritten) && bytesWritten == 0 &&
            shortBuffer.All(value => value == 0x5a), "HMAC short destination");
        Check(macCopy.GetCurrentHash().AsSpan().SequenceEqual(HMACSHA256.HashData(key.AsSpan(0, 20), "Hi "u8))
            && mac.GetHashAndReset().AsSpan().SequenceEqual(HMACSHA256.HashData(key.AsSpan(0, 20), "Hi There"u8)),
            "HMAC clone and reset");
        macCopy.AppendData("again"u8);
        mac.AppendData("next"u8);
        Check(macCopy.GetHashAndReset().AsSpan().SequenceEqual(HMACSHA256.HashData(key.AsSpan(0, 20), "Hi again"u8))
            && mac.GetHashAndReset().AsSpan().SequenceEqual(HMACSHA256.HashData(key.AsSpan(0, 20), "next"u8)),
            "HMAC non-consuming snapshot and keyed reuse");
    }

    private static void Pbkdf2Checks()
    {
        Check(Convert.ToHexString(Rfc2898DeriveBytes.Pbkdf2("password"u8, "salt"u8, 2, HashAlgorithmName.SHA256, 32)) ==
            "AE4D0C95AF6B46D32D0ADFF928F06DD02A303F8EF3C251DFD6E2D85A95474C43", "PBKDF2-SHA-256");
    }

    private static void HashAndKdf()
    {
        DigestChecks();
        HmacChecks();
        Pbkdf2Checks();
        // RFC 5869, first SHA-256 example.
        byte[] key = new byte[22];
        Array.Fill(key, (byte)0x0b);
        byte[] salt = Convert.FromHexString("000102030405060708090A0B0C");
        byte[] info = Convert.FromHexString("F0F1F2F3F4F5F6F7F8F9");
        byte[] prk = HKDF.Extract(HashAlgorithmName.SHA256, key, salt);
        Check(Convert.ToHexString(prk) == "077709362C2E32DF0DDC3F0DC47BBA6390B6C73BB50F9C3122EC844AD7C2B3E5", "HKDF extract");
        byte[] output = HKDF.Expand(HashAlgorithmName.SHA256, prk, 42, info);
        Check(Convert.ToHexString(output) == "3CB25F25FAACD57A90434F64D0362F2A2D2D0A90CF1A5A4C5DB02D56ECC4C5BF34007208D5B887185865" &&
            output.AsSpan().SequenceEqual(HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 42, salt, info)), "HKDF");
        Console.WriteLine("PASS SHA-256 HMAC PBKDF2 HKDF");
    }

    private static void AuthenticatedEncryption(bool chacha)
    {
        using var aes = chacha ? null : new AesGcm(new byte[16], 16);
        using var poly = chacha ? new ChaCha20Poly1305(
            Convert.FromHexString("808182838485868788898A8B8C8D8E8F909192939495969798999A9B9C9D9E9F")) : null;
        if (poly != null)
        {
            // RFC 8439 section 2.8.2
            ReadOnlySpan<byte> message = "Ladies and Gentlemen of the class of '99: If I could offer you only one tip for the future, sunscreen would be it."u8;
            byte[] ciphertext = new byte[message.Length], tagBytes = new byte[16];
            poly.Encrypt(Convert.FromHexString("070000004041424344454647"), message, ciphertext, tagBytes,
                Convert.FromHexString("50515253C0C1C2C3C4C5C6C7"));
            Check(Convert.ToHexString(ciphertext) ==
                "D31A8D34648E60DB7B86AFBC53EF7EC2A4ADED51296E08FEA9E2B5A736EE62D6" +
                "3DBEA45E8CA9671282FAFB69DA92728B1A71DE0A9E060B2905D6A5B67ECD3B36" +
                "92DDBD7F2D778B8C9803AEE328091B58FAB324E4FAD675945585808B4831D7BC" +
                "3FF4DEF08E4B7A9DE576D26586CEC64B6116" &&
                Convert.ToHexString(tagBytes) == "1AE10B594F09E26A7E902ECBD0600691", "ChaCha20-Poly1305 vector");
        }
        foreach (int size in new[] {16, 0, 37})
        {
            byte[] nonce = new byte[12];
            if (size != 16) nonce[0] = (byte)(size + 1);
            byte[] aad = size == 16 ? [] : [9, 3, 7];
            byte[] plain = new byte[size], cipher = new byte[size], tag = new byte[16], result = new byte[size];
            if (size == 37) Array.Fill(plain, (byte)0x42);
            if (aes != null) aes.Encrypt(nonce, plain, cipher, tag, aad);
            else poly!.Encrypt(nonce, plain, cipher, tag, aad);
            if (size == 16 && aes != null)
                Check(Convert.ToHexString(cipher) == "0388DACE60B6A392F328C2B971B2FE78" &&
                    Convert.ToHexString(tag) == "AB6E47D42CEC13BDF53A67B21257BDDF", "AES-GCM vector");
            void Decrypt()
            {
                if (aes != null) aes.Decrypt(nonce, cipher, tag, result, aad);
                else poly!.Decrypt(nonce, cipher, tag, result, aad);
            }
            Array.Fill(result, (byte)1);
            Decrypt();
            Check(result.AsSpan().SequenceEqual(plain), "authenticated round trip");
            void Reject()
            {
                Array.Fill(result, (byte)1);
                try { Decrypt(); throw new InvalidOperationException("invalid AEAD input accepted"); }
                catch (AuthenticationTagMismatchException) { }
                Check(result.AsSpan().SequenceEqual(new byte[size]), "clear failed decrypt");
            }
            tag[0] ^= 1;
            Reject();
            tag[0] ^= 1;
            if (aad.Length != 0)
            {
                aad[0] ^= 1;
                Reject();
                aad[0] ^= 1;
            }
            Decrypt();
            Check(result.AsSpan().SequenceEqual(plain), "valid decrypt after rejection");
        }
        Console.WriteLine(chacha ? "PASS ChaCha20-Poly1305" : "PASS AES-GCM");
    }

    private static void KeyWrap()
    {
        using Aes aes = Aes.Create();
        aes.Key = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        byte[] key = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");
        byte[] wrapped = aes.EncryptKeyWrap(key);
        Check(Convert.ToHexString(wrapped) == "1FA68B0A8112B447AEF34BD8FB5A7B829D3E862371D2CFE5" &&
            aes.DecryptKeyWrap(wrapped).AsSpan().SequenceEqual(key), "RFC 3394");
        wrapped[0] ^= 1;
        try { _ = aes.DecryptKeyWrap(wrapped); throw new InvalidOperationException("invalid key wrap accepted"); }
        catch (CryptographicException) { }
        Console.WriteLine("PASS AES key wrap");
    }
}
