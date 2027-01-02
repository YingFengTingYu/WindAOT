using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // The target's own CoreLib supplies the public validation, registration
    // and GCHandle APIs. Its tracker table and pending exception slot are VM
    // state. Keep the platform-not-supported bodies on non-Apple targets.
    internal static bool IsObjectiveCMarshal(MethodInfo method)
    {
        if (method.Name is not ("GetOrCreateReferenceTrackingMemory" or "SetMessageSendPendingException") ||
            method.DeclaringClass.FullName != "System.Runtime.InteropServices.ObjectiveC.ObjectiveCMarshal" ||
            !method.Module.Owner.TargetsApple || !method.Module.IsTargetFramework ||
            method.Module.AssemblyName != "System.Private.CoreLib" || !method.IsPublic || !method.IsStatic ||
            method.Handle.IsNil || method.Rva == 0 || method.Signature.GenericParameterCount != 0)
            return false;
        var sig = method.Signature;
        if (method.Name == "SetMessageSendPendingException")
            return sig.ReturnType.IsVoid && sig.ParameterTypes is [{ Class.FullName: "System.Exception" }];
        return sig.ParameterTypes is [{ IsObject: true }] && sig.ReturnType.Class is { } span
            && span.Module == method.Module && method.Module.Owner.GenericDefFullName(span) == "System.Span"
            && span.Context.TypeArgs is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr }];
    }
}

internal sealed partial class MethodCompiler
{
    private void EmitObjectiveCMarshal(MethodInfo method)
    {
        string argument = Cast(Pop(), "Dn2CppObject*");
        if (method.Name == "SetMessageSendPendingException")
        {
            Emit($"dn2cpp_objc_set_pending_exception({argument});");
            return;
        }
        var result = method.Signature.ReturnType;
        Comp.NoteForceEmit(result.Class!);
        string name = CppTypes.Of(result);
        string span = NewTemp(name);
        Emit($"{span}.f__reference = dn2cpp_objc_tracking_memory({argument});");
        Emit($"{span}.f__length = 2;");
        Push(StackKind.Struct, name, span);
    }

    private bool TryEmitObjectiveCImport(MethodInfo callee, PInvokeInfo import)
    {
        if (!_c.TargetsApple || !callee.Module.IsTargetFramework || callee.Module.AssemblyName != "System.Private.CoreLib"
            || callee.DeclaringClass.FullName != "System.Runtime.InteropServices.ObjectiveC.ObjectiveCMarshal"
            || import.ModuleName != "QCall" || callee.Rva != 0 || callee.Handle.IsNil || !callee.IsStatic
            || callee.ImplAttributes != MethodImplAttributes.PreserveSig || callee.Signature.Header.RawValue != 0)
            return false;
        var sig = callee.Signature;
        var ps = sig.ParameterTypes;
        bool Wrapper(string name) => callee.Name.StartsWith($"<{name}>g____PInvoke|", StringComparison.Ordinal)
            && sig.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 };
        switch (import.RawEntryPoint)
        {
            case "ObjCMarshal_TrySetGlobalMessageSendCallback" when Wrapper("TrySetGlobalMessageSendCallback")
                && ps is [{ Class.Name: "MessageSendFunction" }, { Primitive: PrimitiveTypeCode.IntPtr }]:
            {
                string callback = Pop().Expr;
                string id = Pop().Expr;
                Push(StackKind.I4, "int32_t", $"dn2cpp_objc_set_message_send((int32_t)({id}), (intptr_t)({callback}))");
                break;
            }
            case "ObjCMarshal_TryInitializeReferenceTracker" when Wrapper("TryInitializeReferenceTracker")
                && ps is [{ IsFunctionPointer: true }, { IsFunctionPointer: true }, { IsFunctionPointer: true },
                           { Class.FullName: "System.Runtime.CompilerServices.ObjectHandleOnStack" }]:
            {
                Pop(); // The VM owns the table of tagged memory.
                string finalizing = Pop().Expr;
                string referenced = Pop().Expr;
                string beginEnd = Pop().Expr;
                Push(StackKind.I4, "int32_t",
                    $"dn2cpp_objc_initialize((intptr_t)({beginEnd}), (intptr_t)({referenced}), (intptr_t)({finalizing}))");
                break;
            }
            case "ObjCMarshal_AllocateReferenceTrackingHandle" when callee.Name == "AllocateReferenceTrackingHandle"
                && sig.ReturnType.Primitive == PrimitiveTypeCode.IntPtr
                && ps is [{ Class: { FullName: "System.Runtime.CompilerServices.ObjectHandleOnStack" } stack }]:
            {
                if (_c.EnsureShape(stack).Fields.Where(f => !f.IsStatic).ToArray() is not
                    [{ Name: "_ptr", Type: { Kind: TypeKind.Pointer, Element.IsObject: true } } field])
                    throw new NotSupportedException("ObjectiveCMarshal: unexpected ObjectHandleOnStack layout");
                string slot = Pop().Expr;
                string target = NewTemp("Dn2CppObject*");
                Emit($"std::memcpy(&{target}, ({slot}).{field.CppAccess}, sizeof({target}));");
                Push(StackKind.I8, "intptr_t", $"dn2cpp_objc_tracking_handle({target})");
                break;
            }
            default: return false;
        }
        _c.NoteBoundary(Method, "intrinsic", import.ModuleName, import.EntryPoint);
        return true;
    }

    // CoreLib uses an ordinary struct return on arm64 and an explicit
    // return buffer on Intel and older ARM. Leave other objc_msgSend
    // imports alone, including the call that obtains NSProcessInfo.
    private static bool IsCoreLibVersionSend(MethodInfo method, int send)
    {
        if (!method.Module.IsTargetFramework || method.Module.AssemblyName != "System.Private.CoreLib" ||
            !method.IsStatic || method.DeclaringClass.Name != "libobjc" || method.DeclaringClass.Handle.IsNil ||
            RawSignatureProvider.TypeDefinitionName(method.Module.Reader, method.DeclaringClass.Handle) != "Interop+libobjc")
            return false;
        var sig = method.Signature;
        bool VersionType(ClassInfo? type) => type is { Name: "NSOperatingSystemVersion", Handle.IsNil: false }
            && type.Module == method.Module && RawSignatureProvider.TypeDefinitionName(type.Module.Reader, type.Handle)
                == "Interop+libobjc+NSOperatingSystemVersion";
        return send switch
        {
            0 => method.Name == "NSOperatingSystemVersion_objc_msgSend" &&
                VersionType(sig.ReturnType.Class) &&
                sig.ParameterTypes is [{ Primitive: PrimitiveTypeCode.IntPtr }, { Primitive: PrimitiveTypeCode.IntPtr }],
            2 => method.Name.StartsWith("<NSOperatingSystemVersion_objc_msgSend_stret>g____PInvoke|", StringComparison.Ordinal) &&
                sig.ReturnType.IsVoid && sig.ParameterTypes is [{ Kind: TypeKind.Pointer, Element.Class: var result },
                    { Primitive: PrimitiveTypeCode.IntPtr }, { Primitive: PrimitiveTypeCode.IntPtr }] && VersionType(result),
            _ => false
        };
    }

    private static int ObjectiveCMessageSend(PInvokeInfo import)
    {
        if (import.ModuleName is not ("/usr/lib/libobjc.dylib" or "libobjc.dylib" or "libobjc"))
            return -1;
        return import.RawEntryPoint switch
        {
            "objc_msgSend" => 0,
            "objc_msgSend_fpret" => 1,
            "objc_msgSend_stret" => 2,
            "objc_msgSendSuper" => 3,
            "objc_msgSendSuper_stret" => 4,
            _ => -1
        };
    }
}
