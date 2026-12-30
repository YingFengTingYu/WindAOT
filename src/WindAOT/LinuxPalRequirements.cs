using Dn2Cpp;

namespace WindAOT;

internal static class LinuxPalRequirements
{
    // Check only the functions reached by this image. The linker is the final
    // authority on relocations, symbol versions and transitive dependencies.
    internal static void Validate(string work, RuntimePack pack, Arguments options)
    {
        string[] imports = File.ReadAllLines(Path.Combine(work, "linux-pal-imports.txt"));
        string[] Family(string prefix) =>
            imports.Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        void Require(string library, string[] symbols)
        {
            if (symbols.Length == 0) return;
            string? file = pack.NativeLibraries.SingleOrDefault(f => Path.GetFileName(f) == library);
            if (file == null)
                throw new InvalidDataException($"The selected {pack.Rid} pack lacks {library} required by {symbols[0]}.");
            if (pack.External) ExternalLinuxPal.Check(file, options.Profile, symbols);
        }

        Require("libSystem.Native.a", Family("SystemNative_"));
        if (!options.InvariantGlobalization)
            Require("libSystem.Globalization.Native.a", Family("GlobalizationNative_"));

        string[] crypto = Family("CryptoNative_");
        if (crypto.Length == 0) return;
        if (options.Crypto == CryptoProvider.OpenSsl && pack.External)
            Require(RuntimePack.OpenSslLibrary, crypto);
        else if (options.Crypto == CryptoProvider.Platform && !BuiltinOnly(crypto))
            Require("libSystem.Security.Cryptography.Native.OpenSsl.a", crypto);
    }

    // Match runtime/cmake/dn2cpp_linux_pal.cmake against the very same file
    // shipped with the tool, including single-file and NativeAOT builds.
    private static bool BuiltinOnly(IEnumerable<string> imports)
    {
        var missing = new HashSet<string>(imports, StringComparer.Ordinal);
        using var stream = typeof(LinuxPalRequirements).Assembly.GetManifestResourceStream("WindAOT.Bcl.BuiltinCrypto")
            ?? throw new InvalidOperationException("Missing builtin Linux crypto PAL inventory.");
        using var source = new StreamReader(stream);
        while (source.ReadLine() is { } line)
        {
            int start = line.IndexOf(" CryptoNative_", StringComparison.Ordinal);
            if (start <= 0) continue;
            int end = line.IndexOf('(', start);
            if (end > start && line[..start].All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '_' or '*'))
                missing.Remove(line[(start + 1)..end]);
        }
        return missing.Count == 0;
    }
}
