using System.Text.Json;

namespace WindAOT;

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
    internal static GlobalizationSettings Resolve(string assembly, bool? invariant, bool? predefined)
    {
        static string? Canonical(bool? flag) => flag switch { true => "true", false => "false", null => null };
        string? modeText = Canonical(invariant), limitText = Canonical(predefined);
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
            catch (FileNotFoundException) { } // An input DLL can be distributed on its own.
            catch (JsonException error)
            {
                throw new InvalidDataException($"Invalid runtime configuration '{file}': {error.Message}", error);
            }
        }

        return new(modeText, limitText, modeSource, limitSource);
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
