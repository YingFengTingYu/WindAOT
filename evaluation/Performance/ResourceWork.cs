#if PERF_RESOURCES
using System.Resources;

// Exercise the full manifest stream separately from cached string lookup.
// The warm-up performs the first read in both cases.
internal static class ResourceWork
{
    public static long Run(string name, int work)
    {
        const string root = "System.Private.CoreLib.Strings";
        var asm = typeof(object).Assembly;
        var answer = new Digest();
        if (name == "manifest")
        {
            for (int i = 0; i < work; ++i)
            {
                using var stream = asm.GetManifestResourceStream(root + ".resources")
                    ?? throw new Exception("Missing CoreLib resources");
                answer.Add(stream.Length);
                answer.Add(stream.ReadByte());
            }
        }
        else if (name == "resmanager")
        {
            var manager = new ResourceManager(root, asm);
            for (int i = 0; i < work; ++i)
            {
                var text = manager.GetString("ArgumentNull_Generic")
                    ?? throw new Exception("Missing CoreLib string");
                answer.Add(text.Length);
                answer.Add(text[0]);
            }
        }
        else throw new ArgumentException("Unknown resource workload.");
        return answer.Value;
    }
}
#endif
