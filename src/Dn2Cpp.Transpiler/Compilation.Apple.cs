namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // CoreCLR imports use the lib prefix, NativeAOT imports can omit it.
    // The compiler consumes the selected BCL and links the static NativeAOT PAL.
    private static string? ApplePalModule(string name) => name switch
    {
        "libSystem.Native" or "System.Native" => "libSystem.Native",
        "libSystem.Globalization.Native" or "System.Globalization.Native" => "libSystem.Globalization.Native",
        "libSystem.Security.Cryptography.Native.Apple" or "System.Security.Cryptography.Native.Apple"
            => "libSystem.Security.Cryptography.Native.Apple",
        "libSystem.Net.Security.Native" or "System.Net.Security.Native" => "libSystem.Net.Security.Native",
        _ => null
    };

    private static string? AppleFramework(string path)
    {
        const string prefix = "/System/Library/Frameworks/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return null;
        string name = Path.GetFileName(path);
        return path == prefix + name + ".framework/" + name && CppEmitter.IsBareCIdentifier(name) ? name : null;
    }

    internal string[]? AppleExports { get; set; }
    internal SortedDictionary<int, string> AppleMethodOrder { get; } = new();

    // The .NET 11 random adapter has a fixed C ABI. An application-defined
    // import of the same symbol must still require the real PAL.
    private static bool CanAdaptAppleRandom(MethodInfo method)
    {
        if (method.Module is not { IsTargetFramework: true, AssemblyName: "System.Security.Cryptography" } ||
            method.Module.Reader.GetAssemblyDefinition().Version.Major != 11 ||
            method.PInvoke is not { PreserveSig: true } import)
            return false;
        var (result, args) = import.NativeSignature(method.Signature);
        return result == "int32_t" && args is ["void*", "int32_t", "void*"];
    }

    internal void WriteAppleImports(string directory)
    {
        if (!TargetsApple) return;
        var imports = new HashSet<string>(StringComparer.Ordinal);
        var frameworks = new HashSet<string>(StringComparer.Ordinal);
        bool? adaptRandom = null;
        foreach (var method in PInvokeCalls)
        {
            var import = method.PInvoke!;
            if (ApplePalModule(import.ModuleName) is { } module)
            {
                if (!CppEmitter.IsBareCIdentifier(import.EntryPoint))
                    throw new InvalidDataException($"Invalid Apple PAL symbol in {module}.");
                imports.Add(module + "\t" + import.EntryPoint);
                if (module == "libSystem.Security.Cryptography.Native.Apple" &&
                    import.EntryPoint == "AppleCryptoNative_GetRandomBytes")
                    adaptRandom = adaptRandom != false && CanAdaptAppleRandom(method);
            }
            else if (AppleFramework(import.ModuleName) is { } framework)
                frameworks.Add(framework);
        }
        // The macOS host restores the terminal on exit when the managed
        // program initializes it. Include that native call in pack validation.
        if (_targetOS == "osx" && imports.Contains("libSystem.Native\tSystemNative_InitializeTerminalAndSignalHandling"))
            imports.Add("libSystem.Native\tSystemNative_UninitializeTerminal");
        if (NeedsCalendarIcuProbe || PInvokeCalls.Any(IsOptionalCalendarImport))
            imports.Add("libSystem.Globalization.Native\tGlobalizationNative_LoadICU");
        // Projected CultureInfo and string operations also call this PAL from
        // the C++ runtime. CoreLib's managed P/Invoke list cannot see them.
        if (!InvariantGlobalization)
        {
            string[] localeImports = _targetOS != "osx"
                ? ["IsPredefinedLocaleNative", "GetLocaleInfoStringNative", "ChangeCaseInvariantNative",
                   "CompareStringNative", "GetSortKeyNative"]
                : ["LoadICU", "GetLocaleName", "IsPredefinedLocale", "GetLocaleInfoString", "ChangeCaseInvariant",
                   "GetSortHandle", "CloseSortHandle", "CompareString", "GetSortKey"];
            foreach (string symbol in localeImports)
                imports.Add("libSystem.Globalization.Native\tGlobalizationNative_" + symbol);
        }
        File.WriteAllLines(Path.Combine(directory, "apple-pal-imports.txt"), imports.Order(StringComparer.Ordinal));
        File.WriteAllLines(Path.Combine(directory, "apple-pal-adapters.txt"),
            adaptRandom == true ? ["AppleCryptoNative_GetRandomBytes"] : Array.Empty<string>());
        File.WriteAllLines(Path.Combine(directory, "apple-frameworks.txt"), frameworks.Order(StringComparer.Ordinal));
        if (AppleExports != null)
            File.WriteAllLines(Path.Combine(directory, "apple-exports.txt"), AppleExports);
        if (AppleMethodOrder.Count != 0)
            File.WriteAllLines(Path.Combine(directory, "apple-order.txt"), AppleMethodOrder.Values);
    }
}
