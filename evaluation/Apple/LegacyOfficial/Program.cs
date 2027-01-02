using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

// The iOS launcher supplies no test runner arguments. Keep the upstream
// assembly unchanged and run it with the same options as the CoreCLR baseline.
public static class LegacyOfficial
{
    public const int Expected = 230;
    private const string NamesSha256 = "03f0ebd90c6d3aac35ffba775a6f3cd11f5b1a80c13be9f5d4a787305c9d5daf";

    private static bool Verify(XElement assembly)
    {
        if (assembly.Name != "assembly" || (int?)assembly.Attribute("total") != Expected ||
            (int?)assembly.Attribute("passed") != Expected || (int?)assembly.Attribute("errors") != 0 ||
            (int?)assembly.Attribute("failed") != 0 || (int?)assembly.Attribute("skipped") != 0 ||
            assembly.Descendants("error").Any())
            return false;

        XElement[] tests = assembly.Descendants("test").ToArray();
        if (tests.Length != Expected || tests.Any(t => (string?)t.Attribute("result") != "Pass"))
            return false;
        string[] names = tests.Select(t => (string?)t.Attribute("name") ?? "").ToArray();
        Array.Sort(names, StringComparer.Ordinal);
        byte[] bytes = Encoding.UTF8.GetBytes(string.Join("\n", names) + "\n");
        return Convert.ToHexStringLower(SHA256.HashData(bytes)) == NamesSha256;
    }

    public static int Main() => Run(null);

    public static int Run(string? resultsFolder)
    {
        string rid = RuntimeInformation.RuntimeIdentifier;
        Console.WriteLine($"RUN {rid} BCL {Expected} invariant");
        try
        {
            string folder = resultsFolder ?? (OperatingSystem.IsIOS()
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                : Environment.GetEnvironmentVariable("TEST_RESULTS_DIR") ?? Directory.CreateTempSubdirectory().FullName);
            if (!Path.IsPathFullyQualified(folder)) throw new IOException("Missing results directory");
            string path = Path.Combine(folder, "LegacyOfficial.xml");
            if (File.Exists(path)) File.Move(path, Path.Combine(folder, "LegacyOfficial.previous.xml"), true);
            int exit = SingleFileTestRunner.Main(["-parallel", "none", "-xml", path]);
            using var xml = File.OpenRead(path);
            if (exit == 0 && Verify(XElement.Load(xml)))
            {
                Console.WriteLine($"PASS {rid} BCL {Expected}/{Expected} verified");
                return 0;
            }
            Console.WriteLine($"FAIL {rid} expected {Expected} passing BCL cases");
        }
        catch (Exception error)
        {
            Console.WriteLine($"FAIL {rid} {error.GetType().Name} {error.Message}");
        }
        return 1;
    }
}
