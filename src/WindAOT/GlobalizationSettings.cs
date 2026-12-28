using System.Text.Json;

namespace WindAOT;

internal readonly record struct GlobalizationSettings(
    bool Invariant, bool PredefinedOnly, string InvariantSource, string PredefinedSource)
{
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
    internal static GlobalizationSettings Resolve(string assembly, bool? invariant, bool? predefined)
    {
        string modeSource = invariant.HasValue ? "cli" : "default";
        string limitSource = predefined.HasValue ? "cli" : "default";
        if (!invariant.HasValue || !predefined.HasValue)
        {
            string file = Path.ChangeExtension(assembly, ".runtimeconfig.json");
            try
            {
                using var input = File.OpenRead(file);
                using var document = JsonDocument.Parse(input, new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
                if (Property(document.RootElement, "runtimeOptions") is { } runtime &&
                    Property(runtime, "configProperties") is { } properties)
                {
                    if (!invariant.HasValue && Property(properties, InvariantKey) is { } mode)
                    {
                        invariant = BooleanValue(InvariantKey, mode);
                        modeSource = "runtimeconfig";
                    }
                    if (!predefined.HasValue && Property(properties, PredefinedKey) is { } limit)
                    {
                        predefined = BooleanValue(PredefinedKey, limit);
                        limitSource = "runtimeconfig";
                    }
                }
            }
            catch (FileNotFoundException) { } // An input DLL can be distributed on its own.
            catch (JsonException error)
            {
                throw new InvalidDataException($"Invalid runtime configuration '{file}': {error.Message}", error);
            }
        }

        bool effective = invariant ?? false;
        return new(effective, predefined ?? effective, modeSource, limitSource);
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

    private static bool BooleanValue(string name, JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String when bool.TryParse(value.GetString(), out bool flag) => flag,
        _ => throw new JsonException($"Use true or false for '{name}'.")
    };
}
