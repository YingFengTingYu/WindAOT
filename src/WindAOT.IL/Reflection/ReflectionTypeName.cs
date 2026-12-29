using System.Reflection.Metadata;

namespace Dn2Cpp;

/// <summary>A type name with no assembly-loading side effects. ILC uses the same
/// System.Reflection.Metadata parser for serialized names and reflection dataflow.
/// ILDiet and the C++ scanner resolve this shape against their own modules.</summary>
internal sealed class ReflectionTypeName
{
    public const int SZArray = -1;
    public const int ByRef = -2;
    public const int Pointer = -3;

    // A string can come from user IL. Bound work even for deeply nested or
    // artificially wide type specifications, without limiting ordinary tuples
    // to TypeName's default node count.
    private static readonly TypeNameParseOptions Options = new() { MaxNodes = 1024 };

    public string TopLevelName { get; }
    public string[] NestedNames { get; }
    public ReflectionTypeName[] GenericArguments { get; }
    public int[] Modifiers { get; }
    public string? AssemblySimpleName { get; }
    public string DefinitionName { get; }

    // DAM on a string requires qualification of each generic argument too.
    public bool IsAssemblyQualified => AssemblySimpleName is not null
        && GenericArguments.All(static argument => argument.IsAssemblyQualified);

    public static ReflectionTypeName? Parse(string text) =>
        TypeName.TryParse(text.AsSpan(), out var parsed, Options) ? new(parsed) : null;

    private ReflectionTypeName(TypeName parsed)
    {
        AssemblySimpleName = parsed.AssemblyName?.Name;
        List<int>? modifiers = null;
        while (parsed.IsArray || parsed.IsByRef || parsed.IsPointer)
        {
            (modifiers ??= []).Add(parsed.IsPointer ? Pointer : parsed.IsByRef ? ByRef
                : parsed.IsSZArray ? SZArray : parsed.GetArrayRank());
            parsed = parsed.GetElementType();
        }
        modifiers?.Reverse();
        Modifiers = modifiers?.ToArray() ?? [];

        if (parsed.IsConstructedGenericType)
        {
            var arguments = parsed.GetGenericArguments();
            GenericArguments = new ReflectionTypeName[arguments.Length];
            for (int i = 0; i < arguments.Length; i++)
                GenericArguments[i] = new(arguments[i]);
            parsed = parsed.GetGenericTypeDefinition();
        }
        else
            GenericArguments = [];

        // Split on actual declaring types before unescaping. A literal '+'
        // in a metadata identifier must not introduce a nesting level.
        List<string>? nested = null;
        while (parsed.IsNested)
        {
            (nested ??= []).Add(TypeName.Unescape(parsed.Name));
            parsed = parsed.DeclaringType;
        }
        nested?.Reverse();
        NestedNames = nested?.ToArray() ?? [];
        TopLevelName = TypeName.Unescape(parsed.FullName);
        DefinitionName = NestedNames.Length == 0 ? TopLevelName : TopLevelName + "+" + string.Join('+', NestedNames);
    }

    // DynamicDependency resolves the definition of the innermost element
    // (ILC Linkerify, ILLink Resolve). Keep the parsed scope and name segments
    // so escaped delimiters and nested types never need a text round trip.
    public ReflectionTypeName GetTypeDefinition() =>
        Modifiers.Length == 0 && GenericArguments.Length == 0 ? this : new(this);

    private ReflectionTypeName(ReflectionTypeName source)
    {
        AssemblySimpleName = source.AssemblySimpleName;
        TopLevelName = source.TopLevelName;
        NestedNames = source.NestedNames;
        DefinitionName = source.DefinitionName;
        Modifiers = [];
        GenericArguments = [];
    }
}
