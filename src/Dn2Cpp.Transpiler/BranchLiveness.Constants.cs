using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class BranchLiveness
{
    // Like NativeAOT SubstitutedILProvider.TryGetMethodConstantValue, prove
    // only what a call returns on normal completion. Do not eliminate the
    // call, its arguments, a field initializer or a callvirt null check.
    private static int? BranchConstant(Module module, Instruction producer, bool standalone)
    {
        if (module.Substitutions?.ConstantAt(producer) is int replacement)
            return replacement;
        if (producer.OpCode is not (ILOpCode.Call or ILOpCode.Callvirt)
            || module.Owner.ReflectionMembers == ReflectionMemberPolicy.Default
            || !module.Owner.IsUserModule(module)) return null;
        int budget = 1000;
        int? result = ReturnConstant(module, producer, 0, ref budget, out int consumed);
        return standalone && consumed != 0 ? null : result;
    }

    private static int? ReturnConstant(Module module, Instruction call, int depth, ref int budget, out int consumed)
    {
        consumed = 0;
        if ((uint)call.Token >> 24 != 0x06 || depth > 5 || budget <= 0) return null;
        var handle = (MethodDefinitionHandle)SRME.EntityHandle(call.Token);
        var reader = module.Reader;
        var method = reader.GetMethodDefinition(handle);
        var owner = method.GetDeclaringType();
        // A constrained static interface call uses 'call', but the token
        // describes the slot, not necessarily the implementation.
        if (method.RelativeVirtualAddress == 0
            || (method.Attributes & MethodAttributes.Virtual) != 0
                && (call.OpCode == ILOpCode.Callvirt || (method.Attributes & MethodAttributes.Static) != 0)
            || (method.ImplAttributes & (MethodImplAttributes.NoInlining | MethodImplAttributes.NoOptimization
                | MethodImplAttributes.CodeTypeMask | MethodImplAttributes.InternalCall)) != 0
            || module.InlineCppBodies?.ContainsKey(handle) == true
            || module.ConstantModes?.ContainsKey(handle) == true
            || reader.GetTypeDefinition(owner).GetGenericParameters().Count != 0)
            return null;
        var signature = reader.GetBlobReader(method.Signature);
        var header = signature.ReadSignatureHeader();
        if (header.IsGeneric || header.CallingConvention != SignatureCallingConvention.Default)
            return null;
        consumed = signature.ReadCompressedInteger() + (header.IsInstance ? 1 : 0);
        var type = signature.ReadSignatureTypeCode();
        if (type is not (SignatureTypeCode.Boolean or SignatureTypeCode.Int32 or SignatureTypeCode.UInt32))
        {
            if (type != SignatureTypeCode.TypeHandle || signature.ReadTypeHandle() is not
                    { Kind: HandleKind.TypeDefinition } definition
                || !BodySubstitutions.IsInt32Enum(reader, (TypeDefinitionHandle)definition)) return null;
        }
        if (module.Owner.IsBoundedMethod(RawSignatureProvider.TypeDefinitionName(reader, owner),
            reader.GetString(method.Name))) return null;
        if (module.FeatureGuardValue(handle) is bool guard) return guard ? 1 : 0;
        var body = module.GetBody(handle, method.RelativeVirtualAddress);
        if (!body.ExceptionRegions.IsEmpty || body.Size > 4096) return null;
        var code = ILDecoder.TryDecode(body.GetILBytes()!.ToImmutableArrayCompat());
        if (code == null) return null;
        Dictionary<int, int>? offsets = null;
        var stack = new Stack<int?>();
        int next = 0;
        while (next < code.Count && budget-- > 0)
        {
            var i = code[next++];
            if (ILDecoder.Int32Constant(i) is int literal)
            {
                stack.Push(literal);
                continue;
            }
            switch (i.OpCode)
            {
                case ILOpCode.Nop:
                    continue;
                case ILOpCode.Ldsfld:
                    stack.Push(null);
                    continue;
                case ILOpCode.Call:
                case ILOpCode.Callvirt:
                    int? nested = ReturnConstant(module, i, depth + 1, ref budget, out int count);
                    if (!nested.HasValue || stack.Count < count) return null;
                    for (int n = 0; n < count; n++) stack.Pop();
                    stack.Push(nested);
                    continue;
                case ILOpCode.Brfalse: case ILOpCode.Brfalse_s:
                case ILOpCode.Brtrue: case ILOpCode.Brtrue_s:
                    if (!stack.TryPop(out var flag) || !flag.HasValue) return null;
                    if ((flag.Value != 0) != (i.OpCode is ILOpCode.Brtrue or ILOpCode.Brtrue_s)) continue;
                    goto case ILOpCode.Br;
                case ILOpCode.Br: case ILOpCode.Br_s:
                    offsets ??= ILDecoder.IndexByOffset(code);
                    if (!offsets.TryGetValue((int)i.Operand, out next)) return null;
                    continue;
                case ILOpCode.Ret:
                    return stack.Count == 1 ? stack.Pop() : null;
                default:
                    return null;
            }
        }
        return null;
    }
}
