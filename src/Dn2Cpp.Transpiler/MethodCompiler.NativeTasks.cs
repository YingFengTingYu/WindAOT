using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // A raw ldftn is only a candidate. At run time the exact address must
    // reach a function-pointer parameter of a P/Invoke, possibly through a
    // managed marshalling wrapper. No assumption about native status codes.
    private bool _nativeTask;

    private void TranslateNativeTaskCall(Instruction insn, bool isCallvirt)
    {
        int depth = _stack.Count;
        var receiver = depth > 0 ? _stack[^1] : null;
        TranslateCall(insn, isCallvirt);

        // Match a task obtained from the very state object exported as the
        // callback cookie. A different promise returned by the same method
        // (or a callback argument supplied only on a skipped branch) cannot
        // stand in for this operation. Both operands are existing IL temps.
        if (receiver is not { Kind: StackKind.Ref } || depth != _stack.Count
            || _stack[^1].CppType != "Dn2CppTask*" || ReferenceEquals(receiver, _stack[^1]))
            return;
        var handle = SRME.EntityHandle(insn.Token);
        if (handle.Kind is HandleKind.MethodDefinition or HandleKind.MemberReference
            && ConstrainedCalleeSig(handle) is { Header.IsInstance: true, ParameterTypes.Length: 0 })
            Emit($"__nativeTask.produced((Dn2CppObject*)({receiver.Expr}), {_stack[^1].Expr});");
    }
}
