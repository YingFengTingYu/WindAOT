using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Dn2Cpp;

internal static class RuntimePackVersions
{
    public static void Check()
    {
        var assembly = new Version(11, 0, 0, 0);
        Expect("11.0.1", "11.0.1");
        Expect("11.0.1+build.7", "11.0.1");
        Expect("10.0.16-servicing.26569.110+hash", "10.0.16", new Version(10, 0, 0, 0));
        Expect("11.0.0-rtm.26510.1+hash", "11.0.0");
        Expect("11.0.1-servicing.7", "11.0.1");
        Expect("11.0.0-preview.3.26110.2+hash", "11.0.0-preview.3.26110.2");
        Expect("11.0.0-rc.2+hash", "11.0.0-rc.2");
        Expect("11.0.1-rtm.preview.1", "11.0.1-rtm.preview.1");
        Expect("11.0.1-servicing.7-test", "11.0.1-servicing.7-test");

        foreach (string bad in new[] {
            "", "unknown", "10.0.1", "11.1.1", "11.0", "11.0.1.0", "11.0.01",
            "11.0.1-", "11.0.1-rtm.", "11.0.1-servicing..9", "11.0.1-preview/1",
            "11.0.1+", "11.0.1++hash", "11.0.1+build..1", "11.0.1+bad hash" })
            Expect(bad, null);

        // An installed shared framework names its directory after the runtime pack.
        // Its other assemblies may carry the very same product version.
        string core = typeof(object).Assembly.Location;
        if (core.Length != 0 && new FileInfo(core).Directory is { Parent.Name: "Microsoft.NETCore.App" } pack)
            CheckImage(core, pack.Name);
        if (typeof(Console).Assembly.Location is { Length: > 0 } other)
            CheckImage(other, null);

        void Expect(string info, string? expected, Version? identity = null)
        {
            string? actual = TargetFrameworkAssets.ParseRuntimePackVersion(info, identity ?? assembly);
            if (actual != expected)
                throw new Exception($"Pack for '{info}': expected '{expected}', got '{actual}'.");
        }
    }

    private static void CheckImage(string path, string? expected)
    {
        using var pe = new PEReader(File.OpenRead(path));
        string? actual = TargetFrameworkAssets.RuntimePackVersion(pe.GetMetadataReader());
        if (actual != expected)
            throw new Exception($"Pack for '{path}': expected '{expected}', got '{actual}'.");
    }
}
