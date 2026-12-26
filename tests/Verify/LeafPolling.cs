using System.Text.Json;
using static ProcessRunner;

internal static partial class Program
{
    private static void CheckLeafPolling(string directory, string dll, string target, NativeToolchain tools)
    {
        // --trace-il and WINDAOT_DIAGNOSTICS both select the ordinary method.
        // Regenerate and compile separately to exercise the optimized path.
        Compile(dll, directory, target, ["--platform", "windows", "--unit-size", "16"]);
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "windaot.json")));
        var root = manifest.RootElement;
        string[] sources = root.GetProperty("files").EnumerateObject()
            .Select(f => f.Name).Where(name => name.EndsWith(".cpp", StringComparison.Ordinal)).ToArray();
        var step = root.GetProperty("methods").EnumerateArray()
            .Single(m => m.GetProperty("method").GetString() == "LeafPolling::Advance(System.Int32)");
        string call = "leaf_" + step.GetProperty("symbol").GetString() + "(";
        Assert(sources.Any(name => File.ReadAllText(Path.Combine(directory, name)).Contains(call, StringComparison.Ordinal)),
            "The Windows polling test must exercise an inlined call.");
        tools.Msvc(directory, sources, diagnostics: false);
        var executable = Path.Combine(directory, "program.exe");
        Run(directory, DesktopHost(target), [dll, "--leaf-poll"], timeout: 20_000);
        for (int i = 0; i < 3; i++) Run(directory, executable, ["--leaf-poll"], timeout: 20_000);
        Console.WriteLine($"PASS Windows {target} Workers inlined and call-free loops without diagnostics");
    }
}
