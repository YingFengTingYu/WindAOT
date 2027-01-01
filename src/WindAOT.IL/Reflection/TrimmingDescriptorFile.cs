using System.Security.Cryptography;

namespace Dn2Cpp;

/// <summary>One external ILLink descriptor. The hash and selectors use the same bytes.</summary>
public sealed class TrimmingDescriptorFile
{
    internal string Origin { get; }
    internal LinkNode Document { get; }
    internal bool SuppressMissingTypeWarnings { get; init; }
    public string FileName => Path.GetFileName(Origin);
    public string Sha256 { get; }

    public TrimmingDescriptorFile(string path)
    {
        Origin = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(Origin);
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var reader = new StreamReader(new MemoryStream(bytes));
        Document = LinkXml.Parse(Origin, reader, maxDepth: 32);
    }
}
