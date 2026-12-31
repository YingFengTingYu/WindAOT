using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;
using System.Reflection.PortableExecutable;
using System.Text;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // This is a private contract of the .NET 11 CoreLib. Resolve helpers
    // through that module, not the short names of unrelated nested types.
    internal sealed record CcwBinding(ClassInfo Holder, FieldInfo Wrapper, FieldInfo Instance,
        FieldInfo Releaser, FieldInfo Handle, FieldInfo Count, FieldInfo Flags, MethodInfo RuntimeLookup, MethodInfo UserLookup,
        MethodInfo CustomLookup, ClassInfo Guid, int PointerBytes);

    internal CcwBinding? Ccw { get; private set; }

    internal static bool IsCcwOwner(ClassInfo cls, string? nested = null) =>
        IsComOwner(cls, "ComWrappers", nested);

    internal static bool IsComOwner(ClassInfo cls, string ownerName, string? nested = null)
    {
        if (cls.Module.AssemblyName != "System.Private.CoreLib" || cls.Handle.IsNil) return false;
        var reader = cls.Module.Reader;
        if (reader.GetAssemblyDefinition().Version.Major != 11) return false;
        var owner = reader.GetTypeDefinition(cls.Handle);
        if (nested is not null)
        {
            if (!reader.StringComparer.Equals(owner.Name, nested) || owner.GetDeclaringType().IsNil) return false;
            owner = reader.GetTypeDefinition(owner.GetDeclaringType());
        }
        return owner.GetDeclaringType().IsNil && reader.StringComparer.Equals(owner.Name, ownerName)
            && reader.StringComparer.Equals(owner.Namespace, "System.Runtime.InteropServices");
    }

    internal static bool CcwExport(MethodInfo m) =>
        m.Name == "GetOrCreateComInterfaceForObject" && !m.IsStatic && IsCcwOwner(m.DeclaringClass)
        && m.Signature.ReturnType.Primitive == PrimitiveTypeCode.IntPtr
        && m.Signature.ParameterTypes is [{ IsObject: true },
            { Class.FullName: "System.Runtime.InteropServices.CreateComInterfaceFlags" }];

    private void NoteCcwLifecycle(MethodInfo method)
    {
        if (Ccw is not null || !CcwExport(method)
            && !(method.Name == ".cctor" && method.DeclaringClass.Name == "ManagedObjectWrapperHolder"
                && IsCcwOwner(method.DeclaringClass, "ManagedObjectWrapperHolder")))
            return;
        var module = method.Module;
        var reader = module.Reader;
        var owner = method.Name == ".cctor"
            ? GetClass(module, reader.GetTypeDefinition(method.DeclaringClass.Handle).GetDeclaringType())
            : method.DeclaringClass;

        ClassInfo Nested(string name)
        {
            foreach (var handle in reader.GetTypeDefinition(owner.Handle).GetNestedTypes())
                if (reader.StringComparer.Equals(reader.GetTypeDefinition(handle).Name, name))
                    return EnsureShape(GetClass(module, handle));
            throw new NotSupportedException($"Missing CoreLib ComWrappers.{name}");
        }

        static FieldInfo Field(ClassInfo type, string name) =>
            type.Fields.FirstOrDefault(f => !f.IsStatic && f.Name == name)
                ?? throw new NotSupportedException($"Missing CoreLib COM field {type.Name}.{name}");

        var holder = Nested("ManagedObjectWrapperHolder");
        var wrapper = Nested("ManagedObjectWrapper");
        var dispatch = Nested("InternalComInterfaceDispatch");
        var table = Field(dispatch, "Vtables").Type.Class;
        int size = table is null || table.Module != module || table.Handle.IsNil ? 0
            : InlineArrayLength(reader, reader.GetTypeDefinition(table.Handle)) switch
        {
            7 => 8,
            3 => 4,
            _ => 0,
        };
        var native = Field(holder, "_wrapper");
        var instance = Field(holder, "_wrappedObject");
        var releaser = Field(holder, "_releaser");
        var handleField = Field(wrapper, "HolderHandle");
        var count = Field(wrapper, "RefCount");
        var flags = Field(wrapper, "Flags");
        if (size == 0 || native.Type.Kind != TypeKind.Pointer || native.Type.Element?.Class != wrapper
            || releaser.Type.Class != Nested("ManagedObjectWrapperReleaser")
            || !instance.Type.IsObject || handleField.Type.Primitive != PrimitiveTypeCode.IntPtr
            || flags.Type.Class != Nested("CreateComInterfaceFlagsEx")
            || flags.Type.Class is not { IsEnum: true, EnumUnderlying: PrimitiveTypeCode.Int32 }
            || count.Type.Primitive != PrimitiveTypeCode.UInt64 || Field(dispatch, "_thisPtr").Type.Element?.Class != wrapper)
            throw new NotSupportedException("Unexpected .NET 11 COM callable wrapper layout");

        var custom = owner.Methods.FirstOrDefault(m => m.Name == "CallICustomQueryInterface" && m.IsStatic
            && m.Signature.ReturnType.Primitive == PrimitiveTypeCode.Int32
            && m.Signature.ParameterTypes is [{ Class: var h },
                { Kind: TypeKind.ByRef, Element.Class.FullName: "System.Guid" },
                { Kind: TypeKind.ByRef, Element.Primitive: PrimitiveTypeCode.IntPtr }] && h == holder)
            ?? throw new NotSupportedException("CoreLib COM custom query signature");
        var guid = custom.Signature.ParameterTypes[1].Element!.Class!;
        MethodInfo Lookup(string name) => wrapper.Methods.FirstOrDefault(m => m.Name == name && !m.IsStatic
            && m.Signature.ReturnType.Primitive == PrimitiveTypeCode.IntPtr
            && m.Signature.ParameterTypes is [{ Kind: TypeKind.ByRef, Element.Class: var g }] && g == guid)
            ?? throw new NotSupportedException($"CoreLib COM lookup signature {name}");

        var binding = new CcwBinding(holder, native, instance, releaser, handleField, count, flags, Lookup("AsRuntimeDefined"),
            Lookup("AsUserDefined"), custom, guid, size);
        Ccw = binding;
        // Native QueryInterface calls back into the original CoreLib IL.
        Reach(binding.RuntimeLookup);
        Reach(binding.UserLookup);
        Reach(binding.CustomLookup);
    }
}

internal sealed partial class MethodCompiler
{
    private bool IsTrackerRelease => Method.Name == "Release" && !Method.IsStatic
        && Method.Signature.ReturnType.IsVoid && Method.Signature.ParameterTypes.Length == 0
        && Compilation.IsCcwOwner(Method.DeclaringClass, "ReferenceTrackerNativeObjectWrapper");

    private void EmitCcwGuard(StringBuilder sb)
    {
        if (IsTrackerRelease)
        {
            // The weak handle is allocated only after ConnectFromTrackerSource
            // succeeds. Capture that fact before CoreLib clears it in Release.
            var weak = Method.DeclaringClass.Fields.FirstOrDefault(f => !f.IsStatic
                && f.Name == "_nativeObjectWrapperWeakHandle" && IsGCHandleValue(f.Type))
                ?? throw new NotSupportedException("Unexpected .NET 11 reference tracker weak handle");
            sb.AppendLine($"    const bool __trackerConnected = dn2cpp_gchandle_is_allocated(a0->{weak.CppAccess});");
            return;
        }
        if (!Compilation.CcwExport(Method)) return;
        var binding = _c.Ccw ?? throw new NotSupportedException("Missing COM callable wrapper contract");
        // CoreLib bakes pointer strides and dispatch-block masks into this IL.
        sb.AppendLine($"    if (a1 != nullptr && sizeof(void*) != {binding.PointerBytes}) dn2cpp_throw_platform_not_supported(\"COM callable wrappers require a CoreLib matching the target pointer width\");");
        sb.AppendLine("    if (a1 != nullptr && (a2 & 2) != 0 && !dn2cpp_ccw_tracker_vtable()) dn2cpp_throw_platform_not_supported(\"COM reference tracker support is unavailable\");");
        sb.AppendLine("    if (a1 != nullptr && (a2 & 3) == 3) dn2cpp_throw_platform_not_supported(\"TrackerSupport requires the runtime IUnknown implementation\");");
    }

    private bool TryEmitCcwAcquire(MethodInfo callee)
    {
        if (callee.Name == "DisconnectTracker" && IsTrackerRelease && callee.DeclaringClass == Method.DeclaringClass
            && !callee.IsStatic && callee.Signature.ReturnType.IsVoid && callee.Signature.ParameterTypes.Length == 0)
        {
            var wrapper = Method.DeclaringClass;
            var tracker = wrapper.Fields.FirstOrDefault(f => !f.IsStatic && f.Name == "_trackerObject"
                && f.Type.Primitive == PrimitiveTypeCode.IntPtr);
            var disconnected = wrapper.Fields.FirstOrDefault(f => !f.IsStatic && f.Name == "_trackerObjectDisconnected"
                && f.Type.Primitive == PrimitiveTypeCode.Int32);
            var proxy = wrapper.BaseClass?.Fields.FirstOrDefault(f => !f.IsStatic && f.Name == "_proxyHandle"
                && IsGCHandleValue(f.Type));
            if (tracker is null || disconnected is null || proxy is null)
                throw new NotSupportedException("Unexpected .NET 11 reference tracker release layout");
            // Release has removed this wrapper under GCHandleSet's lock, so
            // the host can no longer race us in its per-context disconnect.
            // A registration race loser still has a live proxy. Thread-end
            // cleanup has already set the disconnected bit. Skip both.
            Emit($"if (__trackerConnected && !a0->{disconnected.CppAccess} && a0->{tracker.CppAccess}");
            Emit($"    && dn2cpp_gchandle_is_allocated(a0->{proxy.CppAccess}) && !dn2cpp_gchandle_target(a0->{proxy.CppAccess}))");
            Emit($"    dn2cpp_tracker_before_release(a0->{tracker.CppAccess});");
            return false; // Retain the original idempotent source/COM releases.
        }
        if (callee.Name != "AddRef" || !Compilation.CcwExport(Method)
            || _c.Ccw is not { } b || callee.DeclaringClass != b.Holder || callee.IsStatic
            || callee.Signature.ParameterTypes.Length != 0 || callee.Signature.ReturnType.Primitive != PrimitiveTypeCode.UInt32)
            return false;
        // Keep the original CWT lookup and its instance alive across the
        // 0 -> 1 transition, including when that lookup reuses a dormant CCW.
        string holder = NewTemp(b.Holder.CppStructName + "*");
        Emit($"{holder} = dn2cpp_null_check({Cast(Pop(), b.Holder.CppStructName + "*")});");
        Push(StackKind.I4, "uint32_t", $"dn2cpp_ccw_acquire({holder}->{b.Wrapper.CppAccess}, {holder}, a1)");
        return true;
    }

    // ComWrappers.TryGetComInterfaceDispatch compares the first slot of
    // both built-in tables before trying the tagged interface. A non-tracker
    // runtime has no second table. Guard precisely its adjacent ldind.i.
    private bool TryLoadOptionalCcwSlot(Instruction insn)
    {
        if (Method.Name != "TryGetComInterfaceDispatch" || !Compilation.IsCcwOwner(Method.DeclaringClass)
            || insn.Offset < 5) return false;
        var bytes = Method.Module.PE.GetMethodBody(Method.Rva).GetILBytes()!;
        if (bytes[insn.Offset - 5] != (byte)ILOpCode.Call) return false;
        var token = SRME.EntityHandle(BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(insn.Offset - 4)));
        if (token.Kind != HandleKind.MethodDefinition) return false;
        var reader = Method.Module.Reader;
        var getter = reader.GetMethodDefinition((MethodDefinitionHandle)token);
        if (getter.GetDeclaringType() != Method.DeclaringClass.Handle ||
            !reader.StringComparer.Equals(getter.Name, "get_DefaultIReferenceTrackerTargetVftblPtr")) return false;
        string address = Pop().Expr;
        string value = NewTemp("intptr_t");
        Emit($"{value} = 0;");
        Emit($"if ({address} != 0) std::memcpy(&{value}, (const void*)({address}), sizeof({value}));");
        Push(StackKind.I8, "intptr_t", value);
        return true;
    }

    private bool TryEmitCcwImport(MethodInfo callee, PInvokeInfo pinv)
    {
        if (pinv.ModuleName != "QCall" || !(pinv.RawEntryPoint.StartsWith("ComWrappers_", StringComparison.Ordinal)
                || pinv.RawEntryPoint.StartsWith("TrackerObjectManager_", StringComparison.Ordinal))
            || !callee.IsStatic || callee.Handle.IsNil || callee.Module.AssemblyName != "System.Private.CoreLib"
            || pinv.ImportAttributes != (MethodImportAttributes.ExactSpelling | MethodImportAttributes.CallingConventionWinApi))
            return false;
        var reader = callee.Module.Reader;
        var def = reader.GetMethodDefinition(callee.Handle);
        var import = def.GetImport();
        if (def.RelativeVirtualAddress != 0 || def.ImplAttributes != MethodImplAttributes.PreserveSig ||
            def.GetGenericParameters().Count != 0 || def.GetDeclaringType() != callee.DeclaringClass.Handle
            || import.Module.IsNil || !reader.StringComparer.Equals(reader.GetModuleReference(import.Module).Name, "QCall")
            || !reader.StringComparer.Equals(import.Name, pinv.RawEntryPoint)) return false;
        bool outer = Compilation.IsCcwOwner(callee.DeclaringClass);
        bool holder = Compilation.IsCcwOwner(callee.DeclaringClass, "ManagedObjectWrapperHolder");
        bool tracker = Compilation.IsComOwner(callee.DeclaringClass, "TrackerObjectManager");
        if (!outer && !holder && !tracker) return false;
        ReadOnlySpan<byte> signature = reader.GetBlobBytes(def.Signature);
        const string prefix = "<GetIUnknownImplInternal>g____PInvoke|";
        switch (pinv.RawEntryPoint)
        {
            // The LibraryImport generator lowers the three CLR_BOOL returns
            // to U1. Keep the managed conversion and manager ownership logic.
            case "TrackerObjectManager_HasReferenceTrackerManager" when tracker
                && callee.Name.StartsWith("<HasReferenceTrackerManagerInternal>g____PInvoke|", StringComparison.Ordinal)
                && signature.SequenceEqual<byte>([0, 0, 5]):
                Push(StackKind.I4, "int32_t", "dn2cpp_tracker_has_manager()");
                break;
            case "TrackerObjectManager_TryRegisterReferenceTrackerManager" when tracker
                && callee.Name.StartsWith("<TryRegisterReferenceTrackerManager>g____PInvoke|", StringComparison.Ordinal)
                && signature.SequenceEqual<byte>([0, 1, 5, 0x18]):
                Push(StackKind.I4, "int32_t", $"dn2cpp_tracker_try_register_manager({Cast(Pop(), "intptr_t")})");
                break;
            case "TrackerObjectManager_IsGlobalPeggingEnabled" when tracker
                && callee.Name.StartsWith("<IsGlobalPeggingEnabledInternal>g____PInvoke|", StringComparison.Ordinal)
                && signature.SequenceEqual<byte>([0, 0, 5]):
                Push(StackKind.I4, "int32_t", "dn2cpp_tracker_global_pegging()");
                break;
            case "TrackerObjectManager_RegisterNativeObjectWrapperCache" when tracker
                && callee.Name == "RegisterNativeObjectWrapperCache" && callee.Signature.ReturnType.IsVoid
                && callee.Signature.ParameterTypes is [{ Class: { FullName: "System.Runtime.CompilerServices.ObjectHandleOnStack" } cacheHandle }]
                && cacheHandle.Module == callee.Module && _c.EnsureShape(cacheHandle).Fields.Where(f => !f.IsStatic).ToArray()
                    is [{ Name: "_ptr", Type.Kind: TypeKind.Pointer } cachePointer]:
            {
                string cache = NewTemp("Dn2CppObject*");
                Emit($"std::memcpy(&{cache}, ({Pop().Expr}).{cachePointer.CppAccess}, sizeof({cache}));");
                Emit($"dn2cpp_tracker_register_cache({cache});");
                break;
            }
            case "ComWrappers_GetIUnknownImpl" when outer && callee.Name.StartsWith(prefix, StringComparison.Ordinal)
                && signature.SequenceEqual<byte>([0, 3, 1, 0x0f, 0x18, 0x0f, 0x18, 0x0f, 0x18]):
            {
                string release = Cast(Pop(), "void*");
                string add = Cast(Pop(), "void*");
                string query = Cast(Pop(), "void*");
                Emit($"dn2cpp_ccw_iunknown({query}, {add}, {release});");
                break;
            }
            case "ComWrappers_GetTaggedImpl" when outer && callee.Name == "GetTaggedImpl"
                && signature.SequenceEqual<byte>([0, 0, 0x18]):
                Push(StackKind.I8, "intptr_t", "dn2cpp_ccw_tagged_version()");
                break;
            case "ComWrappers_GetIReferenceTrackerTargetVftbl" when outer
                && callee.Name == "GetDefaultIReferenceTrackerTargetVftbl" && signature.SequenceEqual<byte>([0, 0, 0x18]):
                Push(StackKind.I8, "intptr_t", "dn2cpp_ccw_tracker_vtable()");
                break;
            case "ComWrappers_GetUntrackedAddRefRelease" when outer && callee.Name == "GetUntrackedAddRefRelease"
                && callee.Signature.ReturnType.IsFunctionPointer && callee.Signature.ParameterTypes.Length == 0:
                Push(StackKind.Ptr, "void*", "dn2cpp_ccw_untracked_ref()");
                break;
            case "ComWrappers_RegisterIsRootedCallback" when holder && callee.Name == "RegisterIsRootedCallback"
                && signature.SequenceEqual<byte>([0, 0, 1]):
                EmitCcwAdapter();
                break;
            case "ComWrappers_AllocateRefCountedHandle" when holder && callee.Name == "AllocateRefCountedHandle"
                && callee.Signature.ReturnType.Primitive == PrimitiveTypeCode.IntPtr
                && callee.Signature.ParameterTypes is [{ Class: { FullName: "System.Runtime.CompilerServices.ObjectHandleOnStack" } handle }]
                && handle.Module == callee.Module && _c.EnsureShape(handle).Fields.Where(f => !f.IsStatic).ToArray()
                    is [{ Name: "_ptr", Type.Kind: TypeKind.Pointer } pointer]:
            {
                var binding = _c.Ccw ?? throw new NotSupportedException("Missing COM holder fields");
                string h = NewTemp(binding.Holder.CppStructName + "*");
                Emit($"std::memcpy(&{h}, ({Pop().Expr}).{pointer.CppAccess}, sizeof({h}));");
                Push(StackKind.I8, "intptr_t",
                    $"dn2cpp_ccw_allocate_handle({h}->{binding.Instance.CppAccess}, &{h}->{binding.Releaser.CppAccess})");
                break;
            }
            default:
                return false;
        }
        _c.NoteBoundary(Method, "intrinsic", pinv.ModuleName, pinv.EntryPoint);
        return true;
    }

    private void EmitCcwAdapter()
    {
        var b = _c.Ccw ?? throw new NotSupportedException("Missing CoreLib CCW callbacks");
        string holder = b.Holder.CppStructName;
        string wrapper = b.Handle.DeclaringClass.CppStructName;
        string guid = b.Guid.CppStructName;
        _c.NoteForceEmit(b.Holder);
        _c.NoteForceEmit(b.Handle.DeclaringClass);
        _c.NoteForceEmit(b.Guid);
        string copy = $"{guid} key; std::memcpy(&key, iid, sizeof(key));";
        // All names here are resolved from the current image. The callbacks
        // never hard-code native offsets into a managed object.
        Emit("{");
        Emit($"    static_assert(sizeof({guid}) == 16, \"unexpected COM IID layout\");");
        Emit("    static const Dn2CppCcwContract ccw = {");
        Emit($"        [](void* p) -> intptr_t {{ return static_cast<{wrapper}*>(p)->{b.Handle.CppAccess}; }},");
        Emit($"        [](void* p) -> uint64_t* {{ return &static_cast<{wrapper}*>(p)->{b.Count.CppAccess}; }},");
        Emit($"        [](void* p) -> int32_t* {{ return &static_cast<{wrapper}*>(p)->{b.Flags.CppAccess}; }},");
        Emit($"        [](Dn2CppObject* h, Dn2CppObject* o) {{ dn2cpp_gc_store_ref(&static_cast<{holder}*>(h)->{b.Instance.CppAccess}, o); }},");
        Emit($"        [](void* p, const void* iid) -> intptr_t {{ {copy} return {DirectCallSym(b.RuntimeLookup)}(static_cast<{wrapper}*>(p), &key); }},");
        Emit($"        [](void* p, const void* iid) -> intptr_t {{ {copy} return {DirectCallSym(b.UserLookup)}(static_cast<{wrapper}*>(p), &key); }},");
        Emit($"        [](Dn2CppObject* h, const void* iid, intptr_t* result) -> int32_t {{ {copy} return {DirectCallSym(b.CustomLookup)}(static_cast<{holder}*>(h), &key, result); }}");
        Emit("    };");
        Emit("    dn2cpp_ccw_register(&ccw);");
        Emit("}");
    }
}
