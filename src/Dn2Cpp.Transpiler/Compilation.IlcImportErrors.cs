using System.Reflection.Metadata;
using System.Text;
using System.Text.Json;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private enum IlcFailure { MissingMethodException, FileNotFoundException }

    private sealed record IlcImportError(IlcScanGraph.Node Node, IlcFailure Failure,
        string Assembly, int Operand, int Offset, string Reference);

    private Dictionary<MethodInfo, IlcImportError>? _ilcImportErrors;

    // ILScanner.CompileSingleMethod reimports TypeSystemThrowingILEmitter's
    // replacement body, and RyuJIT consults that error before compiling the
    // original IL. Do the same before any C++ body scan or sharing trial.
    private void BindIlcImportErrors()
    {
        if (_ilcGraph is null || _ilcImportErrors is not null) return;
        foreach (var (module, mvid) in _ilcModules)
        {
            foreach (var node in _ilcGraph.ForAssembly(mvid))
            {
                if (!node.Flags.Contains("scan-exception=", StringComparison.Ordinal)) continue;
                // Only an exact, validated application body can authorize this
                // decision. Metadata rows, shadows and synthetic methods cannot.
                if (node.Kind != "ScannedMethodNode" || node.Role != "body" || node.Mvid != mvid
                    || node.Token >> 24 != 6 || node.Assembly != module.AssemblyName
                    || node.HasFlag("synthetic") || node.HasFlag("abstract") || node.HasFlag("no-il")
                    || node.HasFlag("pinvoke") || node.Flags.Contains("signature-error=", StringComparison.Ordinal))
                    throw InvalidImport(node, "expected an application ScannedMethodNode with IL");

                string[] flags = node.Flags.Split(',').Where(f => f.StartsWith("scan-exception=", StringComparison.Ordinal)).ToArray();
                IlcFailure failure = flags switch
                {
                    ["scan-exception=MissingMethodException"] => IlcFailure.MissingMethodException,
                    ["scan-exception=FileNotFoundException"] => IlcFailure.FileNotFoundException,
                    _ => throw InvalidImport(node, "unsupported or conflicting import exception")
                };
                var handle = (MethodDefinitionHandle)SRME.EntityHandle(node.Token);
                if (!TryResolveIlcMethod(module, handle, node.Owner, node.Arguments, out var method, out var reason))
                    throw InvalidImport(node, "cannot resolve exact instantiation: " + reason);
                if (method.IsSynthetic || method.IsAbstract || method.Rva == 0 || method.PInvoke is not null
                    || method.Handle != handle || method.Module != module || IsCanonicalMethod(method)
                    || !IlcMethodMatches(method, node.Owner, node.Arguments))
                    throw InvalidImport(node, "not a matching, closed application method");

                var proof = VerifyIlcImport(module, method.Rva, node, failure)
                    ?? throw InvalidImport(node, "no matching unresolved MemberRef in the original input");
                if (!(_ilcImportErrors ??= new()).TryAdd(method, proof))
                    throw InvalidImport(node, "duplicate import exception for the same method");
                if (failure == IlcFailure.MissingMethodException)
                    RecordMissingInterfaceMethod(method, proof.Offset, proof.Reference);
                else
                    Console.Error.WriteLine($"dn2cpp: warning: {method.DeclaringClass.FullName}.{method.Name} will throw " +
                        $"FileNotFoundException on entry (IL_{proof.Offset:x4}, missing assembly '{proof.Assembly}')");
            }
        }
    }

    private static InvalidDataException InvalidImport(IlcScanGraph.Node node, string problem) =>
        new($"ILC import error at node {node.Id} ({node.Assembly}!{node.Token:x8}, {node.Flags}): {problem}.");

    // No resolution or reachability traversal here. Keep the original MemberRef
    // and offset as an independent witness. The first-mark graph alone cannot
    // retain a call edge for each use of a shared throwing helper.
    private IlcImportError? VerifyIlcImport(Module module, int rva, IlcScanGraph.Node node, IlcFailure failure)
    {
        var reader = module.Reader;
        var body = module.PE.GetMethodBody(rva);
        IlcImportError? result = null;
        foreach (var op in ILDecoder.Decode(body.GetILBytes()!.ToImmutableArrayCompat()))
        {
            if (op.OpCode is not (ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj or ILOpCode.Ldftn or ILOpCode.Ldvirtftn)
                || SRME.EntityHandle(op.Token).Kind != HandleKind.MemberReference)
                continue;
            var reference = (MemberReferenceHandle)SRME.EntityHandle(op.Token);
            var member = reader.GetMemberReference(reference);
            if (member.Parent.Kind != HandleKind.TypeReference || member.GetKind() != MemberReferenceKind.Method)
                continue;
            var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference) continue;
            string assembly = reader.GetString(reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name);
            string ns = reader.GetString(type.Namespace), name = reader.GetString(type.Name);
            string? witness = null;
            if (failure == IlcFailure.FileNotFoundException)
            {
                if (_ilcGraph!.HasManagedInput(assembly)
                    || Modules.Any(m => m.AssemblyName.Equals(assembly, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var sig = member.DecodeMethodSignature(RawSignatureProvider.Instance, null);
                string typeName = ns.Length > 0 ? ns + "." + name : name;
                witness = $"{sig.ReturnType} {typeName}.{reader.GetString(member.Name)}(" + string.Join(", ", sig.ParameterTypes) + ")";
            }
            else if (TypeIndex().TryGetValue((ns, name), out var definitions))
            {
                foreach (var (provider, owner) in definitions)
                {
                    if (provider == module || !UsesIlc(provider) || provider.AssemblyName != assembly
                        || !provider.Reader.GetTypeDefinition(owner).GetDeclaringType().IsNil)
                        continue;
                    witness = InterfaceMethodBinding.MissingOverload(reader, reference, provider.Reader, owner);
                    break;
                }
            }
            if (witness is null) continue;
            if (result is not null && (result.Assembly != assembly || failure == IlcFailure.MissingMethodException
                && result.Reference != witness))
                throw InvalidImport(node, "ambiguous unresolved MemberRefs");
            result ??= new IlcImportError(node, failure, assembly, op.Token, op.Offset, witness);
        }
        return result;
    }

    internal bool HasIlcImportErrors => _ilcImportErrors is not null;
    internal string? MissingIlcAssembly(MethodInfo method) =>
        _ilcImportErrors?.GetValueOrDefault(method) is { Failure: IlcFailure.FileNotFoundException } error
            ? error.Assembly : null;

    internal void WriteIlcImportErrors(string directory, bool details)
    {
        if (_ilcGraph is null || _ilcImportErrors is null) return;
        var rows = _ilcImportErrors.OrderBy(p => p.Value.Node.Id).Select(pair =>
        {
            var node = pair.Value.Node;
            return new
            {
                node = node.Id, assembly = node.Assembly, mvid = node.Mvid.ToString("D"),
                sha256 = _ilcGraph.ApplicationHash(node.Mvid),
                token = node.Token.ToString("x8"), method = node.Name, owner = node.Owner,
                arguments = node.Arguments, signature = node.Signature, body = pair.Key.CppName,
                exception = pair.Value.Failure.ToString(), ilOffset = pair.Value.Offset,
                operand = pair.Value.Operand.ToString("x8"), referenceAssembly = pair.Value.Assembly,
                reference = pair.Value.Reference
            };
        }).ToArray();
        var report = new { schema = 1, stage = "scan", runtime = IlcScanGraph.RuntimeRevision,
            action = "throw-on-entry", count = rows.Length, rows };
        File.WriteAllText(Path.Combine(directory, "ilc-import-errors.json"), JsonSerializer.Serialize(report,
            new JsonSerializerOptions { WriteIndented = true }) + "\n");
        if (!details) return;
        using var log = new StreamWriter(Path.Combine(directory, "ilc-import-errors.tsv"), false, new UTF8Encoding(false));
        log.WriteLine("node\tassembly\tmvid\tsha256\ttoken\tmethod\towner\targuments\tsignature\tbody\texception\tilOffset\toperand\treferenceAssembly\treference");
        static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "\\r");
        foreach (var row in rows)
            log.WriteLine($"{row.node}\t{Escape(row.assembly)}\t{row.mvid}\t{row.sha256}\t{row.token}\t{Escape(row.method)}"
                + $"\t{Escape(row.owner)}\t{Escape(row.arguments)}\t{Escape(row.signature)}\t{row.body}\t{row.exception}"
                + $"\t{row.ilOffset}\t{row.operand}\t{Escape(row.referenceAssembly)}\t{Escape(row.reference)}");
    }
}
