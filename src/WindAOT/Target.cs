namespace WindAOT;

/// <summary>ABI of the generated program. Never query host word size to lay out target data.</summary>
internal sealed record Target(string Name, int PointerSize, int WideAlignment, bool BigEndian)
{
    internal int Bits => PointerSize * 8;
    internal string Endian => BigEndian ? "big" : "little";

    internal static Target Parse(string name) => name.ToLowerInvariant() switch
    {
        "x86" or "i686" => new("x86", 4, 4, false),
        "x64" or "x86_64" => new("x64", 8, 8, false),
        "arm32" => new("arm32", 4, 8, false),
        "arm64" => new("arm64", 8, 8, false),
        "ppc32" or "powerpc" => new("ppc32", 4, 8, true),
        "ppc64" => new("ppc64", 8, 8, true),
        "ppc64le" => new("ppc64le", 8, 8, false),
        "wasm32" => new("wasm32", 4, 8, false),
        _ => throw new Diagnostic($"Unknown target '{name}'. See --help.")
    };

    internal static int Align(int offset, int alignment) => checked((offset + alignment - 1) & -alignment);
}
