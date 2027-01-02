using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

internal static partial class Program
{
    private static string directory = "";

    private static X509Certificate2 Load(string name) =>
        X509CertificateLoader.LoadCertificate(File.ReadAllBytes(Path.Combine(directory, name + ".der")));

    private static void Import(AsymmetricAlgorithm key, string name)
    {
        byte[] encoded = File.ReadAllBytes(Path.Combine(directory, name + ".pk8"));
        try
        {
            key.ImportPkcs8PrivateKey(encoded, out int read);
            Check(read == encoded.Length, "PKCS8 " + name);
        }
        finally { CryptographicOperations.ZeroMemory(encoded); }
    }
}
