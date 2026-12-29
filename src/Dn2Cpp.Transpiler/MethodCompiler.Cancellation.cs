using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Keep ticks until InitializeWithTimer has tested the exact delay for zero.
    // Widen Int32 before converting milliseconds so every valid input fits.
    private string CancellationInitialDelay(TypeDesc parameter, StackEntry value) =>
        IsTimeSpan(parameter) ? $"({TSVal(value)}).ticks, \"delay\""
        : parameter is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }
            ? $"(int64_t)({value.Expr}) * 10000LL, \"millisecondsDelay\""
            : throw new NotSupportedException("Unexpected cancellation delay type " + parameter);

    private static bool IsProviderTimerSignature(MethodSignature<TypeDesc> sig) =>
        sig.Header.IsInstance && sig.ReturnType.IsVoid && sig.ParameterTypes is
            [{ Class.FullName: "System.TimeSpan" }, { Class.FullName: "System.TimeProvider" }];

    private void EmitProviderSourceConstructor(bool allocate)
    {
        // Both newobj and a derived constructor's call must execute CoreLib's
        // provider validation before the layout-specific InitializeWithTimer.
        const string owner = "System.Threading.CancellationTokenSource";
        var body = _c.ReachIntrinsicMethod(owner, ".ctor",
            m => m.Module.AssemblyName == "System.Private.CoreLib" && IsProviderTimerSignature(m.Signature));
        EmitCanceledExcRegistration();
        _c.NoteIntrinsicInterfaces(owner);
        StackEntry? allocated = null;
        if (allocate)
        {
            string source = NewTemp("Dn2CppCancelSource*");
            Emit($"{source} = dn2cpp_cts_new();");
            allocated = new StackEntry(source, StackKind.Ref, "Dn2CppCancelSource*");
            _stack.Insert(_stack.Count - 2, allocated);
        }
        else
        {
            Emit($"dn2cpp_cts_init((Dn2CppCancelSource*)({_stack[^3].Expr}));");
        }
        EmitManagedCall(body, isCallvirt: false);
        if (allocated is not null) PushEntry(allocated);
    }

    private bool TryEmitCancellationRuntime(string name, MethodSignature<TypeDesc> sig)
    {
        if (sig.Header.IsInstance || !sig.ReturnType.IsVoid || Method.Module.AssemblyName != "Dn2Cpp.Runtime")
            return false;
        if (name == "Notify" && sig.ParameterTypes is [{ Class.FullName: "System.Threading.CancellationTokenSource" }])
        {
            Emit($"dn2cpp_cts_provider_fired((Dn2CppCancelSource*)({Pop().Expr}));");
            return true;
        }
        if (name == "Attach" && sig.ParameterTypes is [{ Class.FullName: "System.Threading.CancellationTokenSource" },
            { Class: { } changeType }, { Class.FullName: "System.Action" }]
            && _c.GenericDefFullName(changeType) == "System.Action"
            && changeType.Context.TypeArgs is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int64 }])
        {
            string dispose = Cast(Pop(), "Dn2CppObject*");
            string change = Cast(Pop(), "Dn2CppObject*");
            Emit($"dn2cpp_cts_attach_timer((Dn2CppCancelSource*)({Pop().Expr}), {change}, {dispose});");
            return true;
        }
        return false;
    }

    private string EmitCancellationTokenCtorExpr(MethodSignature<TypeDesc> signature)
    {
        int kind = CoreIntrinsics.CancellationTokenConstructorKind(signature);
        if (kind == 0)
            throw new NotSupportedException("CancellationToken constructor requires Boolean or its exact CoreLib CancellationTokenSource signature");
        var argument = Pop();
        EmitCanceledExcRegistration();
        // The internal source constructor preserves identity, including a null source.
        return kind == 1
            ? $"Dn2CppCancelToken{{ ({argument.Expr}) ? dn2cpp_cts_canceled() : nullptr }}"
            : $"Dn2CppCancelToken{{ (Dn2CppCancelSource*)({argument.Expr}) }}";
    }
}
