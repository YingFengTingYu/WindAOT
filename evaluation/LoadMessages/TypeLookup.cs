using System.Diagnostics.CodeAnalysis;
using System.Reflection;

internal static class TypeLookup
{
    internal static void Run(bool verbatim)
    {
        var inner = new Exception("inner");
        Report("type-default", new TypeLoadException(), verbatim);
        Report("type-null", new TypeLoadException(null), verbatim);
        Report("type-empty", new TypeLoadException(""), verbatim);
        Report("type-custom", new TypeLoadException("explicit", inner), verbatim);
        Report("type-inner", new TypeLoadException(null, inner), verbatim);

        const string missing = "Missing.类型{0}";
        Assembly app = typeof(TypeLookup).Assembly;
        Lookup("type", missing, verbatim);
        Lookup("qualified", missing + ", " + app.FullName, verbatim);
        Lookup("assembly", missing, verbatim, app);
        Lookup("core", missing, verbatim, typeof(string).Assembly);
        Lookup("array", missing + "[]", verbatim);
        Lookup("nested", "System.String+Missing+Inner", verbatim);
        Lookup("generic", typeof(List<>).FullName + "[Missing.Argument]", verbatim);
        Lookup("unknown-assembly", "Missing.Type, Missing.Assembly", verbatim);
        Lookup("empty-name", "", verbatim);
        Lookup("assembly-empty", "", verbatim, app, false);
        Lookup("assembly-null", null, verbatim, app, false);
        Lookup("miss", missing, verbatim, app, false);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "These lookups intentionally fail.")]
    [UnconditionalSuppressMessage("Trimming", "IL2057", Justification = "These lookups intentionally fail.")]
    private static void Lookup(string tag, string? name, bool verbatim,
        Assembly? assembly = null, bool throwOnError = true)
    {
        try
        {
            Type? type = assembly == null
                ? Type.GetType(name!, throwOnError)
                : assembly.GetType(name!, throwOnError);
            Console.WriteLine($"{tag} {type?.FullName ?? "<null>"}");
        }
        catch (Exception error) when (error is TypeLoadException or ArgumentException or FileNotFoundException)
        {
            Report(tag, error, verbatim);
        }
    }

    private static void Report(string tag, Exception error, bool verbatim)
    {
        string? name = error switch
        {
            TypeLoadException load => load.TypeName,
            ArgumentException argument => argument.ParamName,
            _ => null
        };
        // NativeAOT formats missing nested types and assemblies differently from CoreCLR.
        string text = verbatim ? error.Message : "<generated>";
        Console.WriteLine($"{tag} {error.GetType().Name} {error.HResult:X8} {name} {error.InnerException?.Message} {text}");
    }
}
