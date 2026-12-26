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
        string Symbol(string method) => root.GetProperty("methods").EnumerateArray()
            .Single(m => m.GetProperty("method").GetString() == $"LeafPolling::{method}(System.Int32)")
            .GetProperty("symbol").GetString()!;
        string header = File.ReadAllText(Path.Combine(directory, "program.hpp"));
        string code = string.Join('\n', sources.Select(name => File.ReadAllText(Path.Combine(directory, name))));
        string published = Symbol("Published");
        string signature = "WA_API WA_NOINLINE uint32_t " + published + "(";
        Assert(header.Contains(signature, StringComparison.Ordinal) && code.Contains(signature, StringComparison.Ordinal) &&
            !header.Contains("leaf_" + published + "(", StringComparison.Ordinal),
            "NoInlining must reach both the declaration and definition and prevent leaf specialization.");
        Assert(code.Contains("leaf_" + Symbol("Advance") + "(", StringComparison.Ordinal),
            "The Windows polling test must exercise an inlined call.");
        tools.Msvc(directory, sources, diagnostics: false);
        var executable = Path.Combine(directory, "program.exe");
        Run(directory, DesktopHost(target), [dll, "--leaf-poll"], timeout: 20_000);
        for (int i = 0; i < 3; i++) Run(directory, executable, ["--leaf-poll"], timeout: 20_000);
        Console.WriteLine($"PASS Windows {target} Workers inlined and call-free loops without diagnostics");
    }
}
