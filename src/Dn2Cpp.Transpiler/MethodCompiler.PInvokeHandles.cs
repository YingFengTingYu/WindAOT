using System.Reflection.Metadata;
using System.Runtime.InteropServices;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private sealed record HandleOutput(TypeDesc Type, string Slot, string? Original);
    private record HandleArgument(string Raw, string Get)
    {
        internal HandleOutput? Output { get; init; }
    }
    private sealed record HandleBorrow(string Raw, string Acquire, string Get, string Release)
        : HandleArgument(Raw, Get);

    private HandleArgument PrepareByRefHandle(StackEntry address, TypeDesc type, bool input, bool output)
    {
        if (output && !CppTypes.IsOwnedHandle(type))
            throw new NotSupportedException($"P/Invoke requires a concrete output SafeHandle type for {type}.");
        // Keep the byref location separate from the wrapper being borrowed.
        // A callback can dispose that wrapper or even replace the managed slot.
        string slot = NewTemp("Dn2CppObject**");
        Emit($"{slot} = dn2cpp_null_check((Dn2CppObject**)({SlotAddressForAccess(address, "Dn2CppObject*")}));");
        if (!input)
        {
            string raw = NewTemp("intptr_t");
            return new(raw, $"{raw} = 0;") { Output = new(type, slot, null) };
        }
        var value = new StackEntry($"dn2cpp_byref_load_ref({slot})", StackKind.Ref, "Dn2CppObject*");
        var borrow = PrepareBorrow(value, type);
        if (!output) return borrow;
        string original = NewTemp("intptr_t");
        return borrow with
        {
            Get = $"{borrow.Get} {original} = {borrow.Raw};",
            Output = new(type, slot, original)
        };
    }

    // A managed handle owns a CoreLib refcount. SafeWaitHandle has a
    // different representation owned by the native wait subsystem.
    private HandleBorrow PrepareBorrow(StackEntry value, TypeDesc parameter)
    {
        const string owner = "System.Runtime.InteropServices.SafeHandle";
        string raw = NewTemp("intptr_t");
        if (CppTypes.IsHandleRef(parameter))
        {
            // NativeAOT's HandleRefMarshaller passes only the native word and
            // keeps the original wrapper alive in the managed cleanup scope.
            // This is a lifetime barrier without SafeHandle reference counting.
            var handleType = parameter.Class!;
            Comp.EnsureCompleted(handleType);
            var fields = handleType.Fields.Where(f => !f.IsStatic).ToArray();
            if (fields is not [{ Name: "_wrapper", Type.IsObject: true } wrapper,
                { Name: "_handle", Type: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr } } handle])
                throw new NotSupportedException("Unexpected System.Runtime.InteropServices.HandleRef layout.");
            string temp = NewTemp(handleType.CppStructName);
            Emit($"{temp} = {StructLValue(value)};");
            string keep = NewTemp("Dn2CppObject*");
            return new HandleBorrow(raw,
                $"{keep} = (Dn2CppObject*){temp}.{wrapper.CppAccess};",
                $"{raw} = (intptr_t){temp}.{handle.CppAccess};",
                $"dn2cpp_keep_alive({keep});");
        }
        string added = NewTemp("uint8_t");
        if (CppTypes.IsWaitHandle(parameter))
        {
            string item = NewTemp("Dn2CppObject*");
            Emit($"{item} = {Cast(value, "Dn2CppObject*")};");
            return new HandleBorrow(raw,
                $"if (!{item}) dn2cpp_throw_argument_null_param(\"handle\"); {added} = (uint8_t)dn2cpp_safewaithandle_addref({item});",
                $"{raw} = dn2cpp_safewaithandle_get({item});",
                $"if ({added}) dn2cpp_safewaithandle_release({item});");
        }
        var retain = Comp.ReachManagedMethod(owner, "DangerousAddRef", static ps => ps.Length == 1)
            ?? throw new NotSupportedException("SafeHandle.DangerousAddRef requires CoreLib.");
        var get = Comp.ReachManagedMethod(owner, "DangerousGetHandle", static ps => ps.Length == 0)
            ?? throw new NotSupportedException("SafeHandle.DangerousGetHandle requires CoreLib.");
        var release = Comp.ReachManagedMethod(owner, "DangerousRelease", static ps => ps.Length == 0)
            ?? throw new NotSupportedException("SafeHandle.DangerousRelease requires CoreLib.");
        string type = retain.DeclaringClass.CppStructName + "*";
        string safe = NewTemp(type);
        Emit($"{safe} = {Cast(value, type)};");
        string acquire = DirectCall(retain, new List<string> { safe, "&" + added }) + ";";
        string read = DirectCall(get, new List<string> { safe });
        string drop = DirectCall(release, new List<string> { safe }) + ";";
        if (parameter.Class is { Module.AssemblyName: "System.Private.CoreLib",
            FullName: owner or "Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid" })
        {
            // An upcast wait handle still uses the wait subsystem's native prefix.
            string obj = $"(Dn2CppObject*){safe}";
            string isWait = NewTemp("bool");
            Emit($"{isWait} = dn2cpp_isinst({obj}, &dn2cpp_safewaithandle_type) != nullptr;");
            acquire = $"if ({isWait}) {added} = (uint8_t)dn2cpp_safewaithandle_addref({obj}); else {acquire}";
            read = $"({isWait} ? dn2cpp_safewaithandle_get({obj}) : {read})";
            drop = $"if ({isWait}) dn2cpp_safewaithandle_release({obj}); else {drop}";
        }
        return new HandleBorrow(raw,
            $"if (!{safe}) dn2cpp_throw_argument_null_param(\"handle\"); {added} = 0; {acquire}",
            $"{raw} = (intptr_t){read};", $"if ({added}) {{ {drop} }}");
    }

    private (string Instance, string Store) PrepareHandleResult(TypeDesc ret, string raw)
    {
        var cls = ret.Class!;
        var ctor = Comp.ReachManagedMethod(cls, ".ctor", static ps => ps.Length == 0, allocates: true)
            ?? throw new NotSupportedException($"P/Invoke requires a parameterless constructor for {cls.FullName}.");
        var setter = Comp.ReachManagedMethod("System.Runtime.InteropServices.SafeHandle", "SetHandle",
            static ps => ps is [{ Primitive: PrimitiveTypeCode.IntPtr }])
            ?? throw new NotSupportedException("Missing SafeHandle.SetHandle.");
        string instance = NewTemp(cls.CppStructName + "*");
        Emit($"{instance} = ({cls.CppStructName}*)dn2cpp_alloc(sizeof({cls.CppStructName}));");
        Emit($"{instance}->type = &{cls.CppTypeInfoName};");
        if (Compilation.EffectiveFinalize(cls) is { } fin && Comp.Reachable.Contains(fin))
            Emit($"dn2cpp_register_finalizer((Dn2CppObject*){instance});");
        Emit(GuardEnteredCall(ctor, DirectCall(ctor, new List<string> { instance })) + ";");
        string cast = "(" + setter.DeclaringClass.CppStructName + "*)" + instance;
        return (instance, DirectCall(setter, new List<string> { cast, raw }) + ";");
    }

    private string EmitProtectedNativeCall(TypeDesc ret, string call, List<HandleArgument>? handles, bool lastError,
        bool unicode, UnmanagedType? marshalAs, string? swappedResult)
    {
        // Allocate the finalizable wrapper before the call can transfer a
        // handle. Acquire arguments only after all other marshalling succeeds.
        string raw = swappedResult ?? (ret.IsVoid ? "" : NewTemp(CppTypes.PInvokeNativeType(ret, true, unicode, marshalAs)!));
        bool owns = CppTypes.IsOwnedHandle(ret);
        var result = owns ? PrepareHandleResult(ret, raw) : (Instance: raw, Store: "");
        List<string>? publish = null;
        if (handles is not null)
            foreach (var handle in handles)
            {
                if (handle is HandleBorrow borrow)
                {
                    Emit(borrow.Acquire);
                    Emit("try {");
                }
                Emit(handle.Get);
                if (handle.Output is not { } output) continue;
                // SafeHandleMarshaller allocates even if the native value may
                // stay unchanged. A failed constructor must unwind prior borrows.
                var wrapper = PrepareHandleResult(output.Type, handle.Raw);
                string store = $"{wrapper.Store} dn2cpp_store_release({output.Slot}, (Dn2CppObject*){wrapper.Instance}); "
                    + $"dn2cpp_gc_write_barrier_if_heap({output.Slot});";
                (publish ??= new()).Add(output.Original is { } before
                    ? $"if ({handle.Raw} != {before}) {{ {store} }}" : store);
            }
        if (swappedResult is not null)
        {
            // A negative HRESULT aborts marshalling before any out values are
            // consumed. Keep the test inside every SafeHandle cleanup scope.
            string hr = NewTemp("int32_t");
            Emit($"{hr} = {call};");
            Emit($"if ({hr} < 0) dn2cpp_throw(dn2cpp_exception_for_hresult({hr}));");
        }
        else
            Emit((ret.IsVoid ? "" : raw + " = ") + call + ";");
        if (lastError)
            Emit("dn2cpp_pinvoke_capture_last_error();");
        if (owns)
            Emit(result.Store);
        if (publish is not null)
            foreach (string store in publish)
                Emit(store);
        if (handles is not null)
            for (int i = handles.Count - 1; i >= 0; i--)
            {
                if (handles[i] is not HandleBorrow borrow) continue;
                Emit("} catch (...) {");
                Emit(borrow.Release);
                Emit("throw;");
                Emit("}");
                Emit(borrow.Release);
            }
        return result.Instance;
    }
}
