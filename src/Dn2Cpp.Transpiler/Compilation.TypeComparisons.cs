using System.Reflection.Metadata;
using ILCompiler;
using Internal.IL;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // NativeAOT ILImporter.Scanner.ImportLdToken uses NecessaryTypeHandle
    // instead of MetadataTypeHandle for a type equality operand. A local
    // class already has a stable identity in the application layout. The
    // comparison need not add it to the reflection name registry.
    private readonly Dictionary<(MethodInfo, int), ClassInfo> _comparisonHandles = new();
    private readonly Dictionary<ClassInfo, HashSet<MethodInfo>> _conditionalTypeComparisons = new();
    private HashSet<TypeDefinitionHandle>? _signatureDefinitions;

    internal ClassInfo? ComparisonHandle(MethodInfo method, int conversionOffset) =>
        _comparisonHandles.GetValueOrDefault((method, conversionOffset));

    internal void ScanTypeComparisons(MethodInfo caller, List<Instruction> code, MethodBodyBlock body,
        Func<int, TypeIdentityCall> classify, Action<int, int> deferEqual)
    {
        if (Phase != EmitPhase.Discovery || _dependencyGraph.ActiveImporter != caller
            || _hotUpdatePosture || ReflectionMembers == ReflectionMemberPolicy.Default
            || _reflectionTrimLevel != ReflectionTrimLevel.Aggressive || _strippingLevel.UsesTypeWideRetention()
            || caller.Module != AppModule || _backend is not ConsoleBackend || caller.IsRuntimeAsync
            || caller.Context.TypeArgs.Length != 0 || caller.Context.MethodArgs.Length != 0)
            return;
        byte[]? bytes = null;
        HashSet<int>? entries = null;
        for (int i = 0; i + 2 < code.Count; i++)
        {
            var load = code[i];
            if (load.OpCode != ILOpCode.Ldtoken || (uint)load.Token >> 24 != 0x02
                || code[i + 1].OpCode != ILOpCode.Call
                || code[i + 2].OpCode == ILOpCode.Ldtoken
                || i >= 2 && code[i - 2].OpCode == ILOpCode.Ldtoken
                    && code[i - 1].OpCode == ILOpCode.Call
                    && classify(code[i - 1].Token) == TypeIdentityCall.GetTypeFromHandle)
                continue;
            var def = (TypeDefinitionHandle)SRME.EntityHandle(load.Token);
            if (!caller.Module.ClassMap.TryGetValue(def, out var target)
                || target.GenericArity != 0 || target.IsInterface || target.IsValueType
                || target.IsDelegate || target.IsIntrinsicType || target.IntrinsicCppName is not null)
                continue;

            var analyzer = new TypeEqualityPatternAnalyzer();
            var reader = new ILReader(bytes ??= body.GetILBytes()!);
            entries ??= BranchLiveness.NonFallthroughEntries(code, body);
            for (int j = i; j < code.Count && j <= i + 4; j++)
            {
                if (j != i && entries.Contains(code[j].Offset)) break;
                reader.Seek(code[j].Offset);
                analyzer.Advance(reader.ReadILOpcode(), reader, classify);
                if (analyzer.IsDefault) break;
                if (!analyzer.IsTypeEqualityCheck) continue;
                // The metadata emitted for a different owner can expose this
                // type after reachability has closed. Keep such tests intact.
                if (_signatureDefinitions is null)
                {
                    try { _signatureDefinitions = ClassTypeParameters.SignatureDefinitions(AppModule.Reader); }
                    catch (BadImageFormatException) { _signatureDefinitions = AppModule.Reader.TypeDefinitions.ToHashSet(); }
                }
                if (_signatureDefinitions.Contains(def)) break;
                _comparisonHandles[(caller, load.NextOffset)] = target;
                // Like ImportBranch, only defer the equality fallthrough.
                // Keep evaluating the runtime operand, including GetType on null.
                if (!analyzer.IsInequality && j + 1 < code.Count
                    && code[j + 1].OpCode is ILOpCode.Brfalse or ILOpCode.Brfalse_s
                    && !HasTypeComparisonSource(target))
                {
                    if (!_conditionalTypeComparisons.TryGetValue(target, out var uses))
                        _conditionalTypeComparisons.Add(target, uses = new());
                    uses.Add(caller);
                    deferEqual(i, j + 1);
                }
                break;
            }
        }
    }

    // The comparison token itself is deliberately absent from these facts.
    // A metadata-only Type (e.g. from an attribute) can still compare equal.
    private bool HasTypeComparisonSource(ClassInfo cls) =>
        _listsApplicationTypes || IsAllocated(cls) || ReferencedTypes.Contains(cls)
        || _reflectionMetadataOwnersSeen.Contains(cls) || _reflectionCtorKeep?.Contains(cls) == true
        || _nativeReflectionMetadata.Contains(MetadataStorageIdentity(TypeDesc.MakeClass(cls)));

    internal bool ApplyTypeComparisonDependencies()
    {
        if (_conditionalTypeComparisons.Count == 0) return false;
        bool changed = false;
        foreach (var (type, methods) in _conditionalTypeComparisons)
        {
            if (!HasTypeComparisonSource(type)) continue;
            _conditionalTypeComparisons.Remove(type);
            foreach (var method in methods)
                _dependencyGraph.RevisitBranch(method);
            changed = true;
        }
        return changed;
    }
}
