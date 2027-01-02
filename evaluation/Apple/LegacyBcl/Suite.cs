#if LEGACY_SUITE
#if !LEGACY_NETWORK || !LEGACY_CRYPTO
#error The combined device checks require networking and CommonCrypto.
#endif
using System.Runtime.InteropServices;
using System.Security.Cryptography;

internal static partial class Program
{
    private static int RunSuite()
    {
#if LEGACY_CRYPTO_EXTENDED
        const int expected = 22;
#else
        const int expected = 20;
#endif
        string device = $"{RuntimeInformation.RuntimeIdentifier} {IntPtr.Size * 8} bit";
        string? journal = null;
        try
        {
            string folder = OperatingSystem.IsIOS()
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                : Environment.GetEnvironmentVariable("TEST_RESULTS_DIR") ?? Directory.CreateTempSubdirectory().FullName;
            Check(Path.IsPathFullyQualified(folder), "suite results directory");
            journal = Path.Combine(folder, "LegacyRun.log");
            string backup = Path.Combine(folder, "LegacyRun.previous.log");
            bool restarting = File.Exists(journal);
            if (restarting) File.Move(journal, backup, true);
            void Stage(string line)
            {
                File.AppendAllText(journal, line + "\n");
                Console.WriteLine(line);
            }

            // Invalidate the previous verdict before reading any old results.
            Stage($"RUN SELF {device}");
            string xml = Path.Combine(folder, "LegacyOfficial.xml");
            if (File.Exists(xml)) File.Move(xml, Path.Combine(folder, "LegacyOfficial.previous.xml"), true);
            if (restarting)
            {
                string[] previous = File.ReadAllLines(backup);
                if (previous.Length > 0) Console.WriteLine("Previous stage " + previous[^1]);
            }
            bool self = false;
            try
            {
                int result = SelfTests(folder);
                self = result == 0 && ((passed == expected && skipped == 2) ||
                    (passed == expected - 1 && skipped == 3));
            }
            catch (Exception error)
            {
                Console.WriteLine($"FAIL SELF {error.GetType().Name} {error.Message}");
            }
            string first = $"SELF {(self ? "PASS" : "FAIL")} {Summary()}";
            Stage(first);
            Stage($"RUN OFFICIAL {LegacyOfficial.Expected}");
            int official = LegacyOfficial.Run(folder);
            // Reprint both results together after xUnit has scrolled past
            // the first phase. Only the combined verdict can pass the app.
            if (self) Stage($"OS {Environment.OSVersion.Version}");
            Console.WriteLine(first);
            Stage(official == 0 ? $"OFFICIAL PASS {LegacyOfficial.Expected}/{LegacyOfficial.Expected} verified" :
                "OFFICIAL FAIL");
            bool success = self && official == 0;
            if (success)
            {
                // Bind both files to this launch. The xUnit XML by itself
                // does not identify the architecture that produced it.
                foreach (string name in new[] { "LegacyBcl.log", "LegacyOfficial.xml" })
                {
                    byte[] hash = SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, name)));
                    File.AppendAllText(journal, $"SHA256 {name} {Convert.ToHexStringLower(hash)}\n");
                }
            }
            Stage($"OVERALL {(success ? "PASS" : "FAIL")} {device}");
            return success ? 0 : 1;
        }
        catch (Exception error)
        {
            // A late error (including writing the final console line) must
            // not leave a journal that the offline verifier accepts.
            if (journal != null)
            {
                try { File.AppendAllText(journal, $"OVERALL FAIL {device}\n"); }
                catch (Exception) { /* The results directory itself may be unwritable. */ }
            }
            Console.WriteLine($"OVERALL FAIL {device} {error.GetType().Name} {error.Message}");
            return 1;
        }
    }
}
#endif
