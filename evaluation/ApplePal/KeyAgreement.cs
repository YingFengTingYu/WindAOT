using System.Security.Cryptography;

internal static partial class Program
{
    private static void KeyAgreement()
    {
        Check(X25519DiffieHellman.IsSupported, "X25519 support");
        using var alice = X25519DiffieHellman.GenerateKey();
        using var bob = X25519DiffieHellman.GenerateKey();
        byte[] privateKey = alice.ExportPrivateKey();
        byte[] expected = new byte[X25519DiffieHellman.SecretAgreementSizeInBytes];
        byte[] actual = new byte[expected.Length];
        try
        {
            using var imported = X25519DiffieHellman.ImportPrivateKey(privateKey);
            byte[] publicKey = alice.ExportPublicKey();
            using var publicOnly = X25519DiffieHellman.ImportPublicKey(publicKey);
            Check(imported.ExportPublicKey().AsSpan().SequenceEqual(publicKey), "X25519 private key import");
            imported.DeriveRawSecretAgreement(bob, expected);
            bob.DeriveRawSecretAgreement(publicOnly, actual);
            Check(!expected.AsSpan().SequenceEqual(new byte[expected.Length]) &&
                CryptographicOperations.FixedTimeEquals(expected, actual), "X25519 agreement");
            CryptographicOperations.ZeroMemory(actual);
            bob.DeriveRawSecretAgreement(publicKey, actual);
            Check(CryptographicOperations.FixedTimeEquals(expected, actual), "X25519 raw public key");
            try
            {
                publicOnly.DeriveRawSecretAgreement(bob, actual);
                throw new InvalidOperationException("X25519 agreement without private key");
            }
            catch (CryptographicException) { }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(privateKey);
            CryptographicOperations.ZeroMemory(expected);
            CryptographicOperations.ZeroMemory(actual);
        }

        // The mobile framework uses a Swift buffer pair to obtain the
        // corresponding public point when only D has been supplied.
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = signing.ExportParameters(true);
        try
        {
            parameters.Q = default;
            using var restored = ECDsa.Create(parameters);
            Check(restored.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(signing.ExportSubjectPublicKeyInfo()),
                "P-256 public key after private-only import");
        }
        finally { CryptographicOperations.ZeroMemory(parameters.D); }
        Console.WriteLine("PASS X25519 agreement and P-256 import");
    }
}
