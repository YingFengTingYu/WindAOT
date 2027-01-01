using System.Text.Json;
using Dn2Cpp;

namespace WindAOT;

internal static class Inspection
{
    private sealed record Module(string Name, string Version, string Mvid, string[] References)
    {
        public int SuccessfulBodies { get; set; }
        public int BodiesWithIL { get; set; }
        public int RuntimeTypes { get; set; }
    }

    // The full reference graph can contain hundreds of thousands of bodies.
    // Stream the tables without keeping the transpilations alive a second time.
    internal static void Write(string folder, Inputs inputs, Arguments options, string? runtimePackVersion, bool passed,
        IReadOnlyDictionary<string, string> counts)
    {
        IEnumerable<string[]> Rows(string name) =>
            File.ReadLines(Path.Combine(folder, "s0-" + name + ".tsv")).Skip(1).Select(line => line.Split('\t'));
        var modules = Rows("assemblies")
            .Select(r => new Module(r[0], r[1], r[2], r[3].Split(',', StringSplitOptions.RemoveEmptyEntries)))
            .ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var row in Rows("bodies"))
        {
            var module = modules[row[0]];
            module.SuccessfulBodies++;
            if (row[4] == "1") module.BodiesWithIL++;
        }
        foreach (var row in Rows("runtime-types")) modules[row[0]].RuntimeTypes++;
        var calls = new Dictionary<(string Kind, string Owner, string Member), int>();
        foreach (var row in Rows("boundaries"))
        {
            var key = (row[0], row[1], row[2]);
            calls[key] = calls.GetValueOrDefault(key) + 1;
        }
        string nativeImports = Path.Combine(folder, "s0-bounded-imports.tsv");
        string reflection = Path.Combine(folder, "reflection-unrecognized.tsv");
        var dependencies = File.ReadLines(Path.Combine(folder, "s0-dependencies.tsv"))
            .Select(line => line.Split('\t')).ToDictionary(row => row[0], row => long.Parse(row[1]));

        using var stream = File.Create(Path.Combine(folder, "summary.json"));
        using var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteNumber("schema", 1);
        json.WriteString("tool", Program.Version);
        json.WriteString("framework", runtimePackVersion ?? "unknown");
        ReportJson.Target(json, options.Profile);
        json.WriteBoolean("ilDiet", options.Trim);
        json.WriteString("httpTransport", options.FrameworkHttp ? "framework" : "portable");
        ReportJson.Reflection(json, options);
        ReportJson.TargetOptions(json, options);
        json.WriteBoolean("passedStaticAnalysis", passed);
        json.WriteStartObject("measurement");
        foreach (var (name, value) in counts) json.WriteString(name, value);
        json.WriteEndObject();
        json.WriteStartObject("dependencies");
        foreach (var (name, count) in dependencies) json.WriteNumber(name, count);
        json.WriteEndObject();
        ReportJson.Assemblies(json, inputs, inspection: true);
        json.WriteStartArray("modules");
        foreach (var module in modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            json.WriteStartObject();
            json.WriteString("name", module.Name);
            json.WriteString("version", module.Version);
            json.WriteString("mvid", module.Mvid);
            ReportJson.Strings(json, "references", module.References);
            json.WriteNumber("successfulBodies", module.SuccessfulBodies);
            json.WriteNumber("bodiesWithIL", module.BodiesWithIL);
            json.WriteNumber("runtimeTypes", module.RuntimeTypes);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteStartObject("distinctBoundaries");
        foreach (var group in calls.Keys.GroupBy(k => k.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
            json.WriteNumber(group.Key, group.Count());
        json.WriteEndObject();
        json.WriteStartArray("defaultReturns");
        foreach (var (key, count) in calls.Where(p => p.Key.Kind == "bounded-default")
            .OrderBy(p => p.Key.Owner, StringComparer.Ordinal).ThenBy(p => p.Key.Member, StringComparer.Ordinal))
        {
            json.WriteStartObject();
            json.WriteString("owner", key.Owner);
            json.WriteString("member", key.Member);
            json.WriteNumber("callerCount", count);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteStartArray("boundedImports");
        if (File.Exists(nativeImports))
        {
            foreach (string line in File.ReadLines(nativeImports))
            {
                if (line.Length == 0) continue;
                var row = line.Split('\t');
                json.WriteStartObject();
                json.WriteString("library", row[0]);
                json.WriteString("symbol", row[1]);
                json.WriteString("caller", row[2]);
                json.WriteString("behavior", row[3]);
                json.WriteEndObject();
            }
        }
        json.WriteEndArray();
        if (File.Exists(reflection)) json.WriteNumber("unrecognizedReflectionSites", File.ReadLines(reflection).Count());
        else json.WriteNull("unrecognizedReflectionSites");
        json.WriteEndObject();
    }
}

internal static class ReportJson
{
    internal static void Target(Utf8JsonWriter json, Dn2Cpp.TargetProfile profile)
    {
        json.WriteString("platform", profile.Platform);
        json.WriteString("target", profile.Architecture);
        json.WriteStartObject("targetProfile");
        json.WriteString("abi", profile.Abi);
        json.WriteString("dataModel", profile.DataModel);
        json.WriteString("libc", profile.Libc);
        json.WriteNumber("architectureCode", profile.ArchitectureCode);
        if (profile.CLongBits is int cLong) json.WriteNumber("cLongBits", cLong);
        if (profile.NFloatBits is int nfloat) json.WriteNumber("nFloatBits", nfloat);
        json.WriteString("runtimeIdentifier", profile.ImplementationIdentifier);
        if (profile.PointerBits is int bits) json.WriteNumber("pointerBits", bits);
        else json.WriteNull("pointerBits");
        json.WriteString("byteOrder", profile.Endian switch
        {
            Dn2Cpp.ByteOrder.Little => "little", Dn2Cpp.ByteOrder.Big => "big", _ => "toolchain"
        });
        json.WriteString("instructionSet", profile.InstructionSet);
        json.WriteString("baseline", profile.BaselineKind);
        json.WriteString("minOS", profile.MinOS);
        if (profile.Apple is { } apple)
        {
            json.WriteString("sdk", apple.Sdk);
            json.WriteString("sdkName", apple.SdkName);
            json.WriteString("sdkVersion", apple.SdkVersion);
            json.WriteString("cmakeSystem", apple.CMakeSystem);
            json.WriteString("nativeArchitecture", apple.NativeArchitecture);
            json.WriteBoolean("simulator", apple.Simulator);
            json.WriteNumber("machPlatform", apple.MachPlatform);
        }
        if (profile.Windows is { } windows)
        {
            json.WriteString("appModel", windows.Model);
            json.WriteString("windowsSdk", windows.Sdk);
            json.WriteString("windowsToolset", windows.Toolset);
            json.WriteString("deviceFamily", windows.DeviceFamily);
            json.WriteString("device", windows.Device);
            json.WriteString("subsystemVersion", windows.Subsystem);
            json.WriteString("package", windows.Package);
        }
        json.WriteBoolean("experimental", profile.Experimental);
        json.WriteEndObject();
    }

    internal static void Strings(Utf8JsonWriter json, string name, IEnumerable<string> values)
    {
        json.WriteStartArray(name);
        foreach (string value in values) json.WriteStringValue(value);
        json.WriteEndArray();
    }

    internal static void Reflection(Utf8JsonWriter json, Arguments options)
    {
        Strings(json, "reflectionRoots", options.ReflectionRoots);
        if (options.TrimmerRootDescriptors.Count != 0)
        {
            json.WriteStartArray("trimmerRootDescriptors");
            foreach (var file in options.TrimmerRootDescriptors)
            {
                json.WriteStartObject();
                json.WriteString("name", file.FileName);
                json.WriteString("sha256", file.Sha256);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        json.WriteStartArray("runtimeDirectives");
        foreach (var file in options.RuntimeDirectives)
        {
            json.WriteStartObject();
            json.WriteString("name", file.FileName);
            json.WriteString("sha256", file.Sha256);
            json.WriteNumber("assemblies", file.AssemblyCount);
            json.WriteNumber("types", file.TypeCount);
            json.WriteNumber("methods", file.MethodCount);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        json.WriteString("reflectionTrimLevel", options.ReflectionPolicy.ToString().ToLowerInvariant());
        json.WriteString("reflectionDiscovery", options.DiscoverRetainedMembers ? "retained" : "strict");
        json.WriteString("reflectionMembers", options.ReflectionMembers.ToString().ToLowerInvariant());
        if (options.Substitutions.Count != 0)
        {
            json.WriteStartArray("substitutions");
            foreach (var file in options.Substitutions)
            {
                json.WriteStartObject();
                json.WriteString("name", file.FileName);
                json.WriteString("sha256", file.Sha256);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        json.WriteBoolean("preinitializeStatics", options.PreinitializeStatics);
        json.WriteBoolean("compactConsole", options.CompactConsole);
        json.WriteBoolean("compactTypeof", options.CompactTypeof);
        if (options.FeatureSwitches.Count != 0)
        {
            json.WriteStartObject("featureSwitches");
            foreach (var (name, value) in options.FeatureSwitches.OrderBy(kv => kv.Key, StringComparer.Ordinal))
                json.WriteBoolean(name, value);
            json.WriteEndObject();
        }
    }

    internal static void TargetOptions(Utf8JsonWriter json, Arguments options)
    {
        options.WindowsApp?.Describe(json);
        options.Apple?.Describe(json);
        if (options.UnmanagedEntryPointAssemblies.Count != 0)
            Strings(json, "unmanagedEntryPointAssemblies", options.UnmanagedEntryPointAssemblies);
        if (options.CustomNativeMain != null) json.WriteString("customNativeMain", options.CustomNativeMain);
        if (options.MethodOrder is { } order)
        {
            json.WriteStartObject("methodOrder");
            json.WriteString("name", order.FileName);
            json.WriteString("sha256", order.Sha256);
            json.WriteNumber("symbols", order.SymbolCount);
            json.WriteEndObject();
        }
        if (options.WindowsDll) json.WriteString("nativeLib", "Shared");
        if (options.RequestedFramework is { } requested) json.WriteString("requestedFramework", requested.Version);
        if (options.Platform == "windows" && options.WindowsApp == null)
            json.WriteBoolean("startupHookSupport", options.StartupHookSupport);
        json.WriteBoolean("invariantGlobalization", options.InvariantGlobalization);
        json.WriteBoolean("stackTraceSupport", options.StackTraceSupport);
        json.WriteBoolean("stackTraceLineNumbers", options.StackTraceSupport && options.StackTraceLineNumbers);
        json.WriteBoolean("useSystemResourceKeys", options.UseSystemResourceKeys);
        // Record the target decision even when no switch was specified. The
        // framework route and the native SYSTEM setting describe the same choice.
        var route = options.Tls;
        string managed = route.ToString().ToLowerInvariant();
        json.WriteString("cryptoBackend", options.CryptoBackend.ToLowerInvariant());
        json.WriteStartObject("cryptoPolicy");
        json.WriteString("provider", options.Crypto.ToString().ToLowerInvariant());
        json.WriteString("chainPal", managed);
        json.WriteString("sslStreamPal", managed);
        json.WriteString("nativeTls", route.NativeTls().ToLowerInvariant());
        json.WriteEndObject();
        json.WriteBoolean("predefinedCulturesOnly", options.PredefinedCulturesOnly);
        json.WriteString("invariantGlobalizationSource", options.InvariantGlobalizationSource);
        json.WriteString("predefinedCulturesOnlySource", options.PredefinedCulturesOnlySource);
    }

    // The inspection schema uses camelCase. The project manifest preserves CLR member names.
    internal static void Assemblies(Utf8JsonWriter json, Inputs inputs, bool inspection)
    {
        if (inputs.Framework is { } pack)
        {
            json.WriteStartObject("runtimePack");
            json.WriteString("rid", pack.Rid);
            json.WriteString("version", pack.Version);
            json.WriteString("flavor", pack.Flavor);
            json.WriteNumber("availableAssemblies", pack.Assemblies.Count);
            json.WriteString("origin", pack.Origin);
            json.WriteString("baseVersion", pack.BaseVersion);
            if (pack.External) json.WriteString("source", pack.ExternalSource);
            else
            {
                json.WriteString("runtimeCommit", RuntimeBaseline.RuntimeCommit);
                json.WriteString("vmrCommit", RuntimeBaseline.VmrCommit);
            }
            if (pack.ManifestSha256 is { } manifest) json.WriteString("manifestSha256", manifest);
            json.WriteString("contract", RuntimeBaseline.Contract);
            json.WriteString("managedSha256", pack.ManagedSha256);
            json.WriteString("coreLibSha256", pack.CoreLibSha256);
            if (pack.Rid.StartsWith("osx-", StringComparison.Ordinal) ||
                pack.Rid.StartsWith("ios-", StringComparison.Ordinal) || pack.Rid.StartsWith("iossimulator-", StringComparison.Ordinal))
            {
                json.WriteString("palMode", "bundled");
                json.WritePropertyName("palSha256");
                pack.WritePalHashes(json);
            }
            if (pack.Rid.StartsWith("linux-", StringComparison.Ordinal))
            {
                json.WriteString("palMode", pack.LinuxPalMode);
                if (pack.OpenSslLibrarySha256 is { } sha) json.WriteString("openSslLibrarySha256", sha);
                if (pack.LinuxPalMode != "builtin")
                {
                    json.WritePropertyName("palSha256");
                    pack.WritePalHashes(json);
                }
            }
            json.WriteEndObject();
        }
        json.WriteStartArray(inspection ? "inputs" : "assemblies");
        foreach (var image in inputs.Libraries.Prepend(inputs.Main))
        {
            json.WriteStartObject();
            json.WriteString(inspection ? "name" : "Name", image.Name);
            json.WriteString(inspection ? "mvid" : "Mvid", image.Mvid);
            json.WriteString(inspection ? "sha256" : "Sha256", image.Sha256);
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
