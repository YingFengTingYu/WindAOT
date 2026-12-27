using System.Reflection.Metadata;
using System.Runtime.InteropServices;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private sealed record HandleBorrow(string Raw, string Acquire, string Get, string Release);

    // The managed file handle owns a CoreLib refcount. SafeWaitHandle has a
    // different representation owned by the native wait subsystem.
    private HandleBorrow PrepareBorrow(StackEntry value, bool wait)
    {
        const string owner = "System.Runtime.InteropServices.SafeHandle";
        string raw = NewTemp("intptr_t");
        string added = NewTemp("uint8_t");
        if (wait)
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
        return new HandleBorrow(raw,
            $"if (!{safe}) dn2cpp_throw_argument_null_param(\"handle\"); {added} = 0; "
                + DirectCall(retain, new List<string> { safe, "&" + added }) + ";",
            $"{raw} = (intptr_t){DirectCall(get, new List<string> { safe })};",
            $"if ({added}) {DirectCall(release, new List<string> { safe })};");
    }

    private (string Instance, string Store) PrepareFileResult(TypeDesc ret, string raw)
    {
        var cls = ret.Class!;
        var ctor = Comp.ReachManagedMethod(cls, ".ctor", static ps => ps.Length == 0, allocates: true)
            ?? throw new NotSupportedException("Missing SafeFileHandle default constructor.");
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

    private string EmitHandleCall(TypeDesc ret, string call, List<HandleBorrow>? handles, bool lastError,
        bool unicode, UnmanagedType? marshalAs)
    {
        // Allocate the finalizable wrapper before the call can transfer a
        // handle. Acquire arguments only after all other marshalling succeeds.
        string raw = ret.IsVoid ? "" : NewTemp(CppTypes.PInvokeNativeType(ret, true, unicode, marshalAs)!);
        bool owns = CppTypes.IsFileHandle(ret);
        var result = owns ? PrepareFileResult(ret, raw) : (Instance: raw, Store: "");
        if (handles is not null)
            for (int i = handles.Count - 1; i >= 0; i--)
            {
                Emit(handles[i].Acquire);
                Emit("try {");
                Emit(handles[i].Get);
            }
        Emit((ret.IsVoid ? "" : raw + " = ") + call + ";");
        if (lastError)
            Emit("dn2cpp_pinvoke_capture_last_error();");
        if (owns)
            Emit(result.Store);
        if (handles is not null)
            foreach (var handle in handles)
            {
                Emit("} catch (...) {");
                Emit(handle.Release);
                Emit("throw;");
                Emit("}");
                Emit(handle.Release);
            }
        return result.Instance;
    }
}
