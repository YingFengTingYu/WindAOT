using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class ReflectionSummarizer
{
    // Positive evidence only. Index writes to private static Dictionary<string, Type>
    // fields in the declaring type's initializer and direct local helpers. Keys
    // are literals and tokens stay in this module. No initializer is executed.
    private readonly Dictionary<TypeDefinitionHandle, Dictionary<(int Field, string Key), List<int>>> _typeStoresByOwner = new();

    private IReadOnlyList<int>? ReturnedDictionaryTypes(MethodDefinition getter)
    {
        if (_contracts is null || !HasLocalBody(getter, isStatic: true)
            || getter.GetGenericParameters().Count != 0)
            return null;
        var body = _pe.GetMethodBody(getter.RelativeVirtualAddress);
        if (!body.ExceptionRegions.IsEmpty || body.GetILReader().Length > 24
            || ILDecoder.TryDecode(body.GetILContent()) is not { } code)
            return null;
        code.RemoveAll(static insn => insn.OpCode == ILOpCode.Nop);
        if (code is not [{ OpCode: ILOpCode.Ldsfld } field, { OpCode: ILOpCode.Ldstr } key,
                { OpCode: ILOpCode.Callvirt or ILOpCode.Call } read, { OpCode: ILOpCode.Ret }]
            || !IsTypeDictionaryAccess(read.Token, write: false)
            || SRME.EntityHandle(field.Token) is not { Kind: HandleKind.FieldDefinition } handle)
            return null;
        var definition = Reader.GetFieldDefinition((FieldDefinitionHandle)handle);
        var owner = definition.GetDeclaringType();
        if ((definition.Attributes & (FieldAttributes.Static | FieldAttributes.FieldAccessMask))
                != (FieldAttributes.Static | FieldAttributes.Private)
            || Reader.GetTypeDefinition(owner).GetGenericParameters().Count != 0)
            return null;
        if (!_typeStoresByOwner.TryGetValue(owner, out var stores))
            _typeStoresByOwner.Add(owner, stores = ReadTypeStores(owner));
        string name = Reader.GetUserString(SRME.UserStringHandle(key.Token & 0x00FFFFFF));
        return stores.TryGetValue((field.Token, name), out var tokens) ? tokens : null;
    }

    // Keep the association between the two Type arguments of a registry
    // write. Neither a pair of unrelated typeofs nor a DAM annotation alone
    // establishes which generic definition supplies an implementation.
    internal (FieldDefinitionHandle Field, int Key, int Value)? TypeMapStore(MethodDefinitionHandle handle)
    {
        var method = Reader.GetMethodDefinition(handle);
        if (!HasLocalBody(method, isStatic: false)) return null;
        var body = _pe.GetMethodBody(method.RelativeVirtualAddress);
        if (!body.ExceptionRegions.IsEmpty || body.GetILReader().Length > 32
            || ILDecoder.TryDecode(body.GetILContent()) is not { } code)
            return null;
        code.RemoveAll(static insn => insn.OpCode == ILOpCode.Nop);
        if (code is not [{ OpCode: ILOpCode.Ldarg_0 }, { OpCode: ILOpCode.Ldfld } field, var key, var value,
                { OpCode: ILOpCode.Callvirt or ILOpCode.Call } write, { OpCode: ILOpCode.Ret }]
            || SummaryInterpreter.LoadArgIndex(key) is not int k || k <= 0
            || SummaryInterpreter.LoadArgIndex(value) is not int v || v <= 0 || v == k
            || !IsTypeDictionaryAccess(write.Token, write: true, typeKey: true)
            || SRME.EntityHandle(field.Token) is not { Kind: HandleKind.FieldDefinition } token)
            return null;
        var definition = Reader.GetFieldDefinition((FieldDefinitionHandle)token);
        return definition.GetDeclaringType() == method.GetDeclaringType()
            && (definition.Attributes & FieldAttributes.FieldAccessMask) == FieldAttributes.Private
            ? ((FieldDefinitionHandle)token, k - 1, v - 1) : null;
    }

    // A resolver may delegate the lookup to a local function. Only follow
    // direct calls on the same declaring type, once, to find the read field.
    internal IEnumerable<FieldDefinitionHandle> TypeMapReads(MethodDefinitionHandle handle, bool follow = true)
    {
        var method = Reader.GetMethodDefinition(handle);
        if (!HasLocalBody(method, isStatic: false)
            || ILDecoder.TryDecode(_pe.GetMethodBody(method.RelativeVirtualAddress).GetILContent()) is not { } code)
            yield break;
        for (int i = 0; i < code.Count; i++)
        {
            if (follow && code[i].OpCode == ILOpCode.Call
                && SRME.EntityHandle(code[i].Token) is { Kind: HandleKind.MethodDefinition } callee
                && Reader.GetMethodDefinition((MethodDefinitionHandle)callee).GetDeclaringType() == method.GetDeclaringType())
                foreach (var field in TypeMapReads((MethodDefinitionHandle)callee, follow: false))
                    yield return field;
            if (i + 2 >= code.Count || code[i].OpCode != ILOpCode.Ldfld
                || SRME.EntityHandle(code[i].Token) is not { Kind: HandleKind.FieldDefinition } token
                || SummaryInterpreter.LoadArgIndex(code[i + 1]) is null && ILDecoder.LocalIndex(code[i + 1]) is null)
                continue;
            int call = i + 2;
            if (code[call].OpCode is ILOpCode.Call or ILOpCode.Callvirt && IsCoreCall(code[call].Token, "Type")
                && Call(code[call].Token)?.Api?.Op == ReflectionOp.GetGenericTypeDefinition)
                call++;
            if (call < code.Count && code[call].OpCode is ILOpCode.Ldloca or ILOpCode.Ldloca_s) call++;
            if (call < code.Count && code[call].OpCode is ILOpCode.Call or ILOpCode.Callvirt
                && IsTypeDictionaryAccess(code[call].Token, write: false, typeKey: true))
                yield return (FieldDefinitionHandle)token;
        }
    }

    private bool IsTypeDictionaryAccess(int token, bool write, bool typeKey = false)
    {
        if (_contracts is null || SRME.EntityHandle(token) is not { Kind: HandleKind.MemberReference } handle)
            return false;
        var member = Reader.GetMemberReference((MemberReferenceHandle)handle);
        if (member.Parent.Kind != HandleKind.TypeSpecification
            || (write ? !Reader.StringComparer.Equals(member.Name, "set_Item") && !Reader.StringComparer.Equals(member.Name, "Add")
                      : !Reader.StringComparer.Equals(member.Name, "get_Item")
                          && !(typeKey && Reader.StringComparer.Equals(member.Name, "TryGetValue"))))
            return false;
        var owner = Reader.GetTypeSpecification((TypeSpecificationHandle)member.Parent);
        var sig = Reader.GetBlobReader(owner.Signature);
        return sig.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance
            && sig.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle
            && _contracts.IsCoreType(Reader, sig.ReadTypeHandle(), "Dictionary`2", "System.Collections.Generic")
            && sig.ReadCompressedInteger() == 2
            && (typeKey ? sig.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle
                         && _contracts.IsCoreType(Reader, sig.ReadTypeHandle(), "Type")
                        : sig.ReadSignatureTypeCode() == SignatureTypeCode.String)
            && sig.ReadSignatureTypeCode() == SignatureTypeCode.TypeHandle
            && _contracts.IsCoreType(Reader, sig.ReadTypeHandle(), "Type") && sig.RemainingBytes == 0;
    }

    private Dictionary<(int, string), List<int>> ReadTypeStores(TypeDefinitionHandle owner)
    {
        var result = new Dictionary<(int, string), List<int>>();
        var pending = new Queue<MethodDefinitionHandle>();
        foreach (var handle in Reader.GetTypeDefinition(owner).GetMethods())
            if (Reader.StringComparer.Equals(Reader.GetMethodDefinition(handle).Name, ".cctor"))
                pending.Enqueue(handle);

        // This is additional discovery, so keep the scan bounded even for a
        // cyclic initializer graph. Unknown alternatives always survive.
        var visited = new HashSet<MethodDefinitionHandle>();
        int budget = 128 * 1024;
        while (pending.Count != 0 && visited.Count < 64)
        {
            var handle = pending.Dequeue();
            if (!visited.Add(handle)) continue;
            var method = Reader.GetMethodDefinition(handle);
            if (!HasLocalBody(method, isStatic: true) || method.GetGenericParameters().Count != 0) continue;
            var body = _pe.GetMethodBody(method.RelativeVirtualAddress);
            if ((budget -= body.GetILReader().Length) < 0) break;
            if (ILDecoder.TryDecode(body.GetILContent()) is not { } code) continue;
            for (int i = 0; i < code.Count; i++)
            {
                if (code[i].OpCode == ILOpCode.Call && SRME.EntityHandle(code[i].Token) is { Kind: HandleKind.MethodDefinition } callee
                    && Reader.GetMethodDefinition((MethodDefinitionHandle)callee).GetDeclaringType() == owner)
                    pending.Enqueue((MethodDefinitionHandle)callee);
                if (i + 4 >= code.Count || code[i].OpCode != ILOpCode.Ldsfld
                    || code[i + 1].OpCode != ILOpCode.Ldstr || code[i + 2].OpCode != ILOpCode.Ldtoken
                    || code[i + 3].OpCode != ILOpCode.Call || code[i + 4].OpCode is not (ILOpCode.Call or ILOpCode.Callvirt)
                    || SRME.EntityHandle(code[i + 2].Token).Kind is not (HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification)
                    || !IsTypeDictionaryAccess(code[i + 4].Token, write: true)
                    || SRME.EntityHandle(code[i + 3].Token).Kind != HandleKind.MemberReference
                    || Call(code[i + 3].Token)?.Api?.Op != ReflectionOp.GetTypeFromHandle
                    || !IsCoreCall(code[i + 3].Token, "Type"))
                    continue;
                string key = Reader.GetUserString(SRME.UserStringHandle(code[i + 1].Token & 0x00FFFFFF));
                var entry = (code[i].Token, key);
                if (!result.TryGetValue(entry, out var tokens))
                    result.Add(entry, tokens = new());
                int value = code[i + 2].Token;
                if (tokens.Count < MaxAlternatives && !tokens.Contains(value))
                    tokens.Add(value);
            }
        }
        return result;
    }
}
