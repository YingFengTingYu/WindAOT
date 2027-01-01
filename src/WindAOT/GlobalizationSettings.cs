using System.Text.Json;

namespace WindAOT;

internal readonly record struct FrameworkRequest(string Version, bool Exact)
{
    internal void Validate(string implementation)
    {
        if (!System.Version.TryParse(Version, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0 ||
            parsed.ToString() != Version || parsed > System.Version.Parse(implementation) || (Exact && Version != implementation))
            throw new InvalidDataException($"Microsoft.NETCore.App request '{Version}' conflicts with the selected runtime {implementation}.");
    }
}

internal readonly record struct GlobalizationSettings(
    string? InvariantText, string? PredefinedText, string InvariantSource, string PredefinedSource)
{
    internal bool Invariant => InvariantText is { } mode && bool.Parse(mode);
    internal bool PredefinedOnly => PredefinedText is { } limit ? bool.Parse(limit) : Invariant;

    private const string InvariantKey = "System.Globalization.Invariant";
    private const string PredefinedKey = "System.Globalization.PredefinedCulturesOnly";

    internal static bool CommandLine(string flag, string text, bool? previous)
    {
        if (previous.HasValue) throw new ArgumentException($"Duplicate option '{flag}'.");
        if (!bool.TryParse(text, out bool value)) throw new ArgumentException($"Use {flag} true or false.");
        return value;
    }

    // Resolve each switch from the target application. The tool's own runtime
    // config and the host environment must never become target defaults.
    internal static GlobalizationSettings Resolve(string assembly, bool? invariant, bool? predefined,
        out FrameworkRequest? requestedFramework, Dictionary<string, string> runtimeProperties)
    {
        requestedFramework = null;
        static string? Canonical(bool? flag) => flag switch { true => "true", false => "false", null => null };
        string? modeText = Canonical(invariant), limitText = Canonical(predefined);
        string modeSource = invariant.HasValue ? "cli" : "default";
        string limitSource = predefined.HasValue ? "cli" : "default";
        // Explicit switches override only the corresponding properties. Always
        // check the framework request, even with both switches on the CLI.
        string file = Path.ChangeExtension(assembly, ".runtimeconfig.json");
        try
        {
            using var input = File.OpenRead(file);
            using var document = JsonDocument.Parse(input, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            if (Property(document.RootElement, "runtimeOptions") is { } runtime)
            {
                requestedFramework = ReadRequest(runtime);
                if (Property(runtime, "configProperties") is { } properties)
                {
                    void NativeSwitch(string name)
                    {
                        if (Property(properties, name) is not { } element) return;
                        string value = BooleanText(name, element);
                        if (runtimeProperties.TryGetValue(name, out var existing)
                            && (!bool.TryParse(existing, out bool old) || old != bool.Parse(value)))
                            throw new JsonException($"'{name}' conflicts with the SDK capture.");
                        runtimeProperties[name] = value;
                    }
                    NativeSwitch(Dn2Cpp.FeatureGuardMetadata.StackTraceSwitch);
                    NativeSwitch(Dn2Cpp.FeatureGuardMetadata.ResourceKeysSwitch);
                    NativeSwitch(Dn2Cpp.FeatureGuardMetadata.StartupHookSwitch);
                    // Hostfxr supplies application configProperties through AppContext.
                    // Preserve the actual application data, not the build host's own
                    // configuration. SDK captures, target RID, and globalization
                    // overrides keep their existing authority.
                    var seenProperties = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var pair in properties.EnumerateObject())
                    {
                        if (!seenProperties.Add(pair.Name))
                            throw new JsonException($"Duplicate property '{pair.Name}'.");
                        if (pair.Name is InvariantKey or PredefinedKey or "RUNTIME_IDENTIFIER")
                            continue;
                        if (pair.Value.ValueKind == JsonValueKind.String)
                            runtimeProperties.TryAdd(pair.Name, pair.Value.GetString()!);
                        else
                            runtimeProperties.TryAdd(pair.Name, JsonSerializer.Serialize(pair.Value));
                    }
                    if (!invariant.HasValue && Property(properties, InvariantKey) is { } mode)
                    {
                        modeText = BooleanText(InvariantKey, mode);
                        modeSource = "runtimeconfig";
                    }
                    if (!predefined.HasValue && Property(properties, PredefinedKey) is { } limit)
                    {
                        limitText = BooleanText(PredefinedKey, limit);
                        limitSource = "runtimeconfig";
                    }
                }
            }
        }
        catch (FileNotFoundException) { } // An input DLL can be distributed on its own.
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException($"Invalid runtime configuration '{file}': {error.Message}", error);
        }

        return new(modeText, limitText, modeSource, limitSource);
    }

    // The tool compiles against one implementation. A self-contained image or
    // an exact request cannot roll forward. A framework-dependent 11.0.0 is a
    // minimum. Older TFM inputs can still be retargeted, with a visible notice.
    internal static FrameworkRequest? ReadRequest(JsonElement options)
    {
        FrameworkRequest? requested = null;
        void Check(JsonElement entry, bool exact)
        {
            if (Property(entry, "name")?.GetString() != "Microsoft.NETCore.App") return;
            if (requested != null) throw new JsonException("Duplicate Microsoft.NETCore.App framework.");
            string version = Property(entry, "version")?.GetString() ?? throw new JsonException("Missing Microsoft.NETCore.App version.");
            string? policy = (Property(entry, "rollForward") ?? Property(options, "rollForward"))?.GetString();
            exact |= string.Equals(policy, "Disable", StringComparison.OrdinalIgnoreCase)
                || (Property(entry, "applyPatches") ?? Property(options, "applyPatches"))?.GetBoolean() == false;
            requested = new FrameworkRequest(version, exact);
        }
        if (Property(options, "framework") is { } single) Check(single, false);
        foreach (string key in new[] { "frameworks", "includedFrameworks" })
        {
            if (Property(options, key) is not { } list) continue;
            if (list.ValueKind != JsonValueKind.Array) throw new JsonException($"Expected array '{key}'.");
            foreach (var entry in list.EnumerateArray()) Check(entry, key == "includedFrameworks");
        }
        return requested;
    }

    // A duplicate key on a path being read is ambiguous. Ignore unrelated
    // settings, including values already superseded by explicit CLI switches.
    private static JsonElement? Property(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object)
            throw new JsonException($"Expected a JSON object containing '{name}'.");
        JsonElement? result = null;
        foreach (var property in parent.EnumerateObject())
        {
            if (!property.NameEquals(name)) continue;
            if (result.HasValue) throw new JsonException($"Duplicate property '{name}'.");
            result = property.Value;
        }
        return result;
    }

    // AppContext.GetData preserves a string property's spelling and whitespace.
    private static string BooleanText(string name, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.String when value.GetString() is { } text && bool.TryParse(text, out _) => text,
        _ => throw new JsonException($"Use true or false for '{name}'.")
    };
}
