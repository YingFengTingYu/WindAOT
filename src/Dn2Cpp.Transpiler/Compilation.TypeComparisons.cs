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
    private readonly Dictionary<(MethodInfo, int), ClassInfo> _argumentTestHandles = new();
    private readonly Dictionary<ClassInfo, HashSet<MethodInfo>> _conditionalTypeComparisons = new();
    private HashSet<TypeDefinitionHandle>? _signatureDefinitions;

    internal ClassInfo? ComparisonHandle(MethodInfo method, int conversionOffset) =>
        _comparisonHandles.GetValueOrDefault((method, conversionOffset));

    internal ClassInfo? ArgumentTestHandle(MethodInfo method, int token) =>
        _argumentTestHandles.GetValueOrDefault((method, token));

    internal void ScanTypeComparisons(MethodInfo caller, List<Instruction> code, MethodBodyBlock body,
        Func<int, TypeIdentityCall> classify, Action<int, int> deferEqual, Action<int, int, int> failTest)
    {
        if (Phase != EmitPhase.Discovery || _dependencyGraph.ActiveImporter != caller
            || _hotUpdatePosture || ReflectionMembers == ReflectionMemberPolicy.Default
            || _reflectionTrimLevel != ReflectionTrimLevel.Aggressive || _strippingLevel.UsesTypeWideRetention()
            || caller.Module != AppModule || _backend is not ConsoleBackend || caller.IsRuntimeAsync
            || caller.Context.TypeArgs.Length != 0)
            return;
        if (caller.Context.MethodArgs.Length != 0)
        {
            ScanMethodArgumentTests(caller, code, body, classify);
            return;
        }
        byte[]? bytes = null;
        HashSet<int>? entries = null;
        for (int i = 0; i + 2 < code.Count; i++)
        {
            var load = code[i];
            if ((uint)load.Token >> 24 == 0x1b)
            {
                // Only Object.GetType supplies a runtime receiver here. An
                // arbitrary Type (including a metadata-only Type) can compare
                // equal even if there is no instance of the class.
                if (load.OpCode == ILOpCode.Ldtoken && i > 0
                    && code[i - 1].OpCode is ILOpCode.Call or ILOpCode.Callvirt
                    && classify(code[i - 1].Token) == TypeIdentityCall.ObjectGetType
                    && code[i + 1].OpCode == ILOpCode.Call
                    && classify(code[i + 1].Token) == TypeIdentityCall.GetTypeFromHandle
                    && code[i + 2].OpCode == ILOpCode.Call
                    && classify(code[i + 2].Token) == TypeIdentityCall.OpEquality
                    && DeferGenericReceiver(caller, load.Token))
                    failTest(i - 1, i + 2, i + 2);
                else if (load.OpCode == ILOpCode.Isinst)
                {
                    bool compareNull = code[i + 1].OpCode == ILOpCode.Ldnull
                        && code[i + 2].OpCode == ILOpCode.Cgt_un;
                    if ((compareNull || code[i + 1].OpCode is ILOpCode.Brtrue or ILOpCode.Brtrue_s
                        or ILOpCode.Brfalse or ILOpCode.Brfalse_s) && DeferGenericReceiver(caller, load.Token))
                        failTest(i, i, compareNull ? i + 2 : i);
                }
                continue;
            }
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
                    WatchTypeComparison(target, caller);
                    deferEqual(i, j + 1);
                }
                break;
            }
        }
    }

    // ImportCasting and ImportLdToken can request NecessaryTypeHandle
    // for a generic lookup. A dictionary slot is shared by all uses of
    // its token. A single metadata use must keep its normal lookup.
    private void ScanMethodArgumentTests(MethodInfo method, List<Instruction> code, MethodBodyBlock body,
        Func<int, TypeIdentityCall> classify)
    {
        Dictionary<int, ClassInfo?>? candidates = null;
        HashSet<int>? entries = null;
        for (int i = 0; i < code.Count; i++)
        {
            var op = code[i];
            if ((uint)op.Token >> 24 != 0x1b) continue;
            var spec = AppModule.Reader.GetTypeSpecification((TypeSpecificationHandle)SRME.EntityHandle(op.Token));
            var reader = AppModule.Reader.GetBlobReader(spec.Signature);
            if (reader.ReadSignatureTypeCode() != SignatureTypeCode.GenericMethodParameter) continue;
            int index = reader.ReadCompressedInteger();
            if ((uint)index >= (uint)method.Context.MethodArgs.Length
                || method.Context.MethodArgs[index] is not { Kind: TypeKind.Class, Class: { } target }
                || target.Module != AppModule || target.Handle.IsNil || target.GenericArity != 0
                || target.IsValueType || target.IsEnum || target.IsInterface || target.IsDelegate
                || target.IsIntrinsicType || target.IntrinsicCppName is not null)
                continue;
            candidates ??= new();
            if (candidates.TryGetValue(op.Token, out var previous) && previous is null)
                continue;
            if (op.OpCode == ILOpCode.Isinst)
                candidates[op.Token] = target;
            else if (op.OpCode == ILOpCode.Ldtoken && i + 2 < code.Count
                && code[i + 1].OpCode == ILOpCode.Call
                && classify(code[i + 1].Token) == TypeIdentityCall.GetTypeFromHandle
                && code[i + 2].OpCode == ILOpCode.Call
                && classify(code[i + 2].Token) is TypeIdentityCall.OpEquality or TypeIdentityCall.OpInequality
                && !(entries ??= BranchLiveness.NonFallthroughEntries(code, body)).Contains(op.NextOffset)
                && !entries.Contains(code[i + 2].Offset))
                candidates[op.Token] = target;
            else
                candidates[op.Token] = null;
        }
        if (candidates is null) return;
        foreach (var op in code)
            if (candidates.GetValueOrDefault(op.Token) is { } target)
            {
                _argumentTestHandles[(method, op.Token)] = target;
                if (op.OpCode == ILOpCode.Ldtoken)
                    _comparisonHandles[(method, op.NextOffset)] = target;
            }
    }

    // NativeAOT's CorInfoImpl also checks the canonical template. Use
    // the whole definition family as a conservative bound. Construction
    // publishes the base chain, and a later reflection demand for the
    // definition can enable a template without a static allocation.
    private bool DeferGenericReceiver(MethodInfo caller, int token)
    {
        TypeDesc? type;
        try { type = ResolveTypeTokenForScan(caller.Module, SRME.EntityHandle(token), caller.Context); }
        catch (Exception ex) when (!IsMustEscape(ex) && ex is NotSupportedException or InvalidOperationException)
        {
            return false;
        }
        if (type is not { Kind: TypeKind.Class, Class: { } target }
            || target.Module != AppModule || target.Handle.IsNil || target.Context.TypeArgs.Length == 0
            // A freshly interned generic shell need not have completed its base yet.
            || (ResolveOpenGenericDefKind(target.Module, target.Handle)
                & (GenericDefKind.Interface | GenericDefKind.ValueType | GenericDefKind.Delegate)) != 0
            || target.IsIntrinsicType
            || target.IntrinsicCppName is not null || ContainsGenericVar(target) || ContainsCanonPlaceholder(target)
            || HasTypeComparisonSource(target) || !_dependencyGraph.WatchReceiver(DispatchDefinition(target), caller))
            return false;
        WatchTypeComparison(target, caller);
        return true;
    }

    private void WatchTypeComparison(ClassInfo target, MethodInfo caller)
    {
        if (!_conditionalTypeComparisons.TryGetValue(target, out var uses))
            _conditionalTypeComparisons.Add(target, uses = new());
        uses.Add(caller);
    }

    // Decoding a TypeSpec for the proof interns a ClassInfo. Do not seed
    // an application layout for that fact alone. Independent signature,
    // field, body and explicit roots still add the layout normally.
    internal bool IsDeferredGenericTest(ClassInfo type) =>
        type.Context.TypeArgs.Length != 0 && _conditionalTypeComparisons.ContainsKey(type)
        && !HasTypeComparisonSource(type);

    // The comparison token itself is deliberately absent from these facts.
    // A metadata-only Type (e.g. from an attribute) can still compare equal.
    private bool HasTypeComparisonSource(ClassInfo cls) =>
        _listsApplicationTypes || IsAllocated(cls) || ReferencedTypes.Contains(cls)
        || cls.Context.TypeArgs.Length != 0 && _typeofOpenGenericDefSeen.Contains(GenericDefinitionKey(cls.Module, cls.Handle))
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
