using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;
using System.Reflection.PortableExecutable;

namespace Dn2Cpp;

internal readonly record struct StackTraceLocation(int Offset, string FileName, int Line)
{
    // ILDiet copies or rewrites assemblies into a separate generation. Only
    // the input PE identifies its symbols. A rewritten MethodDef must be
    // translated before it can index the original portable PDB.
    internal static Dictionary<MethodDefinitionHandle, StackTraceLocation[]>? Read(
        Module module, string path, IReadOnlyDictionary<int, int>? originalTokens)
    {
        try
        {
            using var input = new PEReader(File.OpenRead(path));
            if (!input.TryOpenAssociatedPortablePdb(path, File.OpenRead, out var symbols, out _) || symbols is null)
                return null;
            using (symbols)
            {
                var pdb = symbols.GetMetadataReader();
                var source = input.GetMetadataReader();
                var result = new Dictionary<MethodDefinitionHandle, StackTraceLocation[]>();
                var names = new Dictionary<DocumentHandle, string>();
                foreach (var method in module.Reader.MethodDefinitions)
                {
                    var original = method;
                    if (module.IsILDietRewritten)
                    {
                        if (originalTokens is null || !originalTokens.TryGetValue(SRME.GetToken(method), out int token))
                            continue;
                        original = (MethodDefinitionHandle)SRME.EntityHandle(token);
                    }
                    var info = pdb.GetMethodDebugInformation(original);
                    if (info.SequencePointsBlob.IsNil)
                        continue;
                    if (module.IsILDietRewritten)
                    {
                        int before = source.GetMethodDefinition(original).RelativeVirtualAddress;
                        int after = module.Reader.GetMethodDefinition(method).RelativeVirtualAddress;
                        if (before == 0 || after == 0 || !SameInstructions(
                                input.GetMethodBody(before), module.PE.GetMethodBody(after)))
                            continue;
                    }
                    var points = new List<StackTraceLocation>();
                    foreach (var point in info.GetSequencePoints())
                    {
                        if (point.IsHidden || point.Document.IsNil)
                            continue;
                        if (!names.TryGetValue(point.Document, out string? file))
                            names.Add(point.Document, file = pdb.GetString(pdb.GetDocument(point.Document).Name));
                        points.Add(new StackTraceLocation(point.Offset, file, point.StartLine));
                    }
                    if (points.Count != 0)
                        result.Add(method, points.ToArray());
                }
                return result;
            }
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            // Symbols are optional. Missing, malformed or stale PDBs provide no locations.
            return null;
        }
    }

    private static bool SameInstructions(MethodBodyBlock before, MethodBodyBlock after)
    {
        var a = before.GetILContent();
        var b = after.GetILContent();
        if (a.Length != b.Length) return false;
        if (a.AsSpan().SequenceEqual(b.AsSpan())) return true;
        // Token operands can change without invalidating the IL offsets.
        var left = ILDecoder.Decode(a);
        var right = ILDecoder.Decode(b);
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
            if (left[i].Offset != right[i].Offset || left[i].OpCode != right[i].OpCode)
                return false;
        return true;
    }
}
