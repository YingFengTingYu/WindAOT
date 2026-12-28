using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Xml.Linq;
using Dn2Cpp;

internal sealed class Program(string oldCli, string newCli, string input, string root)
{
    private readonly string probe = Path.Combine(input, "Probe.dll");
    private readonly string support = Path.Combine(input, "Support.dll");
    private readonly string config = Path.Combine(input, "Probe.runtimeconfig.json");
    private readonly string policy = Path.Combine(root, "保留 & roots.xml");

    private enum Scenario { Direct, Xml, Budget, CopyAll, BadMap, BadVersion }

    private sealed record Snapshot(string Manifest, string TokenMap, string Probe, string Support,
        string Preservation, string Generation, string Contract, string Log);

    public static void Main(string[] args)
    {
        if (args.Length != 4)
            throw new ArgumentException("Expected old CLI, new CLI, fixture directory and output directory.");
        new Program(args[0], args[1], Path.GetFullPath(args[2]), Path.GetFullPath(args[3])).Run();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static (string Output, string Error) DotNet(int expected, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Cannot start dotnet.");
        var stdout = child.StandardOutput.ReadToEndAsync();
        var stderr = child.StandardError.ReadToEndAsync();
        child.WaitForExit();
        string output = stdout.GetAwaiter().GetResult(), error = stderr.GetAwaiter().GetResult();
        Require(child.ExitCode == expected, $"Unexpected exit {child.ExitCode} from {args[0]}\n{output}\n{error}");
        return (output, error);
    }

    private void CheckExecution(string path)
    {
        var (output, error) = DotNet(0, "exec", "--runtimeconfig", config, path);
        Require(output == "42" + Environment.NewLine && error == "", $"Unexpected behavior {path}\n{output}\n{error}");
    }

    private void Run()
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(policy, """
            <linker>
              <assembly fullname="Support">
                <type fullname="Fixtures.Policy"><method name="Pinned" /></type>
              </assembly>
            </linker>
            """);
        var before = (Hash(probe), Hash(support), Hash(policy));
        CheckExecution(probe);
        var snapshots = new Dictionary<Scenario, Snapshot>();
        foreach (var scenario in new[] { Scenario.Direct, Scenario.Xml, Scenario.Budget, Scenario.CopyAll })
        {
            var expected = Check(scenario, "old", oldCli);
            Require(expected == Check(scenario, "new", newCli), $"New CLI differs for {scenario}");
            Require(expected == Check(scenario, "api", null), $"In-process result differs for {scenario}");
            snapshots.Add(scenario, expected);
            Console.WriteLine($"PASS {scenario} {expected.Generation} {expected.Contract} {expected.TokenMap}");
        }

        var direct = snapshots[Scenario.Direct];
        var xml = snapshots[Scenario.Xml];
        var budget = snapshots[Scenario.Budget];
        var copy = snapshots[Scenario.CopyAll];
        Require(direct.Generation != xml.Generation && direct.Contract != xml.Contract
            && direct.Preservation != xml.Preservation && direct.Support != xml.Support,
            "The XML roots did not change retention.");
        Require(budget.Generation == copy.Generation && budget.Contract == direct.Contract
            && copy.Contract != budget.Contract && budget.TokenMap == copy.TokenMap,
            "Byte copies and their distinct retention contracts were conflated.");

        foreach (var scenario in new[] { Scenario.BadMap, Scenario.BadVersion })
            CheckFailure(scenario);

        // Reuse this process after two failures in unrelated output directories.
        Require(direct == Check(Scenario.Direct, "repeat", null), "Leaked state after a failed request.");
        CheckHostLifetime(direct);
        Require(before == (Hash(probe), Hash(support), Hash(policy)), "A source file was changed.");
        Console.WriteLine("PASS rejections, culture restoration and repeated in-process execution");
    }

    private void CheckHostLifetime(Snapshot prior)
    {
        // One malformed input used to keep the stream owned by the subprocess
        // until process exit. It must be reopenable immediately in the host.
        string bad = Path.Combine(root, "malformed.dll");
        File.WriteAllBytes(bad, [0x4d, 0x5a]);
        var invalid = new DietRequest { Input = bad, Output = Path.Combine(root, "bad-input") };
        try
        {
            InHostCulture(() => DietRunner.Run(invalid));
            throw new InvalidDataException("Accepted a truncated PE image.");
        }
        catch (BadImageFormatException) { }
        using (File.Open(bad, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

        // Calls may share their input and output when they publish the same
        // immutable generation. No run should remove another run's stage.
        string destination = Path.Combine(root, "same-output");
        var original = new DietRequest { Input = probe, Output = destination };
        original.References.Add(support);
        var jobs = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            InHostCulture(() => DietRunner.Run(original)))).ToArray();
        var completed = Task.WhenAll(jobs).GetAwaiter().GetResult();
        string pointer = File.ReadAllText(Path.Combine(destination, "ildiet-result.xml"));
        foreach (var result in completed)
            Require(result.Generation == prior.Generation && result.Contract == prior.Contract &&
                result.ManifestText == pointer && result.Counters["fallback"] == 0,
                "An invocation observed a different generation.");
        Require(!Directory.EnumerateFileSystemEntries(destination, ".stage-*").Any(),
            "An invocation leaked a staging directory.");
        Require(original.References.SequenceEqual([support]) && original.TokenMap is null,
            "The caller's request changed.");
        foreach (string file in new[] { probe, support, completed[0].Input, completed[0].Preservation })
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
        Console.WriteLine("PASS host file lifetime and concurrent publication");
    }

    private string WriteRequest(Scenario scenario, string output)
    {
        var xml = new XElement("ildiet",
            new XAttribute("version", scenario == Scenario.BadVersion ? "3" : "2"),
            new XAttribute("input", probe), new XAttribute("output", output),
            new XElement("reference", new XAttribute("path", support)));
        if (scenario == Scenario.CopyAll) xml.SetAttributeValue("copyAll", "true");
        if (scenario == Scenario.Xml)
        {
            xml.SetAttributeValue("targetOS", "windows");
            xml.SetAttributeValue("invariantGlobalization", "true");
            xml.SetAttributeValue("predefinedCulturesOnly", "false");
            xml.Add(new XElement("linkXml", new XAttribute("path", policy)));
            // An empty factory list still emits a registry diagnostic.
            xml.Add(new XElement("constructorRegistry", new XAttribute("assembly", "Support"),
                new XAttribute("type", "Fixtures.Policy"), new XAttribute("method", "Pinned")));
        }
        var path = Path.Combine(Path.GetDirectoryName(output)!, "request.xml");
        xml.Save(path);
        return path;
    }

    private DietRequest Direct(string output, string map, Scenario scenario)
    {
        var request = new DietRequest
        {
            Input = probe, Output = output, TokenMap = map,
            WorkBudget = scenario == Scenario.Budget ? 1 : null,
            CopyAll = scenario == Scenario.CopyAll,
            ShowOutputPath = scenario == Scenario.Direct
        };
        request.References.Add(support);
        return request;
    }

    private static T InHostCulture<T>(Func<T> operation)
    {
        var original = CultureInfo.CurrentCulture;
        var originalUI = CultureInfo.CurrentUICulture;
        var culture = new CultureInfo("tr-TR");
        var ui = new CultureInfo("fr-FR");
        try
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = ui;
            try { return operation(); }
            finally
            {
                Require(ReferenceEquals(CultureInfo.CurrentCulture, culture)
                    && ReferenceEquals(CultureInfo.CurrentUICulture, ui), "ILDiet leaked its culture to the host.");
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            CultureInfo.CurrentUICulture = originalUI;
        }
    }

    private void CheckFailure(Scenario scenario)
    {
        string work = Directory.CreateDirectory(Path.Combine(root, scenario.ToString())).FullName;
        string output = Path.Combine(work, "out"), map = Path.Combine(output, "unsafe.tsv");
        bool badXml = scenario == Scenario.BadVersion;
        string request = WriteRequest(scenario, output);
        string[] args = badXml
            ? ["--request", request]
            : [probe, "-r", support, "-o", output, "--token-map", map];
        var prior = DotNet(1, [oldCli, .. args]);
        Require(prior == DotNet(1, [newCli, .. args]) && prior.Output == "" && prior.Error.Length != 0,
            $"Changed CLI error for {scenario}");
        try
        {
            InHostCulture(() => DietRunner.Run(badXml ? DietRequest.Read(request) : Direct(output, map, scenario),
                null, TextWriter.Null, TextWriter.Null));
            throw new InvalidDataException($"Invalid input accepted for {scenario}");
        }
        catch (NotSupportedException ex)
        {
            Require(prior.Error == "ILDiet: error: " + ex.Message + Environment.NewLine,
                $"Unexpected rejection for {scenario}: {ex.Message}");
        }
        Require(!File.Exists(map) && !File.Exists(Path.Combine(output, "ildiet-result.xml")),
            $"Failed request published output for {scenario}");
    }

    private Snapshot Check(Scenario scenario, string label, string? cli)
    {
        string work = Directory.CreateDirectory(Path.Combine(root, scenario.ToString(), label)).FullName;
        string output = Path.Combine(work, "out");
        string map = Path.Combine(work, "tokens.tsv");
        string? result = label == "repeat" ? null : Path.Combine(work, "result.xml");
        string? requestPath = scenario is Scenario.Xml or Scenario.CopyAll ? WriteRequest(scenario, output) : null;
        DietResult? api = null;
        string log, error;
        if (cli != null)
        {
            var args = new List<string> { cli };
            if (requestPath != null) args.AddRange(["--request", requestPath]);
            else args.AddRange([probe, "-r", support, "-o", output]);
            if (scenario == Scenario.Budget) args.AddRange(["--work-budget", "1"]);
            if (scenario != Scenario.Direct) args.Add("--no-output-path");
            args.AddRange(["--token-map", map, "--result", result!]);
            (log, error) = DotNet(0, args.ToArray());
        }
        else
        {
            using var stdout = new StringWriter(CultureInfo.InvariantCulture);
            using var stderr = new StringWriter(CultureInfo.InvariantCulture);
            api = InHostCulture(() =>
            {
                // Copy-all is XML-only on the CLI. Exercise its typed equivalent directly.
                var request = scenario == Scenario.Xml ? DietRequest.Read(requestPath!) : Direct(output, map, scenario);
                request.TokenMap = map;
                request.ShowOutputPath = scenario == Scenario.Direct;
                string contract = request.GetContractDigest();
                var outcome = DietRunner.Run(request, result, stdout, stderr);
                Require(contract == outcome.Contract, $"Request contract changed in {work}");
                return outcome;
            });
            (log, error) = (stdout.ToString(), stderr.ToString());
        }

        File.WriteAllText(Path.Combine(work, "stdout.log"), log);
        Require(error == "" && log.Contains("ILDiet: counters ", StringComparison.Ordinal), $"Unexpected logs in {work}\n{error}");
        string suffix = " -> " + output + Environment.NewLine;
        Require(log.Contains(suffix, StringComparison.Ordinal) == (scenario == Scenario.Direct), $"Unexpected output path in {work}");
        string pointer = Path.Combine(output, "ildiet-result.xml");
        Require(result == null || Hash(pointer) == Hash(result), $"External v2 result differs from the published manifest in {work}");
        string text = File.ReadAllText(pointer);
        var xml = XElement.Parse(text, LoadOptions.PreserveWhitespace);
        Require(xml.Name == "ildietResult" && (string?)xml.Attribute("version") == "2", $"Invalid result in {work}");
        string fallback = scenario switch
        {
            Scenario.Budget => "budget", Scenario.CopyAll => "hot-update", _ => "none"
        };
        Require(xml.Elements("diagnostic").Count() == (scenario == Scenario.Xml ? 1 : 0),
            $"Unexpected diagnostics in {work}");
        Require(Attr(xml, "fallback") == fallback, $"Wrong fallback in {work}");
        string generation = Attr(xml, "generation");
        string contractId = Attr(xml, "contract");
        Require(generation.StartsWith("g-", StringComparison.Ordinal) && generation.Length == 18
            && generation.AsSpan(2).IndexOfAnyExcept("0123456789abcdef") < 0, $"Invalid generation in {work}");

        string folder = Path.Combine(output, generation);
        string app = Path.Combine(folder, "Probe.dll");
        string lib = Path.Combine(folder, "Support.dll");
        string descriptor = Path.Combine(folder, "preservation.xml");
        var reference = xml.Elements("reference").Single();
        string[] paths = [app, lib];
        Require(Attr(xml, "input") == app && Attr(xml, "preservation") == descriptor
            && Attr(reference, "path") == lib, $"Paths escaped their generation in {work}");
        var assemblies = xml.Elements("assembly").ToArray();
        Require(assemblies.Length == paths.Length, $"Missing assembly in {work}");
        for (int i = 0; i < paths.Length; i++)
        {
            string source = i == 0 ? probe : support;
            Require(Attr(assemblies[i], "name") == Path.GetFileNameWithoutExtension(source)
                && Attr(assemblies[i], "mode") == (fallback == "none" ? "rewritten" : "copied")
                && (Hash(paths[i]) == Hash(source)) == (fallback != "none"), $"Unexpected assembly in {work}");
        }
        var actions = File.ReadLines(map).Skip(1).Select(line => line.Split('\t')[6]).ToHashSet();
        Require(actions.SetEquals(fallback == "none" ? ["kept", "stub", "removed"] : ["copied"]), $"Wrong token actions in {work}");
        CheckExecution(app);
        if (api != null) CheckResult(api, text, xml, paths);

        // Only three absolute locations differ. Retain the generation, hashes, order,
        // counters, diagnostics, MVIDs and raw token mapping in the comparison.
        xml.SetAttributeValue("input", Path.GetRelativePath(output, app));
        xml.SetAttributeValue("preservation", Path.GetRelativePath(output, descriptor));
        reference.SetAttributeValue("path", Path.GetRelativePath(output, lib));
        string normalized = xml.ToString(SaveOptions.DisableFormatting);
        File.WriteAllText(Path.Combine(work, "normalized.xml"), normalized);
        return new Snapshot(normalized, Hash(map), Hash(app), Hash(lib),
            Hash(descriptor), generation, contractId, log.Replace(suffix, Environment.NewLine, StringComparison.Ordinal));
    }

    private static string Attr(XElement element, string name) =>
        element.Attribute(name)?.Value ?? throw new InvalidDataException($"Missing {element.Name}/@{name}");

    private static void CheckResult(DietResult result, string text, XElement xml, string[] paths)
    {
        Require(result.ManifestText == text && result.Input == Attr(xml, "input")
            && result.Preservation == Attr(xml, "preservation") && result.Generation == Attr(xml, "generation")
            && result.Contract == Attr(xml, "contract") && result.Fallback == Attr(xml, "fallback")
            && result.CutsValidated == (bool)xml.Attribute("cutsValidated")!
            && result.ConstructorRegistriesRewritten == (bool)xml.Attribute("constructorRegistriesRewritten")!,
            "Typed result header differs from v2 XML.");
        Require(result.Assemblies.Count == paths.Length, "Wrong number of typed assemblies.");
        int i = 0;
        foreach (var row in xml.Elements("assembly"))
        {
            var actual = result.Assemblies[i];
            Require(actual.Path == paths[i] && actual.Name == Attr(row, "name")
                && actual.Mode == Attr(row, "mode") && actual.Hash == Attr(row, "hash")
                && actual.RegistryRewritten == (bool)row.Attribute("registryRewritten")!,
                "Typed assembly differs from v2 XML.");
            i++;
        }
        var counters = xml.Elements("counters").Single().Attributes().ToArray();
        Require(counters.Length == result.Counters.Count && counters.All(a =>
            result.Counters.TryGetValue(a.Name.LocalName, out long value) && (long)a == value),
            "Typed counters differ from v2 XML.");
        var diagnostics = xml.Elements("diagnostic").Select(row =>
            new DietDiagnostic(Attr(row, "kind"), Attr(row, "scope"), Attr(row, "reason")));
        Require(result.Diagnostics.SequenceEqual(diagnostics), "Typed diagnostics differ from v2 XML.");
    }
}
