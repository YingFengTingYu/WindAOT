using System.Reflection;
using System.Reflection.Metadata;
using System.Text;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;
using UnmanagedType = System.Runtime.InteropServices.UnmanagedType;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    /// <summary>Lower a call to a P/Invoke method to a direct call to its registered
    /// managed implementation (<c>[Dn2Cpp.Runtime.NativeImplementation]</c>) instead of
    /// a native call. The two signatures need not name the same managed types — the
    /// import typically uses BCL-internal pointer/enum types the implementation cannot
    /// reference — but each position must lower to the same blittable native shape
    /// (<see cref="CppTypes.NativeAbiType"/>, with the pointer-width spellings
    /// <c>void*</c>/<c>intptr_t</c>/<c>uintptr_t</c> treated as one class), which also
    /// excludes every marshalled shape (string/array/bool/char/struct): a substituted
    /// import must be pure blittable, so no call-site marshalling is woven. The C++
    /// spelling differences that remain (all pointers are <c>void*</c>, enums are their
    /// underlying integer) are bridged by the ordinary argument coercion in
    /// <see cref="PopArgs"/> plus one cast on a differing return. The native entry
    /// point is never referenced (no <see cref="Compilation.PInvokeCalls"/> record, no
    /// extern declaration, no link flag), so the native library drops out of the
    /// binary entirely when every import it serves is substituted.</summary>
    private void EmitNativeImplCall(MethodInfo callee, MethodInfo impl)
    {
        string Where() =>
            $"{_method.DeclaringClass.FullName}.{_method.Name}: P/Invoke "
            + $"{callee.DeclaringClass.FullName}.{callee.Name} "
            + $"[NativeImplementation {impl.DeclaringClass.FullName}.{impl.Name}]";
        // Collapse the pointer-width spellings: the ABI passes them identically, and
        // an import's IntPtr routinely maps to an implementation's typed pointer.
        static string? AbiClass(string? abi) =>
            abi is "intptr_t" or "uintptr_t" ? "void*" : abi;

        var cps = callee.Signature.ParameterTypes;
        var ips = impl.Signature.ParameterTypes;
        if (cps.Length != ips.Length)
            throw new NotSupportedException(
                $"{Where()}: parameter count mismatch ({cps.Length} vs {ips.Length})");
        for (int i = 0; i < cps.Length; i++)
        {
            string? ca = CppTypes.NativeAbiType(cps[i]);
            string? ia = CppTypes.NativeAbiType(ips[i]);
            if (ca is null || ia is null || AbiClass(ca) != AbiClass(ia))
                throw new NotSupportedException(
                    $"{Where()}: parameter {i} native shape mismatch — import {cps[i]} "
                    + $"({ca ?? "not blittable"}) vs implementation {ips[i]} ({ia ?? "not blittable"})");
        }
        string? cra = CppTypes.NativeAbiType(callee.Signature.ReturnType, isReturn: true);
        string? ira = CppTypes.NativeAbiType(impl.Signature.ReturnType, isReturn: true);
        if (cra is null || ira is null || AbiClass(cra) != AbiClass(ira))
            throw new NotSupportedException(
                $"{Where()}: return native shape mismatch — import {callee.Signature.ReturnType} "
                + $"({cra ?? "not blittable"}) vs implementation {impl.Signature.ReturnType} ({ira ?? "not blittable"})");

        var args = PopArgs(impl, hasThis: false);
        // Entering the implementation triggers its own type's initializer, which the
        // import's call site does not name.
        string call = GuardEnteredCall(impl, DirectCall(impl, args));
        // EmitCallResult pushes under the callee's declared return type (downstream IL
        // compares against the import's enum/IntPtr), so bridge a differing return
        // spelling here.
        string calleeRet = CppTypes.Of(callee.Signature.ReturnType);
        if (!callee.Signature.ReturnType.IsVoid && calleeRet != CppTypes.Of(impl.Signature.ReturnType))
            call = $"(({calleeRet})({call}))";
        EmitCallResult(callee, call);
    }

    /// <summary>Lower a call to a P/Invoke (`[DllImport]`) method to a direct native
    /// call into its <c>extern "C"</c> entry point. The return and every
    /// parameter must be marshallable: blittable (integer/float primitive, IntPtr/
    /// UIntPtr, unmanaged pointer, blittable-underlying enum) — passed by a precise
    /// native-ABI-width cast — or <c>string</c>, marshalled as a NUL-terminated buffer
    /// (managed→native on the way in, native→managed-string on return, the return pointer
    /// freed to match.NET's default marshaller) — UTF-8 under the default/Ansi CharSet
    /// or UTF-16/LPWStr under CharSet.Unicode. The call site registers
    /// the method so <see cref="CppEmitter"/> declares the entry-point symbol once.
    ///
    /// The full supported surface — arrays, structs, bool/char widths, StringBuilder
    /// and byref-string write-backs, [MarshalAs] overrides, direction semantics — is
    /// tabulated in docs/PINVOKE-MARSHALLING.md. Everything outside it (object
    /// marshalling, non-blittable structs, array returns, the COM-era [MarshalAs]
    /// kinds) is a precise NotSupportedException, never a silent default.</summary>
    private void EmitPInvokeCall(MethodInfo callee, PInvokeInfo pinv,
        bool ftnWrapper = false)
    {
        // Address-taken imports use the same managed override as direct calls.
        // The direct-call mouth has already checked this before entering here.
        if (ftnWrapper && _c.NativeImplFor(pinv) is { } implementation
            && !ReferenceEquals(implementation, _method)
            && (CoreIntrinsics.PiAbsentGlobalizationNative.Matches(callee)
                || CoreIntrinsics.PiAbsentCoreClrQCall.Matches(callee)
                || Compilation.IsNetworkFrameworkObjectImport(callee)
                || _c.UsesLazyFrameworkPInvoke(callee)))
        {
            EmitNativeImplCall(callee, implementation);
            return;
        }
        // Preserve explicit native bindings and CoreLib's signed input checks.
        if (CoreIntrinsics.IsCoreClrPressureImport(callee) && _c.IsAbsentCoreClrQCall(callee))
        {
            _c.NoteBoundary(Method, "gc", pinv.ModuleName, pinv.EntryPoint);
            string amount = Cast(Pop(), "uint64_t");
            Emit($"dn2cpp_gc_note_external({amount}, {(callee.Name == "_AddMemoryPressure" ? "true" : "false")});");
            return;
        }
        bool absentQCall = _c.IsAbsentCoreClrQCall(callee);
        if (absentQCall && !callee.IsSynthetic && callee.Module == callee.DeclaringClass.Module
            && pinv.ReturnMarshalAs is null && pinv.ParamMarshalAs.Count == 0)
        {
            if (TryEmitObjectiveCImport(callee, pinv)) return;
            if (TryEmitJavaMarshal(callee, pinv)) return;
            if (TryEmitUnixEnvironment(callee, pinv)) return;
            if (TryEmitCcwImport(callee, pinv)) return;
            if (pinv.RawEntryPoint == "memset"
                && CoreIntrinsics.IsCoreClrSpanMemset(callee.Module.Reader, callee.Handle, pinv.ImportAttributes))
            {
                _c.NoteBoundary(Method, "intrinsic", pinv.ModuleName, pinv.EntryPoint);
                EmitSpanMemset(returnsDestination: true);
                return;
            }
            bool callback = pinv.RawEntryPoint == "MarshalNative_GetFunctionPointerForDelegateInternal"
                && Compilation.IsCoreLibDelegatePointerQCall(callee);
            if (callback || pinv.RawEntryPoint == "MarshalNative_GetHRForException"
                && Compilation.IsCoreLibExceptionHResultQCall(callee))
            {
                var handle = callee.Signature.ParameterTypes[0].Class!;
                if (_c.EnsureShape(handle).Fields.Where(f => !f.IsStatic).ToArray() is not
                    [{ Name: "_ptr", Type.Kind: TypeKind.Pointer } pointer])
                    throw new NotSupportedException(Where("unexpected ObjectHandleOnStack layout"));
                _c.NoteBoundary(Method, "intrinsic", pinv.ModuleName, pinv.EntryPoint);
                string slot = Pop().Expr;
                string obj = NewTemp("Dn2CppObject*");
                Emit($"std::memcpy(&{obj}, ({slot}).{pointer.CppAccess}, sizeof({obj}));");
                if (callback)
                    EmitRuntimeDelegatePointer(obj);
                else
                    Push(StackKind.I4, "int32_t", $"({obj} ? dn2cpp_exception_hresult({obj}) : 0)");
                return;
            }
            if (pinv.RawEntryPoint == "MarshalNative_IsBuiltInComSupported"
                && CoreIntrinsics.IsCoreClrBuiltInComQuery(callee.Module.Reader, callee.Handle, pinv.ImportAttributes))
            {
                // WindAOT has no built-in RCW/IDispatch layer. Custom ComWrappers
                // are independent. Preserve Marshal's actual initializer and CPINFO query.
                _c.NoteBoundary(Method, "intrinsic", pinv.ModuleName, pinv.EntryPoint);
                Push(StackKind.I4, "int32_t", "0");
                return;
            }
            if (pinv.RawEntryPoint == "AssemblyNative_IsApplyUpdateSupported"
                && CoreIntrinsics.IsCoreClrMetadataUpdateQuery(callee.Module.Reader, callee.Handle, pinv.ImportAttributes))
            {
                // This image cannot apply CoreCLR metadata updates.
                _c.NoteBoundary(Method, "intrinsic", pinv.ModuleName, pinv.EntryPoint);
                Push(StackKind.I4, "int32_t", "0");
                return;
            }
        }
        string? refusal = _c.IsAbsentGlobalizationImport(callee)
            ? Compilation.AbsentGlobalizationImportMessage(pinv)
            : absentQCall ? Compilation.AbsentCoreClrQCallMessage(pinv) : null;
        if (refusal is not null)
        {
            _c.NoteBoundary(Method, "native-throw", pinv.ModuleName, pinv.EntryPoint);
            PopArgs(callee, hasThis: !callee.IsStatic);
            Emit("dn2cpp_throw_platform_not_supported(\"" + refusal + "\");");
            var returnType = callee.Signature.ReturnType;
            if (!returnType.IsVoid)
            {
                string cppType = CppTypes.Of(returnType);
                Push(CppTypes.KindOf(returnType), cppType, CppTypes.ZeroInitExpr(cppType));
            }
            return;
        }

        if (TryEmitMarshalDirectiveFailure(callee, pinv)) return;

        string Where(string what) =>
            $"{_method.DeclaringClass.FullName}.{_method.Name}: P/Invoke {callee.DeclaringClass.FullName}.{callee.Name} {what}";

        // Calling convention: on the Unix target ABI (x86-64 System V /
        // AArch64 AAPCS) there is exactly one C calling convention, and.NET on Unix
        // collapses Cdecl/StdCall/ThisCall/FastCall/Winapi to that single platform
        // default — the x86 register/cleanup distinctions only exist on 32-bit Windows.
        // For direct imports on MSVC x86, CppEmitter.EmitX86Import supplies
        // the convention on the declaration and decorates the linker alias.

        var ret = callee.Signature.ReturnType;
        var pts = callee.Signature.ParameterTypes;

        bool charUnicode = pinv.UsesUnicode;

        // Per-parameter / return [MarshalAs(UnmanagedType.*)] overrides: a
        // string encoding (LPStr/LPUTF8Str/LPWStr), a bool width (I1 = 1-byte, Bool =
        // the 4-byte default), or LPArray on a supported array. PInvokeNativeType returns
        // null for an unsupported (type, UnmanagedType) pair — including any [MarshalAs] on
        // a fixed-size integer/enum, which.NET itself rejects — reported below as a
        // precise carve-out.
        var retMa = pinv.ReturnMarshalAs;
        System.Runtime.InteropServices.UnmanagedType? Ma(int i) =>
            pinv.ParamMarshalAs.TryGetValue(i, out var v)
                ? v
                : (System.Runtime.InteropServices.UnmanagedType?)null;

        // Validate return + every parameter is marshallable (blittable scalar, string, a
        // blittable array, a blittable value struct, a bool, a char, or a supported
        // [MarshalAs] override). PInvokeNativeType doubles as the carve-out gate (null for a
        // non-blittable array/struct / object / unsupported [MarshalAs]).
        if (CppTypes.PInvokeNativeType(ret, isReturn: true, charUnicode, retMa) is null)
            throw new NotSupportedException(Where(retMa is { } rm
                ? $"return [MarshalAs(UnmanagedType.{rm})] on {ret} is not supported (deliberate carve-out: COM/BStr/ByValArray/SafeArray marshalling, or a descriptor invalid on the type — FunctionPtr requires a function pointer or a supported callback parameter)"
                : $"return type {ret} is not marshallable — object (and array-return / non-blittable-struct) marshalling is not supported yet"));
        for (int i = 0; i < pts.Length; i++)
        {
            if (pts[i] is { Kind: TypeKind.SZArray, Element.IsString: true }
                && pinv.ArrayDescriptor(i).SubType is { } element
                && element is not (UnmanagedType.LPStr or UnmanagedType.LPWStr))
                throw new NotSupportedException(Where($"parameter {i} LPArray string[] has unsupported ArraySubType {element} "
                    + "(expected LPStr, LPWStr or the CharSet default)"));
            if (CppTypes.PInvokeNativeType(pts[i], charUnicode: charUnicode, marshalAs: Ma(i)) is null)
                throw new NotSupportedException(Where(Ma(i) is { } pm
                    ? $"parameter {i} [MarshalAs(UnmanagedType.{pm})] on {pts[i]} is not supported (deliberate carve-out: COM/BStr/ByValArray/SafeArray marshalling, or a descriptor invalid on the type — FunctionPtr requires a function pointer or a supported callback parameter)"
                    : pts[i].Kind == TypeKind.Class && pts[i].Class!.IsDelegate
                        ? $"parameter {i} delegate {pts[i]} cannot marshal as a native callback function pointer: {CppTypes.CallbackDelegateRejectReason(pts[i])}"
                        // A struct whose only obstacle is a field's [MarshalAs] descriptor
                        // (ByValTStr, a bool width override, a width-MISMATCHED descriptor
                        // on a blittable field, a ByValArray of non-blittable elements)
                        // gets the field-naming sentence. ByRef and array params are
                        // unwrapped so the element struct's field is named.
                        : CppTypes.StructFieldDescriptorReject(
                              pts[i].Kind is TypeKind.ByRef or TypeKind.SZArray
                                  ? pts[i].Element! : pts[i]) is { } fr
                        ? $"parameter {i} struct {pts[i]} cannot cross the P/Invoke boundary: {fr}"
                        : $"parameter {i} of type {pts[i]} is not marshallable — non-blittable array/struct or object marshalling is not supported yet"));
        }

        bool direct = _c.IsDirectPInvoke(callee);
        if (callee.Module.IsTargetFramework &&
            pinv.ModuleName is "libSystem.Security.Cryptography.Native.Android" or "System.Security.Cryptography.Native.Android")
            _c.AndroidCryptoImports.Add(pinv.EntryPoint);
        _c.NoteBoundary(Method, direct ? "native-direct" : "native-lazy", pinv.ModuleName, pinv.EntryPoint);
        // Only static-link imports need an extern declaration and link manifest.
        if (direct)
            _c.PInvokeCalls.Add(callee);

        // Read the IL stack right-to-left, then marshal and write back in
        // declaration order. Two parameters can refer to the same storage,
        // even with different marshallers (an array and a ref to its element).
        List<string>? writebacks = null;
        void WriteBack(string line) => (writebacks ??= new()).Add(line);
        // Keep native allocations local to this invocation, even in a loop.
        // Every normal path drains writebacks and C++ exceptions unwind the
        // same block. Hoisted result temporaries survive beyond the block.
        bool bufferScope = false;
        void OpenBufferScope()
        {
            if (!bufferScope) Emit("{");
            bufferScope = true;
        }
        string NativeBuffer(int index)
        {
            OpenBufferScope();
            string buffer = $"pinvoke_buffer_{index}";
            Emit($"Dn2CppPInvokeBuffer {buffer};");
            return buffer;
        }
        void GuardRecord(ClassInfo sc, int index, string ptr, string count = "1")
        {
            OpenBufferScope();
            Emit($"Dn2CppPInvokeFields<{CppTypes.MarshalStructName(sc)}> fields_{index}"
                + $"{{ {ptr}, {count}, dn2cpp_cleanup_{sc.CppName} }};");
        }
        List<HandleArgument>? handles = null;
        var args = new string[pts.Length + (!pinv.PreserveSig && !ret.IsVoid ? 1 : 0)];
        var values = new StackEntry[pts.Length];
        for (int i = pts.Length - 1; i >= 0; i--)
            values[i] = Pop();
        for (int i = 0; i < pts.Length; i++)
        {
            var e = values[i];
            var ma = Ma(i);
            if (CppTypes.IsAsAny(pts[i], ma))
            {
                NoteAsAnyUse();
                OpenBufferScope();
                var (input, output) = PInvokeParamInOut(callee, i);
                string local = $"pinvoke_as_any_{i}";
                Emit($"Dn2CppAsAny {local};");
                Emit($"{local}.prepare({Cast(e, "Dn2CppObject*")}, {(input || !output ? "true" : "false")});");
                args[i] = local + ".native.data";
                if (output) WriteBack($"{local}.copy_back();");
            }
            else if (CppTypes.ByRefArrayElement(pts[i], ma) is { } arrayElement)
            {
                var (input, output) = PInvokeParamInOut(callee, i);
                args[i] = MarshalByRefArray(callee, pinv, values, i, arrayElement,
                    input || !output, output || !input, NativeBuffer(i), WriteBack);
            }
            else if (CppTypes.ByRefSafeHandle(pts[i]) is { } handleType)
            {
                var (input, output) = PInvokeParamInOut(callee, i);
                var handle = PrepareByRefHandle(e, handleType, input || !output, output || !input);
                (handles ??= new()).Add(handle);
                args[i] = "&" + handle.Raw;
            }
            else if (CppTypes.IsBorrowedHandle(pts[i]))
            {
                var borrow = PrepareBorrow(e, pts[i]);
                (handles ??= new()).Add(borrow);
                args[i] = borrow.Raw;
            }
            else if (pts[i] is { Kind: TypeKind.ByRef, Element: { } callback } && CppTypes.CanExportDelegate(callback))
            {
                var (input, output) = PInvokeParamInOut(callee, i);
                var cls = MarshalFnPtrDelegateClass(callback);
                string slot = NewTemp("Dn2CppObject**");
                string ptr = NewTemp("void*");
                Emit($"{slot} = dn2cpp_null_check((Dn2CppObject**)({SlotAddressForAccess(e, "Dn2CppObject*")}));");
                if (input || !output)
                {
                    string target = NewTemp("Dn2CppObject*");
                    Emit($"{target} = dn2cpp_byref_load_ref({slot});");
                    Emit($"{ptr} = {target} ? dn2cpp_fnptr_for_delegate_{cls.CppName}({target}) : nullptr;");
                }
                else
                    Emit($"{ptr} = nullptr;");
                args[i] = "&" + ptr;
                if (output || !input)
                    WriteBack($"dn2cpp_store_release({slot}, {ptr} ? dn2cpp_delegate_for_fnptr_{cls.CppName}({ptr}) : nullptr); "
                        + $"dn2cpp_gc_write_barrier_if_heap({slot});");
            }
            else if (CppTypes.IsErasedDelegate(pts[i]))
            {
                // The actual delegate owns the Invoke signature and calling
                // convention. Erased inputs use Marshal's dispatch table.
                _c.UsesRuntimeDelegatePointers = true;
                string target = NewTemp("Dn2CppObject*");
                Emit($"{target} = {Cast(e, "Dn2CppObject*")};");
                args[i] = $"({target} ? dn2cpp_fnptr_for_runtime_delegate({target}) : nullptr)";
            }
            else if (CppTypes.CanExportDelegate(pts[i]))
            {
                // A managed delegate -> a native C function pointer, routed through the
                // persistent, GC-rooted per-delegate-type thunk pool — the SAME machinery
                // Marshal.GetFunctionPointerForDelegate<T> uses (CppEmitter.EmitMarshalFnPtr-
                // Thunks), never a synchronous thread-local slot.
                //
                // LIFETIME CONTRACT: the pool parks the delegate in a file-scope static
                // array (a Boehm root) for the program's lifetime and hands back a stable,
                // identity-deduplicated C function pointer. So the pointer stays valid after
                // THIS call returns — the native side may STORE it and invoke it on a later
                // frame (the collision-filter / error-callback idiom), which the transpiler
                // cannot statically rule out and which a slot restored on return would turn
                // into silent UB. The pool holds 8 distinct delegates per delegate TYPE
                // over the program lifetime (a reused delegate maps to one slot); a 9th
                // distinct delegate traps loudly (dn2cpp_fail) rather than corrupting
                // dispatch. Every delegate parameter marshals this way: the
                // qsort/apply/reduce synchronous idiom works too (the parked pointer is valid
                // during the call as well), at the cost of that bounded, loud capacity.
                var dgCls = pts[i].Class!;
                _c.NoteNativeDelegate(dgCls);
                // A null delegate marshals as native NULL — the standard "unregister the
                // callback" idiom — NOT the pool helper's ArgumentNullException, which is
                // correct only for the explicit Marshal.GetFunctionPointerForDelegate<T>
                // intrinsic. Spill to a temp so the operand is evaluated once and guard the
                // pool call on it.
                string dgTmp = NewTemp("Dn2CppObject*");
                Emit($"{dgTmp} = {Cast(e, "Dn2CppObject*")};");
                args[i] = $"({dgTmp} == nullptr ? (void*)nullptr "
                    + $": dn2cpp_fnptr_for_delegate_{dgCls.CppName}({dgTmp}))";
            }
            else if (pts[i].IsString)
            {
                // A string -> a NUL-terminated native buffer. The encoding is per-parameter:
                // [MarshalAs] forces it (LPWStr = UTF-16, LPStr = Ansi, LPUTF8Str = UTF-8),
                // else the method CharSet (CharSet.Unicode = UTF-16,
                // otherwise the default Ansi — the host code page). Ansi is the
                // real-.NET default: the system code page on Windows, UTF-8 on Unix.
                args[i] = CppTypes.StringMarshalEncoding(ma, charUnicode) switch
                {
                    CppTypes.PInvokeStrEnc.Unicode =>
                        $"((void*)dn2cpp_pinvoke_str_to_utf16({Cast(e, "Dn2CppString*")}))",
                    CppTypes.PInvokeStrEnc.Utf8 =>
                        $"((void*)dn2cpp_pinvoke_str_to_utf8({Cast(e, "Dn2CppString*")}))",
                    _ =>
                        $"((void*)dn2cpp_pinvoke_str_to_ansi({Cast(e, "Dn2CppString*")}))",
                };
            }
            else if (PInvokeStructBuffer.Element(pts[i], ma) is { } structure)
            {
                bool array = pts[i].Kind == TypeKind.SZArray;
                // For non-blittable records the actual element type selects
                // the field marshaller, including for an explicit ArraySubType.
                var (input, output) = PInvokeParamInOut(callee, i);
                args[i] = MarshalStructBuffer(structure, e, array, input || !output,
                    output || (!array && !input), ref writebacks);
            }
            else if (pts[i].Kind == TypeKind.SZArray && CppTypes.IsMarshalableNonBlittableStruct(pts[i].Element!))
            {
                var sc = pts[i].Element!.Class!;
                NotePInvokeMarshalStruct(sc);
                var (input, output) = PInvokeParamInOut(callee, i);
                string tn = CppTypes.MarshalStructName(sc);
                string arr = NewTemp("Dn2CppArrayN*");
                string count = NewTemp("size_t");
                string records = NewTemp(tn + "*");
                string buffer = NativeBuffer(i);
                Emit($"{arr} = {Cast(e, "Dn2CppArrayN*")};");
                Emit($"{count} = {arr} ? (size_t){arr}->length : 0;");
                Emit($"if ({count} > (size_t)INT32_MAX / sizeof({tn})) dn2cpp_overflow();");
                Emit($"if ({arr}) {buffer}.allocate({count} * sizeof({tn}));");
                Emit($"{records} = ({tn}*){buffer}.data;");
                Emit($"if ({records}) std::memset({records}, 0, {count} * sizeof({tn}));");
                GuardRecord(sc, i, records, count);
                string loop = $"for (size_t i = 0; i < {count}; ++i)";
                string managed = $"(({sc.CppStructName}*){arr}->data) + i";
                if (input || !output)
                    Emit($"{loop} dn2cpp_marshalin_{sc.CppName}({managed}, {records} + i);");
                if (output)
                {
                    string snapshot = records;
                    if (CppTypes.HasCallbackField(sc))
                    {
                        string saved = $"saved_callbacks_{i}";
                        Emit($"Dn2CppPInvokeBuffer {saved};");
                        Emit($"if ({count}) {{ {saved}.allocate({count} * sizeof({tn})); "
                            + $"std::memcpy({saved}.data, {records}, {count} * sizeof({tn})); }}");
                        snapshot = $"(({tn}*){saved}.data)";
                    }
                    WriteBack($"{loop} dn2cpp_marshalout_{sc.CppName}({records} + i, {managed}, {snapshot} + i);");
                }
                args[i] = records;
            }
            else if (pts[i].Kind == TypeKind.SZArray && pts[i].Element!.IsString)
            {
                // A by-value array uses its managed length for both directions,
                // independent of SizeParamIndex/SizeConst. An explicit element
                // encoding takes precedence over the importing method's CharSet.
                bool unicode = CppTypes.StringMarshalEncoding(pinv.ArrayDescriptor(i).SubType, charUnicode)
                    == CppTypes.PInvokeStrEnc.Unicode;
                // A string[] -> char** / char16_t**: a pointer array, each slot a
                // NUL-terminated ANSI (UTF-8 on Unix) or UTF-16 buffer (a
                // null element -> a null pointer, a null array -> a null pointer). The default
                // direction is [In] (encode each element in, no write-back). For [In,Out]/[Out]
                // the slots are decoded back after the call: spill the array and the
                // pointer buffer to temps, encode the input in unless the parameter is
                // [Out]-only, snapshot the pre-call pointers, pass the buffer, and decode each
                // slot's (possibly native-replaced) pointer into a fresh managed string written
                // back into the array. Only a slot the native REPLACED (its pointer differs from
                // the snapshot) is freed — a native heap pointer, matching .NET's
                // CoTaskMemFree-on-Unix ownership; an untouched slot still holds our GC buffer
                // and is never free()d. The native must heap-allocate (malloc/CoTaskMem) any
                // pointer it writes — exactly as a .NET-correct native does.
                (bool hasIn, bool hasOut) = PInvokeParamInOut(callee, i);
                bool copyIn = !(hasOut && !hasIn); // copy in unless [Out]-only
                string arr = NewTemp("Dn2CppArrayRef*");
                Emit($"{arr} = {Cast(e, "Dn2CppArrayRef*")};");
                string buf = NewTemp("void**");
                Emit($"{buf} = {(unicode
                    ? "dn2cpp_pinvoke_strarr_to_utf16"
                    : "dn2cpp_pinvoke_strarr_to_ansi")}({arr}, {(copyIn ? 1 : 0)});");
                args[i] = $"(void**){buf}";
                if (hasOut)
                {
                    // Snapshot the IN pointers before the native call (null array -> 0 length,
                    // and buf is null too, so the snapshot is null) so the write-back can tell a
                    // native-replaced slot from one still holding our GC-allocated buffer.
                    string inbuf = NewTemp("void**");
                    Emit($"{inbuf} = dn2cpp_pinvoke_ptrarr_dup({buf}, {arr} != nullptr ? {arr}->length : 0);");
                    WriteBack($"{(unicode ? "dn2cpp_pinvoke_strarr_from_utf16" : "dn2cpp_pinvoke_strarr_from_ansi")}({arr}, {buf}, {inbuf});");
                }
            }
            else if (pts[i].Kind == TypeKind.SZArray
                && pts[i].Element! is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char }
                && !charUnicode)
            {
                // An Ansi char[]: unlike a CharSet.Unicode char[] (the
                // blittable path below),.NET encodes the whole array to a NUL-terminated
                // UTF-8 buffer (the buffer length and array length diverge). Spill the
                // array to a temp, encode it (copying the input in unless the parameter is
                // [Out]-only), pass the buffer, and decode it back into the array after the
                // call iff the parameter is [Out]/[In,Out] — the default direction is [In]
                // (no write-back), exactly as real.NET marshals an array (probe-confirmed).
                (bool hasIn, bool hasOut) = PInvokeParamInOut(callee, i);
                bool copyIn = !(hasOut && !hasIn); // copy in unless [Out]-only
                string arr = NewTemp("Dn2CppArrayN*");
                Emit($"{arr} = {Cast(e, "Dn2CppArrayN*")};");
                string buf = NewTemp("void*");
                Emit($"{buf} = dn2cpp_pinvoke_chararr_to_ansi({arr}, {(copyIn ? 1 : 0)});");
                args[i] = buf;
                if (hasOut)
                    WriteBack($"dn2cpp_pinvoke_chararr_from_ansi({arr}, {buf});");
            }
            else if (pts[i].Kind == TypeKind.SZArray)
                //.NET pins the blittable array (no copy) and passes the element pointer,
                // so the native reads and writes the managed buffer whatever [In]/[Out]
                // the parameter carries. A blittable struct element is no different from
                // a primitive one: its packed Dn2CppArrayN stride is the native C array
                // layout. A null array marshals as a null pointer. e.Expr is a
                // single-assignment temp, so evaluating it twice in the null guard is
                // side-effect-free. A char[] under CharSet.Unicode reaches here too: its
                // packed char16_t data IS the 2-byte UTF-16 buffer, so the same data
                // pointer is passed and write-backs are likewise visible.
                args[i] = $"({e.Expr} == nullptr ? (void*)nullptr : {ArrayDataBasePtr(e, pts[i].Element!)})";
            else if (CppTypes.IsGuidPointerArgument(pts[i], ma))
            {
                string type = pts[i].Class!.CppStructName;
                string copy = NewTemp(type);
                Emit($"{copy} = {Cast(e, type)};");
                args[i] = "&" + copy;
            }
            else if (CppTypes.ByRefCharUnicode(pts[i], charUnicode, ma) is { } wide)
            {
                if (wide)
                {
                    // UTF-16 byrefs are pinned by .NET. Keep aliases and null
                    // byrefs intact. ldloca already points at the storage-width
                    // bytes of promoted slots on either byte order.
                    args[i] = Cast(e, "uint16_t*");
                }
                else
                {
                    if ((pinv.ImportAttributes & (MethodImportAttributes.BestFitMappingDisable
                        | MethodImportAttributes.ThrowOnUnmappableCharEnable)) != 0)
                        throw new NotSupportedException(Where($"parameter {i} needs non-default ANSI character conversion policy"));
                    var (input, output) = PInvokeParamInOut(callee, i);
                    string slot = NewTemp("void*");
                    string tmp = NewTemp("uint8_t");
                    string unit = NewTemp("char16_t");
                    Emit($"{slot} = {Cast(e, "void*")};");
                    Emit($"{tmp} = 0;");
                    if (input || !output)
                        Emit($"if ({slot}) {{ std::memcpy(&{unit}, {slot}, sizeof({unit})); {tmp} = dn2cpp_pinvoke_char_to_ansi({unit}); }}");
                    args[i] = $"({slot} ? &{tmp} : nullptr)";
                    if (output || !input)
                        WriteBack($"if ({slot}) {{ {unit} = dn2cpp_pinvoke_char_from_ansi({tmp}); std::memcpy({slot}, &{unit}, sizeof({unit})); }}");
                }
            }
            else if (CppTypes.ByRefBoolStorage(pts[i], ma) is { } width)
            {
                // A managed field is a byte even when the ABI uses a four-byte
                // BOOL. A promoted local is a whole evaluation-stack slot.
                var (input, output) = PInvokeParamInOut(callee, i);
                string pointer = e is { SlotAddr: true, CppType: "int32_t*" } ? "int32_t*" : "uint8_t*";
                string slot = NewTemp(pointer);
                string tmp = NewTemp(width);
                Emit($"{slot} = {Cast(e, pointer)};");
                Emit(input || !output ? $"{tmp} = ({slot} && *{slot}) ? 1 : 0;" : $"{tmp} = 0;");
                args[i] = $"({slot} ? &{tmp} : nullptr)";
                if (output || !input) WriteBack($"if ({slot}) *{slot} = {tmp} != 0 ? 1 : 0;");
            }
            else if (CppTypes.IsNativeDecimal(pts[i]))
                args[i] = Cast(e, "Dn2CppDecimal");
            else if (CppTypes.IsBlittableStruct(pts[i]))
                // A blittable value struct is passed by value: its C++ value already has
                // the standard layout t_<Name> matching the native struct (Cast is a
                // no-op, the stack value's type is already t_<Name>).
                args[i] = Cast(e, pts[i].Class!.CppStructName);
            else if (CppTypes.IsMarshalableNonBlittableStruct(pts[i]))
            {
                // A non-blittable but marshalable value struct (string/bool/blittable/
                // nested-blittable fields) passed BY VALUE [In]. The managed t_<Name> layout
                // differs field for field (a string is a Dn2CppString*, a bool is 1 byte
                // against the 4-byte Win32 BOOL), so a raw copy would corrupt the native
                // struct. (Sub-word integers are at their real width on both sides.) Spill
                // the managed value to an addressable local, marshal it field by field into
                // a native tn_<Name> local, and pass that by value. No write-back (a by-value
                // struct is [In]). The caller cleans up every converted field.
                var sc = pts[i].Class!;
                NotePInvokeMarshalStruct(sc);
                string mloc = NewTemp(sc.CppStructName);
                Emit($"{mloc} = {Cast(e, sc.CppStructName)};");
                string nloc = NewTemp(CppTypes.MarshalStructName(sc));
                Emit($"{nloc} = {{}};");
                GuardRecord(sc, i, "&" + nloc);
                Emit($"dn2cpp_marshalin_{sc.CppName}(&{mloc}, &{nloc});");
                args[i] = nloc;
            }
            else if (pts[i].Kind == TypeKind.Primitive && pts[i].Primitive == PrimitiveTypeCode.Boolean)
                // bool -> 4-byte Win32 BOOL by default, or the 1-byte width an
                // explicit [MarshalAs(I1)] forces. The managed bool is already
                // an int32 holding exactly 0/1, so narrowing to the native width is value-
                // preserving.
                args[i] = Cast(e, (ma is { } bm ? CppTypes.BoolMarshalCType(bm) : null) ?? "int32_t");
            else if (pts[i].Kind == TypeKind.Primitive && pts[i].Primitive == PrimitiveTypeCode.Char)
                // char -> 1 byte (default/Ansi: the first byte of its UTF-8 encoding) or
                // 2 bytes (CharSet.Unicode: the raw UTF-16 code unit). The managed char is
                // an int32 holding the 16-bit code unit; narrow to char16_t first.
                args[i] = charUnicode
                    ? Cast(e, "uint16_t")
                    : $"dn2cpp_pinvoke_char_to_ansi({Cast(e, "char16_t")})";
            else if (pts[i].Kind == TypeKind.Class
                && pts[i].Class?.FullName == "System.Text.StringBuilder")
            {
                // NativeAOT defaults StringBuilder to [In, Out] only when
                // neither direction is explicit.
                var (input, output) = PInvokeParamInOut(callee, i);
                string sbTmp = NewTemp("Dn2CppStringBuilder*");
                Emit($"{sbTmp} = {Cast(e, "Dn2CppStringBuilder*")};");
                string buf = NewTemp("void*");
                Emit($"{buf} = dn2cpp_pinvoke_sb_to_buffer({sbTmp}, {(charUnicode ? 1 : 0)}, {(input || !output ? "true" : "false")});");
                args[i] = buf;
                if (output || !input)
                    WriteBack($"dn2cpp_pinvoke_sb_from_buffer({sbTmp}, {buf}, {(charUnicode ? 1 : 0)});");
            }
            else if (pts[i].Kind == TypeKind.ByRef && pts[i].Element!.IsString)
            {
                var (input, output) = PInvokeParamInOut(callee, i);
                int enc = (int)CppTypes.StringMarshalEncoding(ma, charUnicode);
                string slot = NewTemp("Dn2CppString**");
                Emit($"{slot} = dn2cpp_null_check((Dn2CppString**)({SlotAddressForAccess(e, "Dn2CppString*")}));");
                string buffer = NativeBuffer(i);
                if (input || !output)
                    Emit($"{buffer}.from_string((Dn2CppString*)dn2cpp_byref_load_ref({slot}), {enc});");
                args[i] = $"&{buffer}.data";
                if (output || !input)
                    WriteBack($"dn2cpp_store_release({slot}, {buffer}.to_string({enc})); "
                        + $"dn2cpp_gc_write_barrier_if_heap({slot});");
            }
            else if (pts[i].Kind == TypeKind.ByRef
                && CppTypes.PInvokeByRefNativeType(pts[i].Element!) is { } brt)
                // A ref/out/in of a blittable type:.NET pins the location and
                // passes its address with no copy, so the native reads/writes the managed
                // storage directly — write-backs (out / ref) are automatically visible and
                // need no post-call decode. The managed byref is already a pointer to the
                // element's native-layout storage; cast it to the native element pointer.
                args[i] = Cast(e, brt);
            else if (CppTypes.IsFormattedClassArgument(pts[i]) || pts[i].Kind == TypeKind.ByRef
                && CppTypes.IsMarshalableNonBlittableStruct(pts[i].Element!))
            {
                // A formatted class defaults to [In]. A byref struct
                // defaults to [In, Out]. Use a separate native buffer and
                // snapshot input callback pointers before any possible replacement.
                bool referenceType = pts[i].Kind == TypeKind.Class;
                var sc = (referenceType ? pts[i] : pts[i].Element!).Class!;
                NotePInvokeMarshalStruct(sc);
                (bool hasIn, bool hasOut) = PInvokeParamInOut(callee, i);
                bool copyIn = hasIn || !hasOut;     // copy in unless [Out]-only
                bool writeBack = hasOut || (!referenceType && !hasIn);
                string mptr = NewTemp(sc.CppStructName + "*");
                Emit($"{mptr} = {Cast(e, sc.CppStructName + "*")};");
                string nloc = NewTemp(CppTypes.MarshalStructName(sc));
                string insnap = NewTemp(CppTypes.MarshalStructName(sc));
                Emit($"{nloc} = {{}};");
                GuardRecord(sc, i, "&" + nloc);
                if (copyIn)
                    Emit($"if ({mptr}) dn2cpp_marshalin_{sc.CppName}({mptr}, &{nloc});");
                Emit($"{insnap} = {nloc};");
                args[i] = $"({mptr} ? &{nloc} : nullptr)";
                if (writeBack)
                    WriteBack($"if ({mptr}) dn2cpp_marshalout_{sc.CppName}(&{nloc}, {mptr}, &{insnap});");
            }
            else
                // A blittable scalar at its precise native width. (An integer/enum
                // [MarshalAs] never reaches here — validation rejects it as a carve-out,
                // since.NET requires a matching width and a mismatch is illegal.)
                args[i] = Cast(e, CppTypes.NativeAbiType(pts[i])!);
        }

        if (bufferScope) WriteBack("}");
        string? swappedResult = null;
        if (!pinv.PreserveSig)
        {
            // A void method still checks HRESULT but has no trailing out slot.
            swappedResult = ret.IsVoid ? "" : NewTemp(CppTypes.PInvokeNativeType(ret, true, charUnicode, retMa)!);
            if (!ret.IsVoid)
            {
                Emit($"{swappedResult} = {{}};");
                args[^1] = "&" + swappedResult;
            }
        }
        string function;
        if (direct)
        {
            function = pinv.CppAlias(callee.Signature);
        }
        else
        {
            string fp = NewTemp("void*");
            string cache = _c.NoteLazyPInvokeCall(callee);
            var (nativeRet, parameters) = pinv.NativeSignature(callee.Signature);
            string nativeParams = string.Join(", ", parameters);
            if (nativeParams.Length == 0)
                nativeParams = "void";
            Emit($"{fp} = {cache}.load(std::memory_order_acquire);");
            Emit($"if ({fp} == nullptr) {{");
            int searchPath = pinv.DefaultDllImportSearchPath.GetValueOrDefault();
            int spelling = (pinv.ImportAttributes & System.Reflection.MethodImportAttributes.ExactSpelling) != 0
                ? 0 : charUnicode ? 1 : 2;
            string resolved = NewTemp("void*");
            string expected = NewTemp("void*");
            var callingConvention = pinv.ImportAttributes & MethodImportAttributes.CallingConventionMask;
            string stdcallBytes = "";
            if (_c.TargetsX86Desktop &&
                callingConvention is MethodImportAttributes.CallingConventionWinApi or MethodImportAttributes.CallingConventionStdCall)
            {
                // Decorated names use the marshalled signature, including an
                // HRESULT return slot. Each argument occupies whole x86 words.
                stdcallBytes = parameters.Length == 0 ? ", 0" : ", " + string.Join(" + ",
                    parameters.Select(p => $"((sizeof({p}) + 3u) & ~3u)"));
            }
            Emit($"    {resolved} = dn2cpp_pinvoke_resolve(\"{CppString(pinv.ModuleName)}\", "
                + $"\"{CppString(pinv.EntryPoint)}\", \"{CppString(callee.Module.AssemblyName)}\", "
                + $"{(pinv.DefaultDllImportSearchPath.HasValue ? 1 : 0)}, {searchPath}, {spelling}{stdcallBytes});");
            Emit($"    {expected} = nullptr;");
            Emit($"    if ({cache}.compare_exchange_strong({expected}, {resolved}, "
                + "std::memory_order_acq_rel, std::memory_order_acquire))");
            Emit($"        {fp} = {resolved};");
            Emit("    else");
            Emit($"        {fp} = {expected};");
            Emit("}");
            string convention = callingConvention switch
            {
                MethodImportAttributes.CallingConventionCDecl => "DN2CPP_WIN32_CDECL ",
                MethodImportAttributes.CallingConventionWinApi or MethodImportAttributes.CallingConventionStdCall =>
                    "DN2CPP_WIN32_STDCALL ",
                _ => ""
            };
            function = $"(({nativeRet} ({convention}*)({nativeParams})){fp})";
        }

        for (int i = 0; i < pts.Length; ++i)
            if (pts[i].IsFunctionPointer)
                Emit($"dn2cpp_native_task_submit((void*)({args[i]}));");

        if (_c.TargetsApple && ObjectiveCMessageSend(pinv) is >= 0 and var send)
        {
            function = $"dn2cpp_objc_message_send({send}, {function})";
            if (IsCoreLibVersionSend(callee, send))
            {
                args = [function, .. args];
                function = "dn2cpp_objc_os_version";
            }
            WriteBack("dn2cpp_objc_throw_pending();");
        }
        bool setLastError = (pinv.ImportAttributes
            & System.Reflection.MethodImportAttributes.SetLastError) != 0;
        string call = CppEmitter.NativeImportCall(function, args, setLastError);

        // Saving the last error must precede any conversion or free.
        void EmitPostCallWritebacks()
        {
            if (writebacks is not null)
                foreach (string line in writebacks)
                    Emit(line);
        }

        if (handles is not null || CppTypes.IsOwnedHandle(ret) || swappedResult is not null)
        {
            call = EmitProtectedNativeCall(ret, call, handles, charUnicode, retMa, swappedResult);
            EmitPostCallWritebacks();
            if (ret.IsVoid)
                return;
        }
        else if (setLastError || writebacks is not null)
        {
            if (ret.IsVoid)
            {
                Emit(call + ";");
                EmitPostCallWritebacks();
                return;
            }
            // The call must finish before write-backs and return conversion.
            string raw = NewTemp(CppTypes.PInvokeNativeType(ret, isReturn: true, charUnicode, retMa)!);
            Emit($"{raw} = {call};");
            EmitPostCallWritebacks();
            call = raw;
        }

        // P/Invoke converts null function pointers to null delegates. The
        // explicit Marshal API instead rejects a null address.
        if (CppTypes.CanImportDelegate(ret))
        {
            var cls = MarshalFnPtrDelegateClass(ret, import: true);
            string ptr = NewTemp("void*");
            Emit($"{ptr} = {call};");
            call = $"({cls.CppStructName}*)({ptr} ? dn2cpp_delegate_for_fnptr_{cls.CppName}({ptr}) : nullptr)";
        }
        else if (ret.IsString)
        {
            // The return decode mirrors the arg encoding: [MarshalAs] forces it (LPWStr =
            // UTF-16, LPStr = Ansi, LPUTF8Str = UTF-8), else the method CharSet.
            // Ansi = the host code page on Windows, UTF-8 on Unix.
            call = CppTypes.StringMarshalEncoding(retMa, charUnicode) switch
            {
                CppTypes.PInvokeStrEnc.Unicode => $"dn2cpp_pinvoke_str_from_utf16((char16_t*)({call}))",
                CppTypes.PInvokeStrEnc.Utf8 => $"dn2cpp_pinvoke_str_from_utf8((char*)({call}))",
                _ => $"dn2cpp_pinvoke_str_from_ansi((char*)({call}))",
            };
        }
        // A bool return: the native call yields a 4-byte Win32 BOOL;.NET normalizes any
        // non-zero value to managed true (1) and zero to false (0), so the managed bool
        // is a clean 0/1.
        else if (ret.Kind == TypeKind.Primitive && ret.Primitive == PrimitiveTypeCode.Boolean)
            call = $"((({call}) != 0) ? 1 : 0)";
        // A char return: the native call yields 1 byte (default/Ansi: decode as UTF-8, so
        // any 0x80-0xFF byte -> U+FFFD) or 2 bytes (CharSet.Unicode: the raw UTF-16 code
        // unit). EmitCallResult then pushes it as the int32 char value.
        else if (ret.Kind == TypeKind.Primitive && ret.Primitive == PrimitiveTypeCode.Char)
            call = charUnicode
                ? $"((char16_t)({call}))"
                : $"dn2cpp_pinvoke_char_from_ansi((uint8_t)({call}))";
        EmitCallResult(callee, call);
    }

    private static string CppString(string value) => value
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);

    /// <summary>The <c>[In]</c>/<c>[Out]</c> directional attributes on the
    /// <paramref name="paramIndex"/>-th P/Invoke parameter, read from the Parameter
    /// table by sequence number (1-based; 0 is the return); a metadata shape we cannot
    /// read yields (false, false). Each copy-marshalled parameter applies its own
    /// default to (false, false): an Ansi char[] or string[] array reference is [In]
    /// (copied in unless [Out]-only, decoded back only when <c>[Out]</c> is set), and a
    /// by-reference non-blittable struct is [In,Out].</summary>
    private (bool hasIn, bool hasOut) PInvokeParamInOut(MethodInfo callee, int paramIndex)
    {
        try
        {
            var reader = callee.Module.Reader;
            var md = reader.GetMethodDefinition(callee.Handle);
            foreach (var ph in md.GetParameters())
            {
                var p = reader.GetParameter(ph);
                if (p.SequenceNumber == paramIndex + 1)
                    return ((p.Attributes & System.Reflection.ParameterAttributes.In) != 0,
                            (p.Attributes & System.Reflection.ParameterAttributes.Out) != 0);
            }
        }
        catch (Exception e) when (!Compilation.IsMustEscape(e))
        {
            // A metadata shape we can't read yields (false, false), which each
            // caller maps to its own default.
        }
        return (false, false);
    }

    internal static string FnPtrType(MethodInfo callee, string? receiverType = null)
    {
        string retC = callee.Signature.ReturnType.IsVoid ? "void" : CppTypes.Of(callee.Signature.ReturnType);
        var paramCs = new List<string> { receiverType ?? callee.DeclaringClass.CppStructName + "*" };
        paramCs.AddRange(callee.Signature.ParameterTypes.Select(CppTypes.Of));
        return $"{retC} (*)({string.Join(", ", paramCs)})";
    }

    /// <summary>Pops call arguments (last-pushed first) and returns them in
    /// declaration order, cast to the callee's parameter types. Also records the
    /// post-call slot fixups for sub-word byref args (see
    /// <see cref="NoteByRefSlotFixup"/>); the call-emitting caller flushes them
    /// with <see cref="EmitByRefSlotFixups"/> right after the call.</summary>
    private List<string> PopArgs(MethodInfo callee, bool hasThis)
    {
        _byRefSlotFixups.Clear();
        var ps = callee.Signature.ParameterTypes;
        var args = new string[ps.Length + (hasThis ? 1 : 0)];
        for (int i = ps.Length - 1; i >= 0; i--)
        {
            var entry = Pop();
            args[i + (hasThis ? 1 : 0)] = CoerceTo(entry, ps[i], CppTypes.Of(ps[i]));
            NoteByRefSlotFixup(entry, ps[i]);
        }
        if (hasThis)
        {
            // A bare `foreach ((IEnumerable<T>)arr)` calls IEnumerable<T>.GetEnumerator
            // with the array itself as the receiver (Roslyn elides the interface-typed
            // local), so the `this` slot is also an array->IEnumerable<T> coercion.
            var receiver = Pop();
            // Retained mapped bodies use the callable declaration's receiver ABI,
            // not an emitted managed struct layout.
            string receiverType = CoreIntrinsics.IsScalarNumericLeaf(callee)
                || callee.DeclaringClass.FullName is "System.Text.StringBuilder" or "System.Threading.CancellationTokenSource"
                || CoreIntrinsics.IsConsumingEnumerable(callee.DeclaringClass, callee.Name)
                || CoreIntrinsics.IsTaskFactoryManagedBody(callee)
                || CoreIntrinsics.IsManagedPlatformBody(callee)
                || CoreIntrinsics.IsTaskSchedulerMember(callee) || CoreIntrinsics.IsTaskLifecycle(callee)
                || CoreIntrinsics.IsDateTimeCultureManagedBody(callee)
                || CoreIntrinsics.IsThreadPoolIdentityGetter(callee)
                || CoreIntrinsics.IsThreadWaitManagedBody(callee)
                || CoreIntrinsics.IsTextInfoMappedBody(callee)
                || CoreIntrinsics.IsReflectionManagedBody(callee)
                || CoreIntrinsics.BrRuntimeTypeHandleConstructName.Matches(callee)
                || CoreIntrinsics.BrStringRawByteReference.Matches(callee)
                || CoreIntrinsics.IsStringOrdinalHashBody(callee)
                || CoreIntrinsics.IsStringNormalizationBody(callee)
                ? ReceiverCppType(callee.DeclaringClass)
                : callee.DeclaringClass.CppStructName + "*";
            args[0] = CoerceTo(receiver, TypeDesc.MakeClass(callee.DeclaringClass), receiverType);
        }
        return args.ToList();
    }

    private readonly List<string> _byRefSlotFixups = new();

    /// <summary>Records the post-call re-normalization for a byref argument whose
    /// pointee is a sub-word primitive (or narrow enum) but whose backing storage
    /// is an int32-promoted local/arg slot (an ldloca/ldarga pointer, marked
    /// <see cref="StackEntry.SlotAddr"/>, typed <c>int32_t*</c>). The callee
    /// writes only the storage-width low bytes (<c>*(int16_t*)p = v</c>), so the
    /// slot's upper bytes go stale — a later read of the slot must see the
    /// sign/zero-extended value (IL defines ldloc of an int16 local as
    /// sign-extending), e.g. `short.Parse` writing -1234 through `out short`
    /// must not read back as 64302. The SlotAddr provenance is required, not
    /// just the pointer type: an Unsafe-reinterpreted buffer pointer (a span's
    /// `ref char` viewed as `ref byte`) can carry the same C++ pointer type, and
    /// rewriting four bytes there would stomp neighboring elements. Pointers
    /// already at storage width (array elements, span refs, real-width struct
    /// fields) don't match the promoted-slot pointer type and need no fixup.</summary>
    private void NoteByRefSlotFixup(StackEntry arg, TypeDesc param)
    {
        if (param is not { Kind: TypeKind.ByRef, Element: { } el })
            return;
        string st = CppTypes.StorageOf(el);
        string ct = CppTypes.Of(el);
        if (st == ct || arg.Kind != StackKind.Ptr || !arg.SlotAddr || arg.CppType != ct + "*")
            return;
        _byRefSlotFixups.Add($"*({ct}*)({arg.Expr}) = ({ct})(*({st}*)({arg.Expr}));");
    }

    /// <summary>Emits (and clears) the pending byref slot fixups recorded by the
    /// last <see cref="PopArgs"/>. Must run right after the call expression is
    /// emitted (Push spills eagerly, so the call has executed by then).</summary>
    private void EmitByRefSlotFixups()
    {
        foreach (string fixup in _byRefSlotFixups)
            Emit(fixup);
        _byRefSlotFixups.Clear();
    }

    /// <summary>Best-effort name of a newobj target type, for diagnostics.</summary>
    private string NewobjTypeName(EntityHandle handle)
    {
        if (handle.Kind == HandleKind.MemberReference
            && _c.MemberRefParentTypeName(_module, (MemberReferenceHandle)handle) is { } n)
            return n;
        // A within-assembly ctor (e.g. CoreLib's own `new string(...)`) is a MethodDef;
        // resolve its declaring type so intrinsic-type interception still fires.
        if (handle.Kind == HandleKind.MethodDefinition)
        {
            var cls = ResolveMethodDef((MethodDefinitionHandle)handle).DeclaringClass;
            // Nested-qualified only, never the adopted-async BCL key: `.ctor` is outside the
            // adopted contract, and answering the key here would let an adopted task type's
            // own ctor match a BCL-name-keyed arm (the cold-Task one takes MethodDefs) and
            // be lowered with foreign operand semantics.
            return cls.IntrinsicCppName is not null ? _c.NestedIntrinsicDispatchName(cls) : cls.FullName;
        }
        return handle.Kind.ToString();
    }

    /// <summary>Decode a ctor token's signature from whichever form it resolves to: a
    /// MemberRef when the newobj sits in an app assembly, a MethodDef when it sits in
    /// CoreLib itself.</summary>
    private MethodSignature<TypeDesc> DecodeCtorSignature(EntityHandle handle) =>
        handle.Kind == HandleKind.MemberReference
            ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                .DecodeMethodSignature(_c.SigProvider, _method.Context)
            : _reader.GetMethodDefinition((MethodDefinitionHandle)handle)
                .DecodeSignature(_c.SigProvider, _method.Context);

    private void EmitDateTimeManagedConstructor(EntityHandle handle, string kind)
    {
        var constructor = handle.Kind == HandleKind.MethodDefinition
            ? ResolveMethodDef((MethodDefinitionHandle)handle)
            : _c.ResolveMemberRefMethod(_module, (MemberReferenceHandle)handle, _method.Context);
        if (constructor.Name != ".ctor" || !CoreIntrinsics.IsDateTimeManagedBody(constructor))
            throw new NotSupportedException($"{kind} constructor requires its exact CoreLib declaration");
        EmitDateTimeManagedConstructor(constructor);
    }

    /// <summary>Box a BlockingCollection&lt;T&gt; element into the uniform Dn2CppObject*
    /// slot: a reference T passes through directly; a value-type T is boxed (via an
    /// addressable temp of the exact unboxed layout).</summary>
    private string BlockingCollBoxElement(TypeDesc elemT, StackEntry val)
    {
        if (CppTypes.KindOf(elemT) == StackKind.Ref)
            return $"(Dn2CppObject*)({val.Expr})";
        string ct = CppTypes.Of(elemT);
        string ti = TypeInfoExpr(elemT)
            ?? throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: BlockingCollection<{elemT}> element has no boxable type-info");
        string tmp = NewTemp(ct);
        Emit($"{tmp} = {Cast(val, ct)};");
        return BoxValue(elemT, ti, tmp);
    }

    /// <summary>The element read out of a boxed BlockingCollection&lt;T&gt; slot: a
    /// reference T casts; a value-type T unboxes. Returns the (stack kind, C++ type,
    /// expression) the caller pushes.</summary>
    private (StackKind kind, string ct, string expr) BlockingCollUnboxElement(TypeDesc elemT, string boxedExpr)
    {
        string ct = CppTypes.Of(elemT);
        if (CppTypes.KindOf(elemT) == StackKind.Ref)
            return (StackKind.Ref, ct, $"({ct})({boxedExpr})");
        string ti = TypeInfoExpr(elemT)
            ?? throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: BlockingCollection<{elemT}> element has no boxable type-info");
        return (CppTypes.KindOf(elemT), ct, $"*(({ct}*)dn2cpp_unbox({boxedExpr}, {ti}))");
    }

    // Object and Lock need only a header, each with its own runtime identity.
    private void EmitHeaderOnlyObject(string typeName)
    {
        string typeInfo = CoreIntrinsics.RuntimeTypeInfoSymbol(typeName)
            ?? throw new InvalidOperationException($"{typeName} has no runtime type-info");
        string obj = NewTemp("Dn2CppObject*");
        Emit($"{obj} = (Dn2CppObject*)dn2cpp_alloc(sizeof(Dn2CppObject));");
        Emit($"{obj}->type = {typeInfo};");
        PushEntry(new StackEntry(obj, StackKind.Ref, "Dn2CppObject*"));
    }

    // Check the IL call site independently of the selected intrinsic. A missed
    // argument can otherwise become the receiver of a subsequent field store.
    private void TranslateNewobj(Instruction insn)
    {
        var handle = SRME.EntityHandle(insn.Token);
        var signature = handle.Kind switch
        {
            HandleKind.MemberReference => _reader.GetMemberReference((MemberReferenceHandle)handle).Signature,
            HandleKind.MethodDefinition => _reader.GetMethodDefinition((MethodDefinitionHandle)handle).Signature,
            _ => throw new BadImageFormatException($"Invalid newobj token 0x{insn.Token:x8}"),
        };
        var blob = _reader.GetBlobReader(signature);
        var header = blob.ReadSignatureHeader();
        if (header.Kind != SignatureKind.Method || !header.IsInstance || header.IsGeneric)
            throw new BadImageFormatException($"Invalid newobj signature at IL_{insn.Offset:x4}");
        int arguments = blob.ReadCompressedInteger();
        int before = _stack.Count;
        if (arguments > before)
            throw new BadImageFormatException($"IL_{insn.Offset:x4}: newobj stack underflow (parameters {arguments}, depth {before})");
        LowerNewobj(insn, handle);
        int expected = before - arguments + 1;
        if (_stack.Count != expected)
            throw new InvalidOperationException(
                $"{_method.DeclaringClass.FullName}.{_method.Name} IL_{insn.Offset:x4}: " +
                $"newobj 0x{insn.Token:x8} expected IL stack depth {expected}, got {_stack.Count} " +
                $"(initial depth {before}, parameters {arguments})");
    }

    private void LowerNewobj(Instruction insn, EntityHandle handle)
    {
        if (_pendingClosedDelegate is { } pending && pending.Offset != insn.Offset)
            ThrowSharedTaint("ldftn", "non-adjacent delegate constructor");
        // The raw ctor token, for rgctx slot keying (verified before use).
        _callSiteToken = insn.Token;
        TaintCanonicalVectorOperation(handle, includeFixed: false);
        if (_c.TryResolveTaskFactoryBody(_module, handle, _method.Context) is { Name: ".ctor" } factoryCtor)
        {
            var arguments = PopArgs(factoryCtor, hasThis: false);
            TypeDesc factoryType = TypeDesc.MakeClass(factoryCtor.DeclaringClass);
            string type = SharedTrial && Compilation.ContainsCanonPlaceholder(factoryType)
                ? "(const Dn2CppTypeInfo*)" + RgctxSlotAccess(RgctxSlotKind.TaskTypeInfo,
                    insn.Token, "task factory typeinfo", factoryType)
                : TypeInfoExpr(factoryType)
                    ?? throw new InvalidOperationException("TaskFactory constructor requires its runtime type");
            string instance = NewTemp("Dn2CppTaskFactory*");
            Emit($"{instance} = (Dn2CppTaskFactory*)dn2cpp_alloc(sizeof(Dn2CppTaskFactory));");
            Emit($"{instance}->type = {type};");
            arguments.Insert(0, instance);
            Emit($"{DirectCall(factoryCtor, arguments, ReceiverFact.NonNull)};");
            _stack.Add(new StackEntry(instance, StackKind.Ref, "Dn2CppTaskFactory*", StaticType: factoryType));
            return;
        }
        var promiseCtor = handle.Kind == HandleKind.MemberReference
            ? _c.TryResolveTaskLifecycleReference(_module, (MemberReferenceHandle)handle, _method.Context)
            : handle.Kind == HandleKind.MethodDefinition
                && CoreIntrinsics.IsTaskLifecycle(ResolveMethodDef((MethodDefinitionHandle)handle))
                    ? ResolveMethodDef((MethodDefinitionHandle)handle) : null;
        if (promiseCtor is { Name: ".ctor" })
        {
            var arguments = PopArgs(promiseCtor, hasThis: false);
            string task = NewTemp("Dn2CppTask*");
            Emit($"{task} = (Dn2CppTask*)dn2cpp_alloc(sizeof(Dn2CppTask));");
            Emit($"{task}->type = {TaskTypeInfo(TypeDesc.MakeClass(promiseCtor.DeclaringClass))};");
            arguments.Insert(0, task);
            Emit($"{DirectCall(promiseCtor, arguments, ReceiverFact.NonNull)};");
            _stack.Add(new StackEntry(task, StackKind.Ref, "Dn2CppTask*",
                StaticType: TypeDesc.MakeClass(promiseCtor.DeclaringClass)));
            return;
        }
        if (handle.Kind == HandleKind.MemberReference)
        {
            var mr = _reader.GetMemberReference((MemberReferenceHandle)handle);
            if (mr.Parent.Kind == HandleKind.TypeSpecification)
            {
                var parent = _reader.GetTypeSpecification((TypeSpecificationHandle)mr.Parent).DecodeSignature(_c.SigProvider, _method.Context);
                if (parent.Kind == TypeKind.MDArray)
                {
                    TranslateArrayConstructor(parent, mr);
                    return;
                }
                _c.NoteIntrinsicOwner(parent.Class);
            }
            // A runtime constructor can bypass ordinary ctor resolution. Resolve
            // the defining module, not the facade named by an AssemblyRef.
            else if (mr.Parent.Kind == HandleKind.TypeReference && _c.Phase == EmitPhase.Emission)
                _c.NoteIntrinsicOwner(_c.ResolveTypeRef(_module, (TypeReferenceHandle)mr.Parent)?.Class);
        }

        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var typedHandleCtor
            && typedHandleCtor.Parent.Kind == HandleKind.TypeSpecification
            && _reader.GetTypeSpecification((TypeSpecificationHandle)typedHandleCtor.Parent)
                .DecodeSignature(_c.SigProvider, _method.Context)
                is { Kind: TypeKind.Class, Class: { } typedHandleOwner }
            && IsTypedGCHandle(typedHandleOwner))
        {
            string name = _reader.GetString(typedHandleCtor.Name);
            if (name != ".ctor")
                throw new NotSupportedException($"{typedHandleOwner.FullName}::{name}: typed GCHandle newobj requires a constructor");
            var sig = _c.DecodeTypedGCHandleMember(_module, typedHandleCtor, _method.Context, typedHandleOwner);
            Push(StackKind.Struct, "Dn2CppGCHandle", TypedGCHandleCtor(typedHandleOwner, sig));
            return;
        }

        // new Vector64/128/256/512<T>(...) / new Vector<T>(...) — intrinsic value types,
        // so the ctor doesn't resolve to a transpilable method. The ctor shapes (broadcast
        // scalar / array / span) are a subset of the Create static-helper shapes, so route
        // the newobj-expression form through the same software-vector construction.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var nvmr
            && nvmr.Parent.Kind == HandleKind.TypeSpecification
            && _reader.GetTypeSpecification((TypeSpecificationHandle)nvmr.Parent).DecodeSignature(_c.SigProvider, _method.Context)
                is { Kind: TypeKind.Class, Class: { IntrinsicCppName: { } nvicn } nvcls }
            && nvicn.StartsWith("Dn2CppVector", StringComparison.Ordinal)
            && nvcls.Context.TypeArgs.Length == 1)
        {
            var nvsig = nvmr.DecodeMethodSignature(_c.SigProvider, nvcls.Context);
            if (TryEmitVectorOp(nvicn, VecWidthBytes(nvicn), nvcls.Context.TypeArgs[0], "Create", nvsig, null))
                return;
            throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: new {nvcls.FullName} ctor shape is not supported");
        }

        // new ValueTask<T>(IValueTaskSource<T> source, short token) — the
        // IValueTaskSource-backed form (RandomAccess' ThreadPoolValueTaskSource
        // read/write scheduler constructs it). The dn2cpp ValueTask is always a
        // {task} struct, so bridge the source onto a real pending task:
        // dn2cpp_vts_task keeps the slots resolved at this site, and the runtime reads
        // the source directly until an await, wait or AsTask needs the task, then
        // registers a continuation through OnCompleted that completes it with
        // GetResult's value or its thrown fault. Matched before the 1-arg forms
        // below; the reach twin is Compilation.ReachValueTaskSourceBridge.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var bvmr
            && bvmr.Parent.Kind == HandleKind.TypeSpecification
            && _reader.GetTypeSpecification((TypeSpecificationHandle)bvmr.Parent).DecodeSignature(_c.SigProvider, _method.Context)
                is { Kind: TypeKind.Class, Class: { } bvcls }
            && _c.GenericDefFullName(bvcls) == "System.Threading.Tasks.ValueTask"
            && bvmr.DecodeMethodSignature(_c.SigProvider, bvcls.Context).ParameterTypes is
                [{ Kind: TypeKind.Class, Class: { IsInterface: true } bvItf },
                 { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int16 }])
        {
            EmitValueTaskSourceCtor(bvItf);
            return;
        }
        // The same source-backed ctor on the NON-generic ValueTask reached
        // intra-corelib is a MethodDef token (mirroring the (Task) forms below).
        if (handle.Kind == HandleKind.MethodDefinition
            && ResolveMethodDef((MethodDefinitionHandle)handle) is { } bvmd
            && bvmd.DeclaringClass.FullName == "System.Threading.Tasks.ValueTask"
            && bvmd.Signature.ParameterTypes is
                [{ Kind: TypeKind.Class, Class: { IsInterface: true } bvItf2 },
                 { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int16 }])
        {
            EmitValueTaskSourceCtor(bvItf2);
            return;
        }
        // ...and written by a NON-CoreLib assembly it is a MemberRef on the plain
        // (non-generic) ValueTask TypeRef — neither the TypeSpec form above (which only
        // matches the generic ValueTask<T>) nor the MethodDef form (CoreLib's own code)
        // sees it. Every `async IAsyncEnumerable<T>` iterator emits exactly this: the
        // state machine's IAsyncDisposable.DisposeAsync ends in
        // `newobj ValueTask::.ctor(IValueTaskSource, int16)` over the iterator itself.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var bvrr
            && bvrr.Parent.Kind == HandleKind.TypeReference
            && NewobjTypeName(handle) == "System.Threading.Tasks.ValueTask"
            && bvrr.DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes is
                [{ Kind: TypeKind.Class, Class: { IsInterface: true } bvItf3 },
                 { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int16 }])
        {
            EmitValueTaskSourceCtor(bvItf3);
            return;
        }
        // new ValueTask<T>(T result) / new ValueTask<T>(Task<T>) / new ValueTask(Task)
        // — ValueTask is intrinsic, so its ctor would not resolve to
        // a transpilable method. A Task operand is carried directly; a sync result
        // becomes a pre-completed task.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var vmr
            && vmr.Parent.Kind == HandleKind.TypeSpecification
            && _reader.GetTypeSpecification((TypeSpecificationHandle)vmr.Parent).DecodeSignature(_c.SigProvider, _method.Context)
                is { Kind: TypeKind.Class, Class: { } vcls }
            && _c.GenericDefFullName(vcls) == "System.Threading.Tasks.ValueTask")
        {
            var vsig = vmr.DecodeMethodSignature(_c.SigProvider, vcls.Context);
            var arg = Pop();
            bool fromTask = ValueTaskWrapsTask(vsig, handle);
            string task = fromTask
                ? $"(Dn2CppTask*)({arg.Expr})"
                : StampTask(TaskFromResult(arg, vcls.Context.TypeArgs[0]), TaskTypeForResult(vcls.Context.TypeArgs[0]));
            Push(StackKind.Struct, "Dn2CppValueTask", ValueTaskConstruction(task, fromTask));
            return;
        }
        // The same `new ValueTask(Task)` reached intra-assembly (CoreLib's own code,
        // e.g. the base Stream.WriteAsync(ReadOnlyMemory<byte>) bridging body and the
        // MemoryStream.WriteAsync cancel/catch arms) is a MethodDefinition token on
        // the non-generic ValueTask TypeDef, which the TypeSpec form above never
        // sees. (The generic `new ValueTask<T>(...)` is always a TypeSpec MemberRef,
        // even within CoreLib.) Same lowering: carry the Task / wrap a sync result.
        if (handle.Kind == HandleKind.MethodDefinition
            && ResolveMethodDef((MethodDefinitionHandle)handle) is { } vmd
            && vmd.DeclaringClass.FullName == "System.Threading.Tasks.ValueTask")
        {
            var arg = Pop();
            bool fromTask = ValueTaskWrapsTask(vmd.Signature, handle);
            string task = fromTask
                ? $"(Dn2CppTask*)({arg.Expr})"
                : $"dn2cpp_task_from_result({EmitTaskResultStore(arg)})";
            Push(StackKind.Struct, "Dn2CppValueTask", ValueTaskConstruction(task, fromTask));
            return;
        }
        // The same `new ValueTask(Task)` written by a non-CoreLib assembly is a
        // MemberRef on the plain (non-generic) ValueTask TypeRef — the TypeSpec form
        // above only matches the generic ValueTask<T>, and the MethodDef form only
        // CoreLib's own code. Same lowering: carry the Task directly. Only the (Task)
        // ctor shape is intercepted; anything else (e.g. the IValueTaskSource ctor)
        // stays a loud unsupported-newobj error below.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var vrr
            && vrr.Parent.Kind == HandleKind.TypeReference
            && NewobjTypeName(handle) == "System.Threading.Tasks.ValueTask"
            && vrr.DecodeMethodSignature(_c.SigProvider, _method.Context) is { } vrsig
            && vrsig.ParameterTypes is [{ Kind: TypeKind.Class, Class: { } vrcl }]
            && _c.GenericDefFullName(vrcl) == "System.Threading.Tasks.Task")
        {
            var varg = Pop();
            Push(StackKind.Struct, "Dn2CppValueTask", $"Dn2CppValueTask::from_task((Dn2CppTask*)({varg.Expr}))");
            return;
        }

        // new Task<TResult>(Func<TResult> [, state/hints...]) — Task is intrinsic (an
        // opaque Dn2CppTask*), so the ctor never resolves to a transpilable method.
        // Allocate a cold (unstarted) task carrying the delegate; Task.Start submits it
        // to the worker pool, RunSynchronously runs it inline. The generic form is
        // always a TypeSpec MemberRef, mirroring the ValueTask<T> intercept above.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var ctmr
            && ctmr.Parent.Kind == HandleKind.TypeSpecification
            && _reader.GetTypeSpecification((TypeSpecificationHandle)ctmr.Parent).DecodeSignature(_c.SigProvider, _method.Context)
                is { Kind: TypeKind.Class, Class: { } ctcls }
            && _c.GenericDefFullName(ctcls) == "System.Threading.Tasks.Task")
        {
            var ctsig = ctmr.DecodeMethodSignature(_c.SigProvider, ctcls.Context);
            EmitColdTaskCtor(ctcls.Context.TypeArgs[0], ctsig.ParameterTypes, TypeDesc.MakeClass(ctcls));
            return;
        }
        // The same cold-task ctor on the NON-generic Task: a plain TypeRef MemberRef
        // from an app assembly, or a MethodDef when CoreLib's own code constructs one.
        if (NewobjTypeName(handle) == "System.Threading.Tasks.Task"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var ctps = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            ClassInfo nonGenericTaskClass = handle.Kind == HandleKind.MemberReference
                ? _c.ResolveMemberRefMethod(_module, (MemberReferenceHandle)handle, _method.Context).DeclaringClass
                : ResolveMethodDef((MethodDefinitionHandle)handle).DeclaringClass;
            EmitColdTaskCtor(null, ctps, TypeDesc.MakeClass(nonGenericTaskClass));
            return;
        }

        // new TaskCompletionSource(<T>)([state][, TaskCreationOptions]) — the source
        // wrapper and its pending task are distinct objects. The generic form is a TypeSpec MemberRef,
        // the non-generic a TypeRef MemberRef / MethodDef, mirroring Task above.
        // The pending task retains public creation options and the optional state
        // exposed through IAsyncResult.AsyncState.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var tcmr
            && tcmr.Parent.Kind == HandleKind.TypeSpecification
            && _reader.GetTypeSpecification((TypeSpecificationHandle)tcmr.Parent).DecodeSignature(_c.SigProvider, _method.Context)
                is { Kind: TypeKind.Class, Class: { } tccls }
            && _c.GenericDefFullName(tccls) == "System.Threading.Tasks.TaskCompletionSource")
        {
            var tcsig = tcmr.DecodeMethodSignature(_c.SigProvider, tccls.Context);
            string state = PopTaskSourceState(tcsig.ParameterTypes, out string options);
            string tcsType = TypeInfoExpr(TypeDesc.MakeClass(tccls), SRME.GetToken(tcmr.Parent))
                ?? throw new InvalidOperationException($"{tccls.FullName} has no runtime identity");
            TypeDesc taskType = TaskTypeForResult(tccls.Context.TypeArgs[0]);
            string taskTypeInfo = TaskTypeInfo(taskType);
            Push(StackKind.Ref, "Dn2CppTaskCompletionSource*",
                $"dn2cpp_tcs_alloc({tcsType}, {taskTypeInfo}, {state}, {options})");
            return;
        }
        if (NewobjTypeName(handle) == "System.Threading.Tasks.TaskCompletionSource"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var tcps = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            string state = PopTaskSourceState(tcps, out string options);
            ClassInfo nonGenericSourceClass = handle.Kind == HandleKind.MemberReference
                ? _c.ResolveMemberRefMethod(_module, (MemberReferenceHandle)handle, _method.Context).DeclaringClass
                : ResolveMethodDef((MethodDefinitionHandle)handle).DeclaringClass;
            string tcsType = TypeInfoExpr(TypeDesc.MakeClass(nonGenericSourceClass))
                ?? throw new InvalidOperationException($"{nonGenericSourceClass.FullName} has no runtime identity");
            TypeDesc taskType = Comp.FindClassByFullName("System.Threading.Tasks.Task") is { } taskClass
                ? TypeDesc.MakeClass(taskClass)
                : throw new InvalidOperationException("System.Threading.Tasks.Task is not in the completed image");
            string taskTypeInfo = TaskTypeInfo(taskType);
            Push(StackKind.Ref, "Dn2CppTaskCompletionSource*",
                $"dn2cpp_tcs_alloc({tcsType}, {taskTypeInfo}, {state}, {options})");
            return;
        }

        // new CancellationTokenSource — intrinsic runtime object. Register the
        // OperationCanceledException type so a canceled task is catchable by a typed
        // clause. The ctor token is a MemberRef for a cross-assembly `new` and a MethodDef
        // when CoreLib's own code constructs one (reachable once its defining assembly is
        // loaded, e.g. via --auto-ref) — read the signature from whichever form, mirroring
        // StringBuilder, so the intrinsic push fires regardless of how the token resolves.
        //
        // A zero constructor delay is synchronous. Other delays share the
        // reschedulable queue used by CancelAfter. An explicit TimeProvider
        // needs CoreLib's validation and the provider's own ITimer.
        if (NewobjTypeName(handle) == "System.Threading.CancellationTokenSource"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var ctsSig = DecodeCtorSignature(handle);
            if (IsProviderTimerSignature(ctsSig))
            {
                EmitProviderSourceConstructor(allocate: true);
                return;
            }
            var ctsParams = ctsSig.ParameterTypes;
            if (ctsParams.Length > 1)
                throw new NotSupportedException("Unexpected CancellationTokenSource constructor " + SigArgs(ctsSig));
            string ctsNew = "dn2cpp_cts_new()";
            if (ctsParams.Length >= 1)
            {
                ctsNew = $"dn2cpp_cts_new_after_ticks({CancellationInitialDelay(ctsParams[0], Pop())})";
            }
            EmitCanceledExcRegistration();
            _c.NoteIntrinsicInterfaces("System.Threading.CancellationTokenSource"); // IDisposable row
            Push(StackKind.Ref, "Dn2CppCancelSource*", ctsNew);
            return;
        }
        // Both public Boolean and internal source constructors use the token payload.
        if (NewobjTypeName(handle) == "System.Threading.CancellationToken"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            Push(StackKind.Struct, "Dn2CppCancelToken", EmitCancellationTokenCtorExpr(DecodeCtorSignature(handle)));
            return;
        }
        // new Thread(ThreadStart|ParameterizedThreadStart [, int maxStackSize]) — the
        // delegate is the first arg, and its kind rides along: Start(object) refuses a
        // ThreadStart body and Start() hands a ParameterizedThreadStart body null. The
        // runtime range-checks maxStackSize and otherwise ignores it.
        // Both ctor token forms are accepted, for the reason at the ManualResetEvent arm.
        if (NewobjTypeName(handle) == "System.Threading.Thread"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var thSig = DecodeCtorSignature(handle);
            string maxStackSize = thSig.ParameterTypes.Length == 2 ? Pop().Expr : "0";
            var start = Pop(); // the delegate
            int parameterized = thSig.ParameterTypes[0]
                is { Kind: TypeKind.Class, Class.FullName: "System.Threading.ParameterizedThreadStart" }
                ? 1 : 0;
            Push(StackKind.Ref, "Dn2CppThread*",
                $"dn2cpp_thread_new((Dn2CppObject*)({start.Expr}), {parameterized}, {maxStackSize})");
            return;
        }
        // The slim synchronization types use their original managed layout.
        // Only the underlying event allocates a platform handle.
        if (NewobjTypeName(handle) == "System.Threading.ManualResetEvent"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var initial = Pop();
            _c.NoteIntrinsicInterfaces("System.Threading.WaitHandle");
            Push(StackKind.Ref, "Dn2CppObject*", $"dn2cpp_event_new({initial.Expr}, 1, &dn2cpp_manualresetevent_type)");
            return;
        }
        // new AutoResetEvent(bool) — an auto-reset event (each Set releases one waiter).
        if (NewobjTypeName(handle) == "System.Threading.AutoResetEvent"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var arg = Pop(); // bool initialState
            _c.NoteIntrinsicInterfaces("System.Threading.WaitHandle"); // IDisposable row
            Push(StackKind.Ref, "Dn2CppObject*",
                $"dn2cpp_event_new({arg.Expr}, 0, &dn2cpp_autoresetevent_type)");
            return;
        }
        // new EventWaitHandle(bool initialState, EventResetMode mode) — the base type
        // itself, whose reset mode is an ARGUMENT rather than a property of the class.
        // EventResetMode.AutoReset is 0 and ManualReset is 1, which is already this
        // helper's `manualReset` convention, so the enum value passes straight through.
        //
        // A named event requires a platform implementation. The generic
        // two-argument path only represents a process-local event.
        if (Comp.TargetsWindows && NewobjTypeName(handle) == "System.Threading.EventWaitHandle"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition
            && TryEmitDesktopEventConstructor(DecodeCtorSignature(handle)))
            return;
        if (NewobjTypeName(handle) == "System.Threading.EventWaitHandle"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition
            && TryEmitUnixNamedEventConstructor(DecodeCtorSignature(handle), true))
            return;
        if (NewobjTypeName(handle) == "System.Threading.EventWaitHandle"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition
            && IsUnnamedEventConstructor(DecodeCtorSignature(handle)))
        {
            var mode = Pop();     // EventResetMode
            var ewhInit = Pop();  // bool initialState
            _c.NoteIntrinsicInterfaces("System.Threading.WaitHandle"); // IDisposable row
            Push(StackKind.Ref, "Dn2CppObject*",
                $"dn2cpp_event_new({ewhInit.Expr}, {mode.Expr}, &dn2cpp_event_type)");
            return;
        }
        // A SafeWaitHandle constructed from an OS handle can later be attached
        // to a WaitHandle. Its ownsHandle argument controls release on close.
        if (NewobjTypeName(handle) == "Microsoft.Win32.SafeHandles.SafeWaitHandle"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition
            && DecodeCtorSignature(handle).ParameterTypes.Length is 0 or 2)
        {
            _c.NoteIntrinsicInterfaces("Microsoft.Win32.SafeHandles.SafeWaitHandle");
            if (DecodeCtorSignature(handle).ParameterTypes.Length == 0)
            {
                Push(StackKind.Ref, "Dn2CppObject*", _c.UnixWaits?.Factory == _method
                    ? "dn2cpp_unix_safewaithandle_new()" : "dn2cpp_safewaithandle_new(0, 1)");
                return;
            }
            var owns = Pop();
            var raw = Pop();
            Push(StackKind.Ref, "Dn2CppObject*",
                $"dn2cpp_safewaithandle_new((intptr_t)({raw.Expr}), (int32_t)({owns.Expr}))");
            return;
        }
        // new Barrier(int participantCount [, Action<Barrier> postPhaseAction]) — a real
        // cyclic phase barrier. The optional post-phase action runs once per phase, on the
        // last arriving thread.
        if (NewobjTypeName(handle) == "System.Threading.Barrier"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            _c.NoteIntrinsicInterfaces("System.Threading.Barrier"); // IDisposable row
            var bsig = DecodeCtorSignature(handle);
            string post = "nullptr";
            if (bsig.ParameterTypes.Length == 2)
                post = $"(Dn2CppObject*)({Pop().Expr})"; // Action<Barrier> postPhaseAction
            var count = Pop();
            Push(StackKind.Ref, "Dn2CppObject*", $"dn2cpp_barrier_new({count.Expr}, {post})");
            return;
        }
        // new ReaderWriterLockSlim([LockRecursionPolicy]) — a real reader-writer lock.
        // The policy is carried through: the runtime's per-thread ownership tracking
        // applies real .NET's recursion matrix under either policy, so the enum value
        // decides throw-vs-count at each re-entry.
        if (NewobjTypeName(handle) == "System.Threading.ReaderWriterLockSlim"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            _c.NoteIntrinsicInterfaces("System.Threading.ReaderWriterLockSlim"); // IDisposable row
            var rwSig = DecodeCtorSignature(handle);
            string policy = "0"; // LockRecursionPolicy.NoRecursion (the parameterless default)
            if (rwSig.ParameterTypes.Length == 1)
                policy = Pop().Expr;
            Push(StackKind.Ref, "Dn2CppObject*", $"dn2cpp_rwlock_new({policy})");
            return;
        }
        // A CoreLib-only load set has no Parallel assembly. Its external
        // fallback stores just the degree. Loaded options use their real IL.
        if (NewobjTypeName(handle) == "System.Threading.Tasks.ParallelOptions"
            && Comp.DeclaringDefinitionOf(Module, handle) is null
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            Push(StackKind.Ref, "Dn2CppObject*", "dn2cpp_parallel_options_new()");
            return;
        }
        // new Timer(TimerCallback [, object state, dueTime, period]) — a per-timer OS
        // thread. The 1-arg form starts idle (dueMs/periodMs = -1, no state): it must be
        // Change()d to begin firing. The 4-arg forms take dueTime/period as int, long,
        // uint, or TimeSpan (converted to int64 ms by TimerMs). A non-positive period (or
        // Timeout.Infinite) is one-shot; a positive period re-fires periodically. The
        // overload's range checks precede the null-callback check, as in .NET.
        if (NewobjTypeName(handle) == "System.Threading.Timer"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            // The only mint point of the intrinsic timer: note it so the emitter can
            // install its interface rows onto the runtime timer type-info — `using (new
            // Timer(...))` dispatches Dispose through the interface map. The note sits
            // INSIDE the token-kind gate, so a mouth this arm declined would leave the row
            // uninstalled and `using (new Timer(...))` a runtime fatal — silently, since a
            // missing interface row is not a link error.
            _c.NoteIntrinsicInterfaces("System.Threading.Timer");
            var tmSig = DecodeCtorSignature(handle);
            if (tmSig.ParameterTypes.Length == 1)
            {
                var cb1 = Pop(); // TimerCallback
                Push(StackKind.Ref, "Dn2CppObject*",
                    $"dn2cpp_timer_new((Dn2CppObject*)({cb1.Expr}), nullptr, -1LL, -1LL)");
                return;
            }
            var period = Pop();
            var dueTime = Pop();
            var state = Pop();
            var cb = Pop();
            // The range checks precede dn2cpp_timer_new's callback check, as in .NET.
            var (dueMs, periodMs) = CheckedTimerMs(dueTime, period,
                tmSig.ParameterTypes[2], tmSig.ParameterTypes[3]);
            Push(StackKind.Ref, "Dn2CppObject*",
                $"dn2cpp_timer_new((Dn2CppObject*)({cb.Expr}), (Dn2CppObject*)({state.Expr}), {dueMs}, {periodMs})");
            return;
        }
        // Keep PeriodicTimer's validation, signal coalescing, cancellation
        // and disposal in CoreLib. Only the queue supplying ticks is native.
        if (_method.DeclaringClass.FullName == "System.Threading.PeriodicTimer"
            && handle.Kind == HandleKind.MethodDefinition
            && CoreIntrinsics.IsPeriodicTimerBackend(_method, ResolveMethodDef((MethodDefinitionHandle)handle)))
        {
            if (ConstIntOf(Pop()) != 0)
                throw new NotSupportedException("PeriodicTimer requires a timer without ExecutionContext flow.");
            var period = Pop();
            var due = Pop();
            var state = Pop();
            var callback = Pop();
            _c.NoteIntrinsicInterfaces("System.TimeProvider+SystemTimeProviderTimer");
            var timerParameters = DecodeCtorSignature(handle).ParameterTypes;
            var (dueMs, periodMs) = CheckedTimerMs(due, period, timerParameters[2], timerParameters[3]);
            Push(StackKind.Ref, "Dn2CppObject*",
                $"dn2cpp_timeprovider_timer_new((Dn2CppObject*)({callback.Expr}), (Dn2CppObject*)({state.Expr}), {dueMs}, {periodMs}, false)");
            return;
        }
        // TimeProvider.System.CreateTimer constructs CoreLib's private adapter with
        // (dueTime, period, callback, state). Its real ctor reaches TimerQueue's runtime
        // thread/ThreadPool internals; represent it with the same timer object as the
        // public Timer intrinsic. A custom TimeProvider override remains ordinary IL.
        if (NewobjTypeName(handle) == "System.TimeProvider+SystemTimeProviderTimer"
            && handle.Kind == HandleKind.MethodDefinition)
        {
            _c.NoteIntrinsicInterfaces("System.TimeProvider+SystemTimeProviderTimer");
            var tmSig = DecodeCtorSignature(handle);
            // Four operands are popped below and the first two parameters read, so the shape
            // is asserted first: a name-gated route may decline a shape, never pop one.
            if (tmSig.ParameterTypes.Length != 4)
                throw new NotSupportedException(
                    $"{_method.DeclaringClass.FullName}.{_method.Name}: "
                    + "System.TimeProvider+SystemTimeProviderTimer..ctor expects "
                    + $"(dueTime, period, callback, state), got {SigArgs(tmSig)}");
            var state = Pop();
            var callback = Pop();
            var period = Pop();
            var dueTime = Pop();
            string cb = NewTemp("Dn2CppObject*");
            Emit($"{cb} = {Cast(callback, "Dn2CppObject*")};");
            Emit($"if ({cb} == nullptr) dn2cpp_throw_argument_null_param(\"callback\");");
            var (dueMs, periodMs) = CheckedTimerMs(dueTime, period,
                tmSig.ParameterTypes[0], tmSig.ParameterTypes[1]);
            Push(StackKind.Ref, "Dn2CppObject*",
                $"dn2cpp_timeprovider_timer_new({cb}, (Dn2CppObject*)({state.Expr}), " +
                $"{dueMs}, {periodMs})");
            return;
        }
        // new BlockingCollection<T>() / BlockingCollection<T>(int boundedCapacity) — a
        // producer/consumer blocking queue. Intrinsic (a Dn2CppBlockingCollection*), so its
        // ctor would not resolve to a transpilable method; intercept newobj and allocate the
        // runtime object. Elements are stored boxed in a uniform slot (one shape for int/long/
        // float/double/reference T), boxed/unboxed by T's kind at each Add/Take call site, so
        // the element type is used only for ObjectDisposedException.ObjectName.
        // boundedCapacity 0 => unbounded.
        // The IProducerConsumerCollection<T>-backed ctors are a carve-out.
        if (handle.Kind == HandleKind.MemberReference
            && _reader.GetMemberReference((MemberReferenceHandle)handle) is var bcMr
            && bcMr.Parent.Kind == HandleKind.TypeSpecification
            && _reader.GetTypeSpecification((TypeSpecificationHandle)bcMr.Parent)
                .DecodeSignature(_c.SigProvider, _method.Context)
                is { Kind: TypeKind.Class, Class: { } bcCls }
            && _c.GenericDefFullName(bcCls) == "System.Collections.Concurrent.BlockingCollection")
        {
            // IDisposable row
            _c.NoteIntrinsicInterfaces("System.Collections.Concurrent.BlockingCollection`1");
            var bcSig = bcMr.DecodeMethodSignature(_c.SigProvider, bcCls.Context);
            string capacity;
            if (bcSig.ParameterTypes.Length == 0)
                capacity = "0"; // unbounded
            else if (bcSig.ParameterTypes.Length == 1
                && bcSig.ParameterTypes[0] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 })
            {
                // The runtime reads 0 as unbounded, so the refusal of 0 and below is here.
                capacity = NewTemp("int32_t");
                Emit($"{capacity} = (int32_t)({Pop().Expr});");
                Emit($"if ({capacity} <= 0) dn2cpp_throw_argument_out_of_range_value("
                    + $"DN2CPP_SR_MUST_BE_NON_NEGATIVE_NON_ZERO, \"boundedCapacity\", {capacity});");
            }
            else
                throw new NotSupportedException(
                    $"{_method.DeclaringClass.FullName}.{_method.Name}: only new BlockingCollection<T>() " +
                    "and new BlockingCollection<T>(int boundedCapacity) are supported (the " +
                    "IProducerConsumerCollection<T> ctors are a carve-out)");
            string elemInfo = CastTargetTypeInfoExpr(bcCls.Context.TypeArgs[0]) ?? "nullptr";
            string prefix = _literals.GetOrAdd("System.Collections.Concurrent.BlockingCollection`1[[");
            string suffix = _literals.GetOrAdd("]]");
            string objectName = elemInfo == "nullptr" ? "nullptr" :
                $"dn2cpp_string_concat3({prefix}, " +
                $"dn2cpp_type_assembly_qualified_name(dn2cpp_get_type_from_handle({elemInfo})), {suffix})";
            string bcTypeInfo = TypeInfoExpr(TypeDesc.MakeClass(bcCls), SRME.GetToken(bcMr.Parent))!;
            Push(StackKind.Ref, "Dn2CppBlockingCollection*",
                $"(Dn2CppBlockingCollection*)dn2cpp_blockingcoll_new({capacity}, {objectName}, {bcTypeInfo})");
            return;
        }

        // new ResourceManager(baseName, assembly) / new ResourceManager(Type).
        // ResourceManager is intrinsic (see CoreIntrinsicTypeMaps.s_intrinsicTypes: its real
        // lookup walks CultureInfo.Parent chains and probes satellite assemblies, and
        // dn2cpp has neither), so its ctor resolves to no transpilable body; intercept
        // newobj and allocate the runtime (baseName, assembly) pair. Both token kinds,
        // for the StringBuilder reason above.
        if (NewobjTypeName(handle) == "System.Resources.ResourceManager"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var rmParams = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            if (rmParams is [{ IsString: true }, { Kind: TypeKind.Class, Class.FullName: "System.Reflection.Assembly" }])
            {
                _c.NoteResourceManagerSource(null);
                string asm = AssemblyNameOf(Pop());
                string bn = Cast(Pop(), "Dn2CppString*");
                Push(StackKind.Ref, "Dn2CppResourceManager*",
                    $"dn2cpp_resourcemanager_new({bn}, {asm})");
            }
            else if (rmParams is [{ Kind: TypeKind.Class, Class.FullName: "System.Type" }])
            {
                // new ResourceManager(Type resourceSource): .NET's base name is the
                // type's FullName and the assembly is the type's own. Composed in the
                // runtime, where both are one call away from the Type handle.
                var resourceType = Pop();
                // Only a literal, embedded typeof from the same framework module
                // proves the assembly. A token alone may survive a conversion.
                _c.NoteResourceManagerSource(ReferenceEquals(resourceType, _embeddedTypeObject)
                    && resourceType.TypeToken is { Kind: TypeKind.Class, Class: { GenericArity: 0, IntrinsicCppName: null } cls }
                    && Module.IsTargetFramework && cls.Module == Module ? Module : null);
                string t = Cast(resourceType, "Dn2CppType*");
                Push(StackKind.Ref, "Dn2CppResourceManager*",
                    $"dn2cpp_resourcemanager_new_for_type({t})");
            }
            else
            {
                // new ResourceManager(baseName, assembly, Type usingResourceSet) is the
                // one remaining public ctor, and it names a CUSTOM ResourceSet subclass
                // to instantiate — i.e. it asks for exactly the reader this model
                // replaces. Refusing at the transpile is the honest answer; silently
                // dropping the argument would run the builtin reader under a name that
                // promised the caller's own.
                throw new NotSupportedException(
                    $"{_method.DeclaringClass.FullName}.{_method.Name}: only " +
                    "new ResourceManager(string baseName, Assembly) and " +
                    "new ResourceManager(Type) are supported. The " +
                    "(baseName, assembly, Type usingResourceSet) ctor names a custom " +
                    "ResourceSet type to construct, which is the reader dn2cpp replaces " +
                    "with its own .resources reader");
            }
            return;
        }

        // new StringBuilder([capacity] / [string]) — StringBuilder is intrinsic, so
        // its ctor would not resolve to a transpilable method; intercept newobj and
        // allocate the runtime growable buffer. The ctor token is a MemberRef
        // for a cross-assembly `new StringBuilder` and a MethodDef when CoreLib's own
        // code (e.g. PathInternal.NormalizeDirectorySeparators) constructs one — handle
        // both, else the MethodDef form falls through to a raw t_System_Text_StringBuilder
        // alloc + a dangling ctor call (the scan cuts the intrinsic ctor body).
        if (NewobjTypeName(handle) == "System.Text.StringBuilder"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var sbParams = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            if (sbParams.Length == 0)
            {
                Push(StackKind.Ref, "Dn2CppStringBuilder*", "dn2cpp_sb_new()");
            }
            else if (sbParams is [{ IsString: true }])
            {
                string s = Cast(Pop(), "Dn2CppString*");
                Push(StackKind.Ref, "Dn2CppStringBuilder*", $"dn2cpp_sb_new_str({s})");
            }
            else if (sbParams is [{ IsString: true }, { Primitive: PrimitiveTypeCode.Int32 }])
            {
                // new(string value, int capacity)
                string cap = Cast(Pop(), "int32_t");
                string s = Cast(Pop(), "Dn2CppString*");
                Push(StackKind.Ref, "Dn2CppStringBuilder*", $"dn2cpp_sb_new_str_cap({s}, {cap})");
            }
            else if (sbParams is [{ IsString: true }, _, _, _])
            {
                string cap = Cast(Pop(), "int32_t");
                string length = Cast(Pop(), "int32_t");
                string start = Cast(Pop(), "int32_t");
                string value = Cast(Pop(), "Dn2CppString*");
                Push(StackKind.Ref, "Dn2CppStringBuilder*", $"dn2cpp_sb_new_str_range({value}, {start}, {length}, {cap})");
            }
            else if (sbParams is [{ Primitive: PrimitiveTypeCode.Int32 }])
            {
                string cap = Cast(Pop(), "int32_t");
                Push(StackKind.Ref, "Dn2CppStringBuilder*", $"dn2cpp_sb_new_cap({cap})");
            }
            else if (sbParams is [{ Primitive: PrimitiveTypeCode.Int32 }, { Primitive: PrimitiveTypeCode.Int32 }])
            {
                string max = Cast(Pop(), "int32_t");
                string cap = Cast(Pop(), "int32_t");
                Push(StackKind.Ref, "Dn2CppStringBuilder*", $"dn2cpp_sb_new_bounded({cap}, {max})");
            }
            else
            {
                throw new NotSupportedException("Unsupported StringBuilder constructor");
            }
            return;
        }

        // new StackTrace(...) / new StackFrame(...) — the stack-trace model
        // (see CoreIntrinsicTypeMaps.s_intrinsicTypes and runtime/core/dn2cpp.h). Both
        // types are intrinsic, so their real ctors — which bottom out in
        // StackFrameHelper's InternalCall stack walker — never resolve to a
        // transpilable method; intercept newobj and build the runtime object. The
        // token is a MemberRef for a cross-assembly `new` and a MethodDef when
        // CoreLib's own code constructs one (Environment.StackTrace's getter does),
        // so both forms are handled, as with StringBuilder above.
        //
        // Every overload of both families lands here — the sibling-overload rule:
        // one left out would fall through to a raw t_System_Diagnostics_StackTrace
        // alloc plus a dangling call to a ctor whose body the scan cut.
        if (NewobjTypeName(handle) is "System.Diagnostics.StackTrace" or "System.Diagnostics.StackFrame"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            bool isTrace = NewobjTypeName(handle) == "System.Diagnostics.StackTrace";
            var stParams = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            EmitStackDiagnosticNewobj(isTrace, stParams);
            return;
        }

        // new CultureInfo(name[, useUserOverride]) / new NumberFormatInfo — both
        // intrinsic, lowering to a const Dn2CppNumberFormatInfo*. CultureInfo
        // resolves the built-in named-culture table; NumberFormatInfo is a fresh
        // mutable invariant copy that an object initializer / setters customize.
        // As with StringBuilder/CancellationTokenSource, the ctor token is a MemberRef
        // cross-assembly and a MethodDef when CoreLib's own code constructs one
        // (reachable once its defining assembly is loaded, e.g. via --auto-ref) — read
        // the signature from whichever form so the intrinsic push fires regardless.
        if (NewobjTypeName(handle) == "System.Globalization.CultureInfo"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var ciParams = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            if (ciParams is [{ IsString: true }, { IsString: true }])
            {
                if (_method.Name != "GetCultureInfo" || !CoreIntrinsics.IsCultureIdentityBody(_method)
                    || handle.Kind != HandleKind.MethodDefinition
                    || ResolveMethodDef((MethodDefinitionHandle)handle).DeclaringClass != _method.DeclaringClass)
                    throw new NotSupportedException("Alternate culture construction requires the CoreLib cache factory.");
                string alt = Cast(Pop(), "Dn2CppString*");
                string primary = Cast(Pop(), "Dn2CppString*");
                Push(StackKind.Ref, "const Dn2CppNumberFormatInfo*", $"dn2cpp_culture_new_alt({primary}, {alt})");
                Top = Top with { StaticType = _method.Signature.ReturnType };
                return;
            }
            string useUserOverride = "true";
            for (int i = ciParams.Length - 1; i >= 1; i--)
            {
                var argument = Pop();
                if (i == 1 && ciParams[i].Kind == TypeKind.Primitive
                    && ciParams[i].Primitive == PrimitiveTypeCode.Boolean)
                    useUserOverride = Cast(argument, "int32_t");
            }
            var culture = Pop();
            bool integerCulture = ciParams[0].Kind == TypeKind.Primitive
                && ciParams[0].Primitive == PrimitiveTypeCode.Int32;
            if (integerCulture)
                Comp.ReachCultureLcid(reverse: true);
            string value = Cast(culture, integerCulture ? "int32_t" : "Dn2CppString*");
            string helper = integerCulture ? "dn2cpp_culture_new_lcid" : "dn2cpp_culture_new_name";
            Push(StackKind.Ref, "const Dn2CppNumberFormatInfo*", $"{helper}({value}, {useUserOverride})");
            return;
        }
        if (NewobjTypeName(handle) == "System.Globalization.NumberFormatInfo")
        {
            var nfiSignature = handle.Kind switch
            {
                HandleKind.MemberReference => _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context),
                HandleKind.MethodDefinition => ResolveMethodDef((MethodDefinitionHandle)handle).Signature,
                _ => throw new NotSupportedException("Unknown NumberFormatInfo constructor token")
            };
            if (nfiSignature.Header.RawValue != 0x20 || !nfiSignature.ReturnType.IsVoid)
                throw new NotSupportedException("Invalid NumberFormatInfo constructor");
            if (nfiSignature.ParameterTypes.Length != 0)
            {
                // DateTimeFormatInfo requests numeric data without user overrides.
                if (handle.Kind != HandleKind.MethodDefinition || _method.Module.AssemblyName != "System.Private.CoreLib"
                    || nfiSignature.ParameterTypes is not [{ Class: { FullName: "System.Globalization.CultureData" } data }]
                    || data.Module != _method.Module
                    || Comp.ReachManagedMethod(data, "get_IsInvariantCulture", static ps => ps.Length == 0)
                        is not { Signature.ReturnType.Primitive: PrimitiveTypeCode.Boolean } invariant)
                    throw new NotSupportedException("Unsupported NumberFormatInfo constructor");
                string value = Cast(Pop(), CppTypes.Of(nfiSignature.ParameterTypes[0]));
                string check = DirectCall(invariant, new List<string> { value });
                if (Comp.UseNamedDateData && _method.DeclaringClass.FullName == "System.Globalization.DateTimeFormatInfo"
                    && _method.Name == "get_DecimalSeparator"
                    && Comp.ReachManagedMethod(data, "get_CultureName", static ps => ps.Length == 0)
                        is { Signature.ReturnType.IsString: true } cultureName)
                {
                    string name = DirectCall(cultureName, [value]);
                    Push(StackKind.Ref, "const Dn2CppNumberFormatInfo*",
                        $"({value} == nullptr || {check} ? dn2cpp_nfi_new() : dn2cpp_culture_number_format(dn2cpp_culture_new_name({name}, false)))");
                    return;
                }
                Emit($"if ({value} != nullptr && !{check}) dn2cpp_throw_platform_not_supported(\"Non-invariant CultureData for NumberFormatInfo\");");
            }
            Push(StackKind.Ref, "const Dn2CppNumberFormatInfo*", "dn2cpp_nfi_new()");
            return;
        }
        // Native integers use primitive stack storage. A UInt32 operand may
        // occupy a signed I4 slot, and the target can be narrower than the host.
        if (NewobjTypeName(handle) is "System.IntPtr" or "System.UIntPtr"
            && DecodeCtorSignature(handle).ParameterTypes is [var source])
        {
            bool unsigned = NewobjTypeName(handle) == "System.UIntPtr";
            if (source is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 })
                CheckedConv("intptr_t", StackKind.I8, unsigned ? "uintptr_t" : "intptr_t", unsigned);
            else
                ConvertWiden(unsigned, native: true);
            return;
        }
        // new decimal(...) — Decimal is intrinsic (Dn2CppDecimal value type), so its
        // ctor doesn't resolve to a transpilable method. The newobj expression form
        // pushes the constructed value. A MemberRef from an app assembly but a
        // MethodDef when the newobj sits in CoreLib itself (the integer structs'
        // TryConvert* bodies construct `new decimal(MaxValue)` bounds); accept
        // both, mirroring the TimeSpan/DateTime intercepts below.
        if (NewobjTypeName(handle) == "System.Decimal"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            Push(StackKind.Struct, "Dn2CppDecimal", EmitDecimalCtorExpr(DecodeCtorSignature(handle), handle));
            return;
        }
        // new TimeSpan(...) / new DateTime(...) — both intrinsic value types, so the
        // newobj expression form pushes the constructed value. A MemberRef from an app
        // assembly but a MethodDef when the newobj sits in CoreLib itself (Stopwatch.
        // get_Elapsed → `new TimeSpan(GetElapsedDateTimeTicks())`); accept both, mirroring
        // the DateTimeOffset intercept below.
        if (NewobjTypeName(handle) == "System.TimeSpan"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            Push(StackKind.Struct, "Dn2CppTimeSpan", EmitTimeSpanCtorExpr(DecodeCtorSignature(handle)));
            return;
        }
        if (NewobjTypeName(handle) == "System.DateTime"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var signature = DecodeCtorSignature(handle);
            if (CoreIntrinsics.IsPotentialDateTimeManagedConstructor(signature))
            {
                EmitDateTimeManagedConstructor(handle, "DateTime private");
                return;
            }
            Push(StackKind.Struct, "Dn2CppDateTime", EmitDateTimeCtorExpr(signature));
            return;
        }
        // A MemberRef from an app assembly but a MethodDef when the newobj sits in
        // CoreLib itself (e.g. FileStatus's mtime bridge constructing the
        // DateTimeOffset it returns) — read the signature from whichever form,
        // mirroring the String ctor intercept, so the intrinsic push fires
        // regardless of how the token resolves.
        if (NewobjTypeName(handle) == "System.DateTimeOffset"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var signature = DecodeCtorSignature(handle);
            if (signature.ParameterTypes.Length == 9 && signature.ParameterTypes[7] is
                { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 })
            {
                EmitDateTimeManagedConstructor(handle, "DateTimeOffset microsecond");
                return;
            }
            Push(StackKind.Struct, "Dn2CppDateTimeOffset", EmitDateTimeOffsetCtorExpr(signature));
            return;
        }
        // new DateOnly(year, month, day) — intrinsic value type, newobj expression form.
        //
        // BOTH ctor token forms are accepted here, at the TimeOnly and GCHandle arms
        // below, and at the two interpolated-string-handler arms further down, for the
        // reason at the ManualResetEvent arm. For a VALUE type the fall-through is worse
        // than a link error: it emits `{cls.CppStructName}{}`, and an intrinsic type's
        // CppStructName (t_System_DateOnly) is not the emitted struct (Dn2CppDateOnly) —
        // nothing declares it, so the failure is a C++ COMPILE error on an undeclared
        // type, with no cause attached.
        if (NewobjTypeName(handle) == "System.DateOnly"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            Push(StackKind.Struct, "Dn2CppDateOnly", EmitDateOnlyCtorExpr(DecodeCtorSignature(handle)));
            return;
        }
        // new TimeOnly(...) — intrinsic value type, newobj expression form.
        if (NewobjTypeName(handle) == "System.TimeOnly"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            Push(StackKind.Struct, "Dn2CppTimeOnly", EmitTimeOnlyCtorExpr(DecodeCtorSignature(handle)));
            return;
        }
        // new GCHandle(object value [, GCHandleType type]) — GCHandle.Alloc is
        // [AggressiveInlining], so Roslyn may inline it to this private value-type
        // newobj at the call site. Mirror the Alloc handling (shared EmitGCHandleAlloc):
        // forward the GCHandleType so the runtime picks strong vs weak storage; the
        // type-less ctor is Normal (2).
        if (NewobjTypeName(handle) == "System.Runtime.InteropServices.GCHandle"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var gsig = DecodeCtorSignature(handle);
            var handleType = gsig.ParameterTypes.Length == 2 ? $"(int32_t)({Pop().Expr})" : "2";
            var value = Pop();
            Push(StackKind.Struct, "Dn2CppGCHandle", EmitGCHandleAlloc(value, handleType));
            return;
        }
        // new DependentHandle(object? target, object? dependent) — the ephemeron
        // primitive behind ConditionalWeakTable (CWT's CreateEntryNoResize constructs
        // one per entry). Allocates a conditionally traced runtime cell.
        // the member surface is lowered in TryEmitDependentHandleIntrinsic.
        if (NewobjTypeName(handle) == "System.Runtime.DependentHandle")
        {
            var dependent = Pop();
            var target = Pop();
            Push(StackKind.Struct, "Dn2CppDependentHandle",
                $"dn2cpp_dependenthandle_alloc((Dn2CppObject*)({target.Expr}), (Dn2CppObject*)({dependent.Expr}))");
            return;
        }
        if (NewobjTypeName(handle) is { } headerType && headerType is "System.Object" or "System.Threading.Lock")
        {
            if (headerType == "System.Threading.Lock")
            {
                var lockCtor = DecodeCtorSignature(handle);
                if (!lockCtor.Header.IsInstance || lockCtor.GenericParameterCount != 0 || !lockCtor.ReturnType.IsVoid
                    || lockCtor.ParameterTypes is not ([] or [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }]))
                    throw new NotSupportedException("Expected Lock() or Lock(bool useTrivialWaits)");
                // CoreLib's internal overload suppresses interruptible waits and message
                // pumping. The native lock already waits directly on a condition variable.
                if (lockCtor.ParameterTypes.Length == 1)
                    Pop();
            }
            EmitHeaderOnlyObject(headerType);
            return;
        }
        // new System.Exception([message[, inner]]) — Exception itself is an opaque
        // intrinsic type, so (unlike a derived exception) it has no resolvable ctor and
        // would otherwise fall through to the "external type" throw. Allocate the same
        // message-carrying object as the derived-exception interception,
        // stamped with the runtime dn2cpp_exception_type. The derived types route through
        // the post-ctor-resolution interception below.
        //
        // This arm is deliberately MemberReference-ONLY, the one exception to the widened
        // token-kind gate across this chain: a MethodDef-shaped `newobj
        // System.Exception::.ctor` always resolves and falls through to
        // Compilation.IsInterceptedExceptionCtor's OPAQUE branch, which emits the SAME
        // dn2cpp_exception_new call over the same message/inner recovery. Contrast the
        // AggregateException arm below, where that fall-through is NOT equivalent.
        if (NewobjTypeName(handle) == "System.Exception" && handle.Kind == HandleKind.MemberReference)
        {
            var exSig = _reader.GetMemberReference((MemberReferenceHandle)handle)
                .DecodeMethodSignature(_c.SigProvider, _method.Context);
            int msgIdx = Compilation.ExceptionMessageArgIndex(exSig.ParameterTypes);
            int innerIdx = Compilation.ExceptionInnerArgIndex(exSig.ParameterTypes);
            string message = "nullptr";
            string inner = "nullptr";
            for (int i = exSig.ParameterTypes.Length - 1; i >= 0; i--)
            {
                var a = Pop();
                if (i == msgIdx)
                    message = Cast(a, "Dn2CppString*");
                else if (i == innerIdx)
                    inner = Cast(a, "Dn2CppObject*");
            }
            string ex = NewTemp("Dn2CppObject*");
            Emit($"{ex} = dn2cpp_exception_new(&dn2cpp_exception_type, {message}, {inner});");
            _stack.Add(new StackEntry(ex, StackKind.Ref, "Dn2CppObject*"));
            return;
        }
        // Aggregate constructors materialize their collection before initializing the
        // runtime-owned prefix, for both opaque ctor token forms.
        if (NewobjTypeName(handle) == "System.AggregateException"
            && handle.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition)
        {
            var aggSig = DecodeCtorSignature(handle);
            // CoreLib's Handle builds a filtered array and passes its ownership
            // flag to a private constructor. Only this exact MethodDef can
            // transfer the array. Public array constructors always take a copy.
            if (handle.Kind == HandleKind.MethodDefinition
                && _module.AssemblyName == "System.Private.CoreLib"
                && _method.DeclaringClass.FullName == "System.AggregateException"
                && aggSig.Header.RawValue == 0x20 && aggSig.GenericParameterCount == 0
                && aggSig.ReturnType.IsVoid
                && aggSig.ParameterTypes is [{ IsString: true }, { Kind: TypeKind.SZArray, Element: { } element },
                    { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }]
                && IsExceptionParam(element)
                && ResolveMethodDef((MethodDefinitionHandle)handle) is { Name: ".ctor", Rva: not 0 } privateCtor
                && privateCtor.DeclaringClass == _method.DeclaringClass
                && (privateCtor.Attributes & MethodAttributes.MemberAccessMask) == MethodAttributes.Private)
            {
                var clone = Pop();
                string items = Cast(Pop(), "Dn2CppArrayRef*");
                string text = Cast(Pop(), "Dn2CppString*");
                Push(StackKind.Ref, "Dn2CppObject*",
                    $"dn2cpp_aggregate_exception_from_array({items}, {text}, ({clone.Expr}) != 0)",
                    TypeDesc.MakeExternal("System.AggregateException"));
                return;
            }
            var (innerArr, message, preserveNullMessage) = EmitAggregateConstructorArguments(aggSig, handle);
            string agg = NewTemp("Dn2CppObject*");
            Emit($"{agg} = dn2cpp_aggregate_exception_new({innerArr}, {message}{(preserveNullMessage ? ", false" : "")});");
            _stack.Add(new StackEntry(agg, StackKind.Ref, "Dn2CppObject*",
                StaticType: TypeDesc.MakeExternal("System.AggregateException")));
            return;
        }
        // new string(...) from char sources — String is intrinsic, so its ctor isn't a
        // transpilable method. Build a Dn2CppString that copies the chars (the source may
        // alias another string or a mutable array). The newobj is a MemberRef from
        // an app assembly but a MethodDef when it sits in CoreLib itself (e.g. the
        // ReadOnlySpan<char>.ToString body's `new string(this)`).
        if (NewobjTypeName(handle) == "System.String")
        {
            var sps = DecodeCtorSignature(handle).ParameterTypes;
            // new string(char c, int count)
            if (sps is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char },
                        { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }])
            {
                var count = Pop();
                var ch = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_string_repeat_char((char16_t)({ch.Expr}), {count.Expr})");
                return;
            }
            // new string(ReadOnlySpan<char>) / new string(Span<char>)
            if (sps is [{ Kind: TypeKind.Class, Class: { } spc }]
                && _c.GenericDefFullName(spc) is "System.ReadOnlySpan" or "System.Span")
            {
                string sv = SpanValue(Pop(), CppTypes.Of(sps[0]));
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_string_from_charspan((char16_t*){sv}.f__reference, {sv}.f__length)");
                return;
            }
            // new string(char[]) / new string(char[], int start, int length)
            if (sps is [{ Kind: TypeKind.SZArray,
                         Element: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char } }])
            {
                var arr = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_string_from_chararray((Dn2CppArrayN*)({arr.Expr}))");
                return;
            }
            if (sps is [{ Kind: TypeKind.SZArray,
                         Element: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char } },
                        { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 },
                        { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }])
            {
                var length = Pop();
                var start = Pop();
                var arr = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_string_from_chararray_slice((Dn2CppArrayN*)({arr.Expr}), {start.Expr}, {length.Expr})");
                return;
            }
            // new string(char* value) — a single NUL-terminated pointer (no explicit
            // length). Reached on Windows by Environment.GetOSVersion's
            // `fixed (char* c = osvi.szCSDVersion) { ... new string(c); }` over a
            // fixed-size native struct field; a null pointer yields Empty (the real
            // ctor's documented behavior for this extern/VM-implemented overload).
            // The pointee decides the DECODE, so char* and sbyte* take separate
            // helpers rather than one scan: char* is UTF-16, sbyte* is narrow bytes
            // through the system ANSI code page (the arm below). Reading either as
            // the other garbles non-ASCII text silently — no exception, no diagnostic.
            if (sps is [{ Kind: TypeKind.Pointer,
                          Element: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char } }])
            {
                var ptr = Pop();
                Push(StackKind.Ref, "Dn2CppString*", $"dn2cpp_string_from_wcs((const char16_t*)({ptr.Expr}))");
                return;
            }
            // The single-pointer form reads through the first NUL. A counted slice
            // can contain NULs and an explicit Encoding supplies its own decoder.
            if (sps is [{ Kind: TypeKind.Pointer,
                          Element: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.SByte } }])
            {
                var ptr = Pop();
                Push(StackKind.Ref, "Dn2CppString*", $"dn2cpp_string_from_mbs((const char*)({ptr.Expr}))");
                return;
            }
            if (sps.Length is 3 or 4
                && sps[0] is { Kind: TypeKind.Pointer, Element.Primitive: PrimitiveTypeCode.SByte }
                && sps[1].Primitive == PrimitiveTypeCode.Int32 && sps[2].Primitive == PrimitiveTypeCode.Int32
                && (sps.Length == 3 || sps[3].Class is { FullName: "System.Text.Encoding", Module.AssemblyName: "System.Private.CoreLib" }))
            {
                string? encoding = sps.Length == 4 ? Cast(Pop(), CppTypes.Of(sps[3])) : null;
                string length = Pop().Expr;
                string start = Pop().Expr;
                string pointer = Pop().Expr;
                string bytes = NewTemp("const char*");
                string explicitEncoding = encoding is null ? "false" : $"{encoding} != nullptr";
                Emit($"{bytes} = dn2cpp_string_mbs_slice((const char*)({pointer}), {start}, {length}, {explicitEncoding});");
                string decode = $"dn2cpp_string_from_mbs_bytes({bytes}, {length})";
                if (encoding is not null)
                {
                    var body = StringFromEncodingBody();
                    // Encoding.GetString(span) pins an empty span at address 1. A custom
                    // GetCharCount can observe that call even with zero input bytes.
                    string data = $"({length} == 0 ? (void*)1 : (void*){bytes})";
                    string encoded = DirectCall(body, new[] { data, length, encoding });
                    decode = $"{explicitEncoding} && {bytes} != nullptr ? {encoded} : {decode}";
                }
                Push(StackKind.Ref, "Dn2CppString*", decode);
                return;
            }
            // new string(char* value, int startIndex, int length) — copy
            // `length` UTF-16 code units starting at `value + startIndex` (the unsafe-lane
            // pointer model represents `char*` as void*). Reached by SRM's
            // MemoryBlock.PeekUtf16 (the little-endian fast path: a char* into the metadata
            // blob, startIndex 0, byteCount/2 units). The copy is verbatim — embedded NUL
            // and lone surrogates are preserved (length is explicit, not NUL-terminated),
            // matching the real ctor (verified by real.NET probe).
            if (sps is [{ Kind: TypeKind.Pointer,
                          Element: { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char } },
                        { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 },
                        { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }])
            {
                var length = Pop();
                var start = Pop();
                var ptr = Pop();
                Push(StackKind.Ref, "Dn2CppString*",
                    $"dn2cpp_string_from_chars((char16_t*)({ptr.Expr}) + ({start.Expr}), {length.Expr})");
                return;
            }
            throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: new string(...) overload "
                + $"with {sps.Length} param(s) is not supported yet (span<char> / char[] / (char,count)) "
                + $"[{string.Join(", ", sps.Select(p => p.Kind + (p.Kind == TypeKind.Class ? ":" + _c.GenericDefFullName(p.Class!) : "")))}]");
        }

        // `new <RuntimeExceptionType>(...)` in a build without the CoreLib IL:
        // the ctor MemberReference has nothing to resolve against, but the type
        // is one of the runtime-raised exception types whose shared runtime
        // handle exists unconditionally, so the newobj intercepts by name into
        // the same uniform dn2cpp_exception_new object the resolved path
        // (below) builds — Message / innerException recovered from the exact
        // (string) / (string, Exception) ctor shapes, null otherwise.
        if (handle.Kind == HandleKind.MemberReference
            && CoreIntrinsics.RuntimeExceptionTypeInfo(NewobjTypeName(handle)) is { } runtimeExTi
            && _c.TryResolveMemberRefMethod(_module, (MemberReferenceHandle)handle, _method.Context) is null)
        {
            var reps = _reader.GetMemberReference((MemberReferenceHandle)handle)
                .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes;
            int rMsgIdx = Compilation.ExceptionMessageArgIndex(reps);
            int rInnerIdx = Compilation.ExceptionInnerArgIndex(reps);
            bool barrierPostPhase = NewobjTypeName(handle) == "System.Threading.BarrierPostPhaseException";
            if (barrierPostPhase && reps.Length == 1 && IsExceptionParam(reps[0]))
                rInnerIdx = 0;
            string rMessage = "nullptr";
            string rInner = "nullptr";
            for (int i = reps.Length - 1; i >= 0; i--)
            {
                var a = Pop();
                if (i == rMsgIdx)
                    rMessage = Cast(a, "Dn2CppString*");
                else if (i == rInnerIdx)
                    rInner = Cast(a, "Dn2CppObject*");
            }
            string rex = NewTemp("Dn2CppObject*");
            string allocation = barrierPostPhase
                ? $"dn2cpp_barrier_post_phase_exception({rMessage}, {rInner})"
                : $"dn2cpp_exception_new({runtimeExTi}, {rMessage}, {rInner})";
            Emit($"{rex} = {allocation};");
            _stack.Add(new StackEntry(rex, StackKind.Ref, "Dn2CppObject*",
                StaticType: TypeDesc.MakeExternal(NewobjTypeName(handle))));
            return;
        }

        // `new <dynamic-codegen-surface type>(...)` (DynamicMethod, ILGenerator,
        // ...): the ctor body is cut at reachability, so resolving and
        // DirectCall-ing it would name a symbol that never exists. Intercepted
        // by name BEFORE resolution — this also covers configs where the
        // declaring assembly isn't loaded at all (the MemberReference resolves
        // to nothing) — dropping the args and throwing the same catchable
        // PlatformNotSupportedException the call-site lowering emits. The
        // placeholder pushed after the [[noreturn]] throw is unreachable and
        // only keeps the eval stack typed. Surface types are never value types,
        // so the object shape is a plain reference.
        if (CoreIntrinsics.IsDynamicCodegenType(NewobjTypeName(handle)))
        {
            var dcps = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            for (int i = dcps.Length - 1; i >= 0; i--)
                Pop();
            Emit($"dn2cpp_throw_platform_not_supported(\"{NewobjTypeName(handle)}..ctor"
                + " requires dynamic code generation\");");
            _stack.Add(new StackEntry("nullptr", StackKind.Ref, "Dn2CppObject*",
                StaticType: TypeDesc.MakeExternal(NewobjTypeName(handle))));
            return;
        }

        // `new Socket(...)` / `new NetworkStream(...)` / `new SocketAsyncEventArgs()`: the
        // ctor body is cut at reachability (Compilation.IsAbsentNetworkPalMember), so
        // resolving and DirectCall-ing it would name a symbol that never exists. Same
        // pre-resolution, name-keyed shape as the dynamic-codegen arm above and for the same
        // two reasons — it also covers a config where the declaring assembly is not loaded —
        // and it throws the sentence the call site throws. Only the TYPE test is needed here:
        // System.Net.Dns is static, and a nested socket type's ctor is reachable only from a
        // member of its declaring type, which the cut already deleted. Surface types are
        // never value types, so the object shape is a plain reference.
        if (!_c.SupportsSocketPal && CoreIntrinsics.IsAbsentNetworkPalType(NewobjTypeName(handle)))
        {
            var nps = handle.Kind == HandleKind.MemberReference
                ? _reader.GetMemberReference((MemberReferenceHandle)handle)
                    .DecodeMethodSignature(_c.SigProvider, _method.Context).ParameterTypes
                : ResolveMethodDef((MethodDefinitionHandle)handle).Signature.ParameterTypes;
            for (int i = nps.Length - 1; i >= 0; i--)
                Pop();
            Emit("dn2cpp_throw_platform_not_supported(\""
                + Compilation.AbsentNetworkPalThrowMessage(NewobjTypeName(handle), ".ctor") + "\");");
            _stack.Add(new StackEntry("nullptr", StackKind.Ref, "Dn2CppObject*",
                StaticType: TypeDesc.MakeExternal(NewobjTypeName(handle))));
            return;
        }

        MethodInfo ctor = handle.Kind switch
        {
            HandleKind.MethodDefinition => ResolveMethodDef((MethodDefinitionHandle)handle),
            HandleKind.MemberReference when _reader.GetMemberReference((MemberReferenceHandle)handle).Parent.Kind == HandleKind.TypeSpecification
                => _c.ResolveMemberRefMethod(_module, (MemberReferenceHandle)handle, _method.Context),
            // A non-generic ctor in another loaded assembly — e.g. an iterator's
            // `throw new NotSupportedException(...)` where the exception's IL
            // lives in the CoreLib passed with -r.
            HandleKind.MemberReference when _c.TryResolveMemberRefMethod(_module, (MemberReferenceHandle)handle, _method.Context) is { } real
                => real,
            _ => throw new NotSupportedException(
                $"newobj of external type {NewobjTypeName(handle)} is not supported yet"),
        };
        EmitResolvedConstruction(ctor, insn.Token);
    }

    private void EmitResolvedConstruction(MethodInfo ctor, int token)
    {
        var cls = ctor.DeclaringClass;

        if (CoreIntrinsics.IsRuntimeTypeHandleConstructor(ctor))
        {
            var type = TypeDesc.MakeClass(cls);
            Push(CppTypes.KindOf(type), CppTypes.Of(type), RuntimeTypeHandleConstructorValue());
            return;
        }

        if (!cls.IsBeforeFieldInit || cls.InvalidStaticCctor is not null)
            EnsureCctorBefore(cls);

        if (_intrinsics is not null && _intrinsics.TryEmitNewobj(this, ctor))
            return;

        // A same-assembly `new MyTask(...)` on an adopted custom async task type. `.ctor` is
        // outside the mapped contract and the MemberRef pre-scan cannot see a MethodDef, so
        // this is the fail-loud hole the adoption owes: the type is an empty intrinsic shell
        // whose ctor body reachability already cut, and both tails below would call it.
        if (_c.AdoptedAsyncKey(cls) is { } adoptedKey)
            throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: newobj {cls.FullName}"
                + $"{SigArgs(ctor.Signature)} — {cls.FullName} is a custom async task type, which "
                + $"dn2cpp models by adopting it into its intrinsic Task family (as {adoptedKey}) "
                + "rather than transpiling the library's own scheduler and object-pool machinery. "
                + "Only the members the C# compiler and the await pattern require are mapped; a "
                + $"constructor is not one of them. Remedy: --no-adopt-async {cls.Module.AssemblyName}, "
                + "so the library's real IL transpiles instead");

        // Exception objects always reserve their runtime prefix. Opaque types seed
        // positional arguments; emitted subclasses run the real ctor chain so both
        // specialized prefix initialization and user field writes land.
        if (Compilation.IsInterceptedExceptionCtor(cls, ctor.Signature.ParameterTypes))
        {
            TaintIfCanonical(cls, "newobj");
            var eps = ctor.Signature.ParameterTypes;
            int msgIdx = Compilation.ExceptionMessageArgIndex(eps);
            int innerIdx = Compilation.ExceptionInnerArgIndex(eps);
            // Pop each arg once for both forms: keep the full arg list for a derived
            // ctor's DirectCall, and capture the message / inner casts for the OPAQUE
            // path only. Exact AggregateException uses its collection arm above.
            // A derived exception seeds neither here — its real ctor chain runs
            // and the base System.Exception::.ctor intrinsic stores them (see
            // MethodCompiler.EmitIntrinsic.Numbers.cs), which fixes the Argument* family
            // the positional recovery misread.
            var ctorArgExprs = new string[eps.Length];
            string message = "nullptr";
            string inner = "nullptr";
            for (int i = eps.Length - 1; i >= 0; i--)
            {
                var a = Pop();
                ctorArgExprs[i] = Cast(a, CppTypes.Of(eps[i]));
                if (i == msgIdx)
                    message = Cast(a, "Dn2CppString*");
                else if (i == innerIdx)
                    inner = Cast(a, "Dn2CppObject*");
            }
            // An OPAQUE exception intrinsic — System.Exception itself and
            // System.AggregateException — has no emitted layout to allocate: its struct is
            // not even rooted at Dn2CppExceptionObject (Exception) or is a runtime object
            // whose extra state the runtime, not the emitted struct, describes
            // (AggregateException.InnerExceptions). The uniform allocator IS its layout,
            // and its ctor body has nothing we model to write.
            if (cls.IsIntrinsicType)
            {
                string opaqueTi = CoreIntrinsics.RuntimeExceptionTypeInfo(cls.FullName)
                    ?? throw UnresolvedRuntimeType("intrinsic exception construction", TypeDesc.MakeClass(cls), token);
                string e = NewTemp("Dn2CppObject*");
                Emit($"{e} = dn2cpp_exception_new({opaqueTi}, {message}, {inner});");
                _stack.Add(new StackEntry(e, StackKind.Ref, "Dn2CppObject*",
                    StaticType: TypeDesc.MakeClass(cls)));
                return;
            }
            // Every other exception type — including the BCL ones the runtime also raises
            // (ArgumentNullException, FormatException, …) — is allocated at its emitted size
            // and constructed by its REAL ctor, so a field the type declares
            // (ArgumentException._paramName) has storage and a value. The stamped handle is
            // CppTypeInfoName, which for those types is the runtime's own handle (carrying
            // the emitted vtable + size by then, see EmitTypeBinds) — so the object is the
            // same type to catch/isinst/typeof as one the runtime raised, and a callvirt of
            // a virtual it declares finds a slot. The alloc is zero-filled, so message/inner
            // start null and the ctor chain fills them through the base
            // System.Exception::.ctor intrinsic. No positional seeding here: it would
            // misread ArgumentNullException(paramName) as a (message) shape, whereas the
            // ctor chain lands the BCL-computed message whatever the derived shape.
            string exTi = "&" + cls.CppTypeInfoName;
            string derived = NewTemp(cls.CppStructName + "*");
            Emit($"{derived} = ({cls.CppStructName}*)dn2cpp_alloc(sizeof({cls.CppStructName}));");
            Emit($"((Dn2CppObject*){derived})->type = {exTi};");
            // Seed System.Exception's base HResult default (COR_E_EXCEPTION). The alloc
            // is zero-filled, and dn2cpp's base System.Exception::.ctor intrinsic (unlike
            // real .NET's, which does the `_HResult = COR_E_EXCEPTION` field write) only
            // stores message/inner — so without this a derived exception that never calls
            // set_HResult would read HResult 0 instead of the base default. The derived
            // ctor chain's own set_HResult (e.g. ArgumentException's COR_E_ARGUMENT), run
            // by the DirectCall below, overwrites it with the per-type value.
            Emit($"((Dn2CppExceptionObject*){derived})->hresult = (int32_t)0x80131500;");
            if (Compilation.EffectiveFinalize(cls) is { } finD && _c.Reachable.Contains(finD))
                Emit($"dn2cpp_register_finalizer((Dn2CppObject*){derived});");
            var derivedCallArgs = new List<string> { derived };
            derivedCallArgs.AddRange(ctorArgExprs);
            Emit($"{DirectCall(ctor, derivedCallArgs, ReceiverFact.NonNull)};");
            _stack.Add(new StackEntry(derived, StackKind.Ref, cls.CppStructName + "*",
                StaticType: TypeDesc.MakeClass(cls), Receiver: ReceiverFact.NonNull));
            return;
        }

        if (cls.IsDelegate)
        {
            // The delegate object is stamped with its class's type-info.
            TaintIfCanonical(cls, "newobj");
            // A delegate created for an intrinsic consumer (e.g. Comparison<int>
            // newobj'd for Array.Sort, whose intrinsic body never names the delegate
            // in a reachable signature) enters the emit set through no other edge,
            // leaving its struct / type-info / dginvoke undeclared. Note it so the
            // delegate layout + invoker are emitted. Already-emitted delegates
            // (named in a reachable signature) are unaffected — ComputeEmitted wins.
            NoteReferencedType(cls);
            var fnPtr = Pop();
            var target = Pop();
            var closed = _pendingClosedDelegate;
            if (closed is not null && (closed.Target != fnPtr.DelegateMethod || cls != closed.Type
                || fnPtr.DelegateVirtual || !fnPtr.DelegateAddressReady))
                ThrowSharedTaint("ldftn", "unexpected closed delegate operand");
            _pendingClosedDelegate = null;
            // A raw address does not identify the delegate adapter or bound method.
            if (fnPtr.DelegateMethod is null && fnPtr.DelegateTag is null)
                throw new NotSupportedException(
                    $"{_method.DeclaringClass.FullName}.{_method.Name}: a delegate target without a preserved method identity is not supported");
            string dg = NewTemp(cls.CppStructName + "*");
            Emit($"{dg} = ({cls.CppStructName}*)dn2cpp_alloc(sizeof({cls.CppStructName}));");
            Emit($"((Dn2CppObject*){dg})->type = &{cls.CppTypeInfoName};");
            Emit($"{dg}->f_target = {Cast(target, "Dn2CppObject*")};");
            Emit($"{dg}->f_method = {Cast(fnPtr, "void*")};");
            // .NET's constructor of a delegate closed over an instance method refuses a
            // null target; a virtual slot load has already refused it.
            var invokeRow = cls.Methods.FirstOrDefault(candidate => candidate.Name == "Invoke");
            bool ClosesOverInstance(MethodInfo bound) => !bound.IsStatic && invokeRow is not null
                && invokeRow.Signature.ParameterTypes.Length == bound.Signature.ParameterTypes.Length;
            bool OpensSchedulerOperation(MethodInfo bound)
            {
                if (!CoreIntrinsics.IsTaskSchedulerOperation(bound)) return false;
                if (invokeRow is not null && invokeRow.Signature.ParameterTypes.Length == bound.Signature.ParameterTypes.Length)
                    return false; // Closed-instance binding keeps its receiver slot.
                if (invokeRow is null || invokeRow.Signature.ReturnType != bound.Signature.ReturnType
                    || invokeRow.Signature.ParameterTypes.Length != bound.Signature.ParameterTypes.Length + 1)
                    return false;
                var parameters = invokeRow.Signature.ParameterTypes;
                if (CoreIntrinsics.IsTaskSchedulerId(bound))
                    return _c.IsTaskSchedulerDelegateArgument(parameters[0], bound.DeclaringClass);
                return _c.IsTaskSchedulerDelegateArgument(parameters[0], bound.DeclaringClass)
                    && _c.IsTaskSchedulerDelegateArgument(parameters[1], bound.Signature.ParameterTypes[0].Class!)
                    && (bound.Signature.ParameterTypes.Length == 1 || parameters[2] == bound.Signature.ParameterTypes[1]);
            }
            bool OpensTaskException(MethodInfo bound)
            {
                if (!CoreIntrinsics.IsTaskAddException(bound) || invokeRow is null
                    || invokeRow.Signature.ReturnType != bound.Signature.ReturnType
                    || invokeRow.Signature.ParameterTypes.Length != bound.Signature.ParameterTypes.Length + 1)
                    return false;
                var parameters = invokeRow.Signature.ParameterTypes;
                return _c.IsTaskSchedulerDelegateArgument(parameters[0], bound.DeclaringClass)
                    && _c.IsTaskExceptionDelegateArgument(parameters[1])
                    && (bound.Signature.ParameterTypes.Length == 1 || parameters[2] == bound.Signature.ParameterTypes[1]);
            }
            bool OpensTaskFinish(MethodInfo bound) => CoreIntrinsics.IsTaskFinish(bound)
                && invokeRow is not null && invokeRow.Signature.ReturnType == bound.Signature.ReturnType
                && invokeRow.Signature.ParameterTypes is [{ } receiver, { } executed]
                && _c.IsTaskSchedulerDelegateArgument(receiver, bound.DeclaringClass)
                && executed == bound.Signature.ParameterTypes[0];
            bool OpensTaskOperation(MethodInfo bound) => OpensSchedulerOperation(bound) || OpensTaskException(bound) || OpensTaskFinish(bound);
            bool UnsupportedSchedulerOpen(MethodInfo bound) => (CoreIntrinsics.IsTaskSchedulerOperation(bound) || CoreIntrinsics.IsTaskAddException(bound) || CoreIntrinsics.IsTaskFinish(bound))
                && (invokeRow is null || invokeRow.Signature.ParameterTypes.Length != bound.Signature.ParameterTypes.Length)
                && !OpensTaskOperation(bound);
            const string unsupportedSchedulerOpen = "TaskScheduler operation open delegate requires assignable scheduler/task references and an exact remaining signature";
            string SchedulerOperationAdapter(MethodInfo bound)
            {
                NoteNamedFtnTarget(bound.Emittable);
                // Open ldftn binds no receiver: discard the delegate's target slot,
                // not its first Invoke argument. The managed body owns null semantics.
                string receiverCpp = NfiErasedAbi(CppTypes.Of(invokeRow!.Signature.ParameterTypes[0]));
                if (CoreIntrinsics.IsTaskSchedulerId(bound))
                    return $"(void*)+[](Dn2CppObject*, {receiverCpp} self) -> int32_t {{ return {bound.Emittable.CppName}((Dn2CppObject*)self); }}";
                string taskCpp = NfiErasedAbi(CppTypes.Of(invokeRow.Signature.ParameterTypes[1]));
                var lifecycle = CoreIntrinsics.ClassifyTaskLifecycle(bound);
                if (lifecycle.Kind == TaskLifecycleKind.Finish)
                    return $"(void*)+[](Dn2CppObject*, {receiverCpp} self, {taskCpp} executed) -> void {{ {bound.Emittable.CppName}((Dn2CppTask*)self, executed); }}";
                if (lifecycle.IsAddException)
                {
                    bool withCancellation = lifecycle.Kind == TaskLifecycleKind.AddExceptionWithCancellation;
                    string parameter = withCancellation ? ", int32_t cancellation" : "";
                    string argument = withCancellation ? ", cancellation" : "";
                    return $"(void*)+[](Dn2CppObject*, {receiverCpp} self, {taskCpp} value{parameter}) -> void {{ {bound.Emittable.CppName}((Dn2CppTask*)self, (Dn2CppObject*)value{argument}); }}";
                }
                bool inline = CoreIntrinsics.IsTaskSchedulerInline(bound);
                string tailParameter = inline ? ", int32_t queued" : "";
                string tailArgument = inline ? ", queued" : "";
                string result = inline ? "int32_t" : "void";
                return $"(void*)+[](Dn2CppObject*, {receiverCpp} self, {taskCpp} task{tailParameter}) -> {result} {{ return {bound.Emittable.CppName}((Dn2CppObject*)self, (Dn2CppTask*)task{tailArgument}); }}";
            }
            string nullTargetCheck = $"if ({dg}->f_target == nullptr) dn2cpp_throw_delegate_null_this();";
            bool identityEmitted = false;
            bool originsSelected = false;
            if (!fnPtr.DelegateAddressReady && fnPtr.DelegateTag is { } tag)
            {
                originsSelected = true;
                if (tag == UntrackedDelegateTag)
                    throw new NotSupportedException(
                        $"{_method.DeclaringClass.FullName}.{_method.Name}: a delegate target loaded from an address-taken local cannot preserve delegate identity");
                if (tag == "0")
                    throw new NotSupportedException(
                        $"{_method.DeclaringClass.FullName}.{_method.Name}: a delegate target without a preserved method identity is not supported");
                // A literal names a load; a variable can also carry 0 for no origin
                // or -1 for a copied address-taken local.
                bool literal = tag.All(char.IsAsciiDigit);
                if (!literal)
                {
                    Emit($"if ({tag} < 0) dn2cpp_throw_not_supported_msg(\"a delegate target loaded from an address-taken local cannot preserve delegate identity\");");
                    Emit($"if ({tag} == 0) dn2cpp_throw_not_supported_msg(\"a delegate target without a preserved method identity is not supported\");");
                }
                foreach (var origin in _ftnOrigins.OrderBy(pair => pair.Key))
                {
                    if (literal && origin.Key.ToString() != tag)
                        continue;
                    var (method, isVirtual, fromVirtFtn) = origin.Value;
                    if (!ClosesOverInstance(method))
                        _c.NoteReceiver(_method, method, ReceiverFact.MayBeNull);
                    if (UnsupportedSchedulerOpen(method))
                    {
                        if (literal) throw new NotSupportedException(unsupportedSchedulerOpen);
                        Emit($"if ({tag} == {origin.Key}) dn2cpp_throw_not_supported_msg(\"{unsupportedSchedulerOpen}\");");
                        continue;
                    }
                    if (invokeRow is not null)
                    {
                        int invokeArity = invokeRow.Signature.ParameterTypes.Length;
                        int targetArity = method.Signature.ParameterTypes.Length;
                        if (!OpensTaskOperation(method) && invokeArity != targetArity
                            && (!method.IsStatic || invokeArity != targetArity - 1
                                || CppTypes.KindOf(method.Signature.ParameterTypes[0]) != StackKind.Ref))
                            continue;
                    }
                    NoteFtnTarget(method, fromVirtFtn);
                    string? adapterExpr = OpensTaskOperation(method)
                        ? SchedulerOperationAdapter(method)
                        : DelayedDelegateAddress(method, origin.Key - 1, fromVirtFtn, cls);
                    Emit(literal ? "{" : $"if ({tag} == {origin.Key}) {{");
                    if (OpensTaskOperation(method))
                        Emit($"    {dg}->f_target = nullptr;");
                    if (ClosesOverInstance(method))
                        Emit("    " + nullTargetCheck);
                    if (adapterExpr is not null)
                        Emit($"    {dg}->f_method = {adapterExpr};");
                    if (!method.Handle.IsNil || _c.IsRuntimeObjectFunction(method))
                    {
                        foreach (var arg in method.Context.MethodArgs)
                            _c.NoteTypeIdentityClosure(arg, keepSeed: false);
                        Emit($"    {dg}->f_identity = &{_c.NoteDelegateIdentity(method, isVirtual, cls)};");
                        identityEmitted = literal;
                    }
                    Emit("}");
                }
            }
            if (!originsSelected && fnPtr.DelegateMethod is { } openMethod)
            {
                if (UnsupportedSchedulerOpen(openMethod)) throw new NotSupportedException(unsupportedSchedulerOpen);
                if (OpensTaskOperation(openMethod))
                {
                    Emit($"{dg}->f_target = nullptr;");
                    Emit($"{dg}->f_method = {SchedulerOperationAdapter(openMethod)};");
                }
            }
            if (!originsSelected && fnPtr.DelegateMethod is { } boundMethod)
            {
                if (ClosesOverInstance(boundMethod))
                    Emit(nullTargetCheck);
                else
                    _c.NoteReceiver(_method, boundMethod, ReceiverFact.MayBeNull);
            }
            // The identity is emitted with the method rows, spelled as they spell the
            // declaring type and arguments; the arguments only need type-infos.
            // An own-instance template identity is normalized through its receiver.
            if (!identityEmitted && fnPtr.DelegateMethod is { } delegateMethod
                && (!delegateMethod.Handle.IsNil || _c.IsRuntimeObjectFunction(delegateMethod)))
            {
                foreach (var arg in delegateMethod.Context.MethodArgs)
                    _c.NoteTypeIdentityClosure(arg, keepSeed: false);
                string identity = _emitDelegateRegistryRow ? RegistryTarget + ".identity"
                    : closed is not null ? closed.Pair + "->identity"
                    : "&" + _c.NoteDelegateIdentity(delegateMethod, fnPtr.DelegateVirtual, cls);
                Emit($"{dg}->f_identity = {identity};");
            }
            Emit($"dn2cpp_gc_write_barrier((void*)({dg}));");
            _stack.Add(new StackEntry(dg, StackKind.Ref, cls.CppStructName + "*", StaticType: TypeDesc.MakeClass(cls)));
            return;
        }

        // A class the reachability cut deletes WHOLESALE (the compiled-Regex
        // classes) has no .ctor body either, so a newobj of it would call a symbol nothing
        // emitted — the same C++ link error the call path rules out, arriving through the
        // other door. Both are dead today, which is precisely why opening a path to one must
        // fail here rather than at link time. The name-keyed families are unaffected:
        // ".ctor" is in none of their name sets.
        // Gen2GcCallback has callable refusal bodies, but must still reject newobj
        // BEFORE the generic path allocates and registers a finalizer.
        if (CoreIntrinsics.LoweredRuntimePrimitive(ctor.DeclaringClass.FullName, ctor.Name))
        {
            if (CoreIntrinsics.IsGen2GcCallbackRefusal(ctor))
                throw new NotSupportedException(
                    $"{_method.DeclaringClass.FullName}.{_method.Name}: newobj System.Gen2GcCallback "
                    + "— native allocation of Gen2 GC notification objects is not supported.");
            throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: newobj "
                + $"{ctor.DeclaringClass.FullName} — the reachability cut deletes this class "
                + "wholesale (CoreIntrinsics.LoweredRuntimePrimitive), so its constructor has no "
                + "emitted body to call.");
        }

        var ps = ctor.Signature.ParameterTypes;
        var ctorArgs = new string[ps.Length];
        for (int i = ps.Length - 1; i >= 0; i--)
        {
            var argument = Pop();
            ctorArgs[i] = Cast(argument, CppTypes.Of(ps[i]));
        }

        if (cls.IsValueType)
        {
            // No type-info is baked (the struct lives unboxed), so a
            // placeholder-bearing satellite struct ctor is a plain direct-call
            // edge — shareable when the ctor body itself is.
            string val = NewTemp(cls.CppStructName);
            Emit($"{val} = {cls.CppStructName}{{}};");
            var vargs = new List<string> { $"&{val}" };
            vargs.AddRange(ctorArgs);
            Emit($"{DirectCall(ctor, vargs)};");
            _stack.Add(new StackEntry(val, StackKind.Struct, cls.CppStructName));
            return;
        }

        // A reference allocation stamps the class's own type-info — a shared
        // body allocating an owner-group satellite (KeyCollection and friends)
        // stamps the real instantiation's type-info out of an rgctx slot keyed
        // on the newobj ctor token instead. The size is group-uniform: the
        // alias structs share the canonical layout, so sizeof the canonical
        // struct is every member's allocation size.
        string allocTi = SharedTrial && Compilation.ContainsCanonPlaceholder(cls)
            ? "(const Dn2CppTypeInfo*)"
              + RgctxSlotAccess(RgctxSlotKind.ClassAlloc, _callSiteToken, "newobj", cls.FullName)
            : "&" + cls.CppTypeInfoName;
        string obj = NewTemp(cls.CppStructName + "*");
        Emit($"{obj} = ({cls.CppStructName}*)dn2cpp_alloc(sizeof({cls.CppStructName}));");
        Emit($"((Dn2CppObject*){obj})->type = {allocTi};");
        // Register with Boehm's finalizer queue only for a type whose effective
        // Finalize is actually reached — a program with no finalizable type never
        // touches dn2cpp_register_finalizer, so it never pays for the (lazily-started)
        // finalizer thread. Gating on Reachable, not merely on a non-null
        // EffectiveFinalize, is what keeps a subclass of an OPAQUE INTRINSIC BASE with
        // a real Finalize (EventSource: `~EventSource()` exists but is intrinsic-cut, so
        // never reached) from registering against a null type-info slot and starting the
        // thread for nothing. For an ordinary transpiled `~Foo()`,
        // Compilation.ReachAllocatedType has already put it in Reachable, so this is the
        // same set the type-info finalize slot is emitted from (CppEmitter). Registration
        // happens BEFORE the ctor runs, matching .NET: an object is finalizable from the
        // moment it is allocated, so a throwing ctor still leaves the (partially
        // constructed) object to be finalized.
        if (Compilation.EffectiveFinalize(cls) is { } fin && _c.Reachable.Contains(fin))
            Emit($"dn2cpp_register_finalizer((Dn2CppObject*){obj});");
        var allArgs = new List<string> { obj };
        allArgs.AddRange(ctorArgs);
        Emit($"{DirectCall(ctor, allArgs, ReceiverFact.NonNull)};");
        // Thread the constructed type as StaticType so a `new List<T>{...}` passed
        // straight into string.Join/Concat (no local binding) is recognised by
        // TryListBacking — the same lift as for call results / fields.
        _c.AddConservativeArraySearchType(TypeDesc.MakeClass(cls));
        _stack.Add(new StackEntry(obj, StackKind.Ref, cls.CppStructName + "*", StaticType: TypeDesc.MakeClass(cls),
            Receiver: ReceiverFact.NonNull));
    }

    private string PopTaskSourceState(System.Collections.Immutable.ImmutableArray<TypeDesc> parameters, out string options)
    {
        string state = "nullptr";
        options = "0";
        for (int i = parameters.Length - 1; i >= 0; i--)
        {
            var value = Pop();
            if (parameters[i].IsObject)
                state = Cast(value, "Dn2CppObject*");
            else if (parameters[i] is { Kind: TypeKind.Class, Class.FullName: "System.Threading.Tasks.TaskCreationOptions" })
                options = Cast(value, "int32_t");
        }
        return state;
    }

    /// <summary>The cold-task <c>new Task(...)</c> / <c>new Task&lt;TResult&gt;(...)</c>
    /// lowering: pop the delegate (plus its <c>object? state</c> argument for the
    /// Action&lt;object?&gt; form) and push a pending Dn2CppTask* carrying the unstarted
    /// work — Task.Start / RunSynchronously claims and runs it. <paramref name="tres"/>
    /// is Task&lt;TResult&gt;'s result type (null for the non-generic Task); it picks the
    /// result-kind thunk exactly like Task.Run&lt;TResult&gt;. Creation options remain
    /// observable; cancellation and scheduling retain the existing native contract
    /// (the pool, or the calling thread for RunSynchronously).</summary>
    private void EmitColdTaskCtor(TypeDesc? tres, System.Collections.Immutable.ImmutableArray<TypeDesc> ps,
                                  TypeDesc taskType)
    {
        if (ps.Length == 0 || ps[0] is not { Kind: TypeKind.Class, Class: { } delCls })
            throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: new Task ctor shape is not supported " +
                "(expected a leading Action/Func delegate)");
        // Action<object?> (arity 1) / Func<object?, TResult> (arity 2) mark the
        // state-carrying forms; plain Action (arity 0) / Func<TResult> (arity 1)
        // the stateless ones.
        bool hasState = delCls.Context.TypeArgs.Length == (tres is null ? 1 : 2);
        int kept = hasState ? 2 : 1; // delegate [+ state]
        string options = "0";
        string source = "nullptr";
        for (int i = ps.Length - 1; i >= kept; i--)
        {
            var hint = Pop();
            if (ps[i] is { Kind: TypeKind.Class, Class.FullName: "System.Threading.Tasks.TaskCreationOptions" })
                options = Cast(hint, "int32_t");
            else if (CppTypes.Of(ps[i]) == "Dn2CppCancelToken")
                source = $"({hint.Expr}).source";
        }
        EmitCanceledExcRegistration();
        var state = hasState ? Pop() : null;
        var del = Pop();
        string suffix = "void", invoke = "";
        if (tres is not null)
        {
            var result = new TaskCallbackResult(tres);
            suffix = result.WorkerSuffix ?? throw (hasState
                ? new NotSupportedException($"Task<{tres}> stateful result kind is unsupported")
                : UnsupportedTaskResult("new Task", tres));
            invoke = result.WorkerThunkArgument(hasState);
        }
        string fn = $"dn2cpp_task_cold_{suffix}" + (hasState ? "_state" : "");
        string stateArg = state is null ? "" : ", " + Cast(state, "Dn2CppObject*");
        PushStampedTask($"{fn}((Dn2CppObject*)({del.Expr}){stateArg}{invoke}, {options}, {source})", taskType);
    }

    /// <summary>The IValueTaskSource-backed <c>new ValueTask(&lt;T&gt;)(source,
    /// token)</c> lowering: pop (source, token), resolve the closed interface's
    /// GetStatus/GetResult/OnCompleted implementations through the source's interface table,
    /// and push a ValueTask over the pending task dn2cpp_vts_task returns
    /// (settled by a direct read or by the continuation the runtime registers via
    /// OnCompleted once the task is needed; the result kind tells the runtime how to
    /// read GetResult's return into the task's 8-byte result slot). Reach twin:
    /// <c>Compilation.ReachValueTaskSourceBridge</c>.</summary>
    private void EmitValueTaskSourceCtor(ClassInfo itf) =>
        Push(StackKind.Struct, "Dn2CppValueTask", ValueTaskSourceAwaiter(itf));

    /// <summary>The shared body of <see cref="EmitValueTaskSourceCtor"/>: pops (source,
    /// token) and returns the ValueTask expression, leaving the caller to place it —
    /// the <c>newobj</c> form pushes it, the <c>ldloca</c> + <c>call .ctor</c> form
    /// stores it through the receiver address.</summary>
    private string ValueTaskSourceAwaiter(ClassInfo itf)
    {
        if (_c.ValueTaskSourceMembers(itf) is not { } members)
            throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: new ValueTask(source, token) over " +
                $"{itf.FullName} without the GetResult/OnCompleted pair is not supported");
        var rt = members.GetResult.Signature.ReturnType;
        TaintIfCanonAnyValue(rt, "IValueTaskSource result");
        int kind = rt.IsVoid ? 0 : CppTypes.KindOf(rt) switch
        {
            StackKind.I4 => 1,
            StackKind.I8 => 2,
            StackKind.Ref => 3,
            StackKind.Struct => 4,
            _ => throw new NotSupportedException(
                $"{_method.DeclaringClass.FullName}.{_method.Name}: IValueTaskSource<{rt}> result kind " +
                "is not supported (void/int32/int64/reference/struct results only)"),
        };
        var actionCls = members.OnCompleted.Signature.ParameterTypes[0].Class!;
        _c.NoteReferencedType(itf);
        _c.NoteReferencedType(actionCls);
        EmitCanceledExcRegistration();
        var token = Pop();  // short token
        var src = Pop();    // IValueTaskSource(<T>) receiver
        string vts = NewTemp("Dn2CppObject*");
        Emit($"{vts} = {Cast(src, "Dn2CppObject*")};");
        Emit($"if ({vts} == nullptr) dn2cpp_throw_argument_null_param(\"source\");");
        string slots = NewTemp("const void**");
        NoteCanonicalItfDispatch(itf);
        Emit($"{slots} = dn2cpp_resolve_interface({vts}->type, &{ItfDispatchTi(itf).CppTypeInfoName});");
        TypeDesc taskType = rt.IsVoid
            ? Comp.FindClassByFullName("System.Threading.Tasks.Task") is { } task
                ? TypeDesc.MakeClass(task)
                : throw new InvalidOperationException("System.Threading.Tasks.Task is not loaded")
            : TaskTypeForResult(rt);
        string structResult = kind == 4
            ? $"+[](const void* __fn, Dn2CppObject* __src, int16_t __version) -> uint64_t {{ " +
              $"{CppTypes.Of(rt)} __result = reinterpret_cast<{CppTypes.Of(rt)} (*)(Dn2CppObject*, int32_t)>(" +
              $"const_cast<void*>(__fn))(__src, __version); " +
              $"return (uint64_t)(uintptr_t)dn2cpp_struct_result_box(&__result, (int32_t)sizeof({CppTypes.Of(rt)})); }}"
            : "nullptr";
        string bridge = $"dn2cpp_vts_task({vts}, (int16_t)({token.Expr}), " +
               $"{slots}[{members.GetStatus.VtableSlot}], {slots}[{members.GetResult.VtableSlot}], " +
               $"{slots}[{members.OnCompleted.VtableSlot}], " +
               $"&{actionCls.CppTypeInfoName}, {kind}, {structResult})";
        return $"Dn2CppValueTask{{ {StampTask(bridge, taskType)}, Dn2CppValueTask::Source }}";
    }

    // newobj and base .ctor share validation, snapshot inputs and enumerable materialization.
    private bool IsCoreLibAggregateDispatchConstructor(EntityHandle handle, MethodSignature<TypeDesc> signature)
    {
        if (signature.Header.RawValue != 0x20 || signature.GenericParameterCount != 0
            || signature.ReturnType is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Void })
            return false;
        MethodInfo? target = handle.Kind switch
        {
            HandleKind.MethodDefinition => ResolveMethodDef((MethodDefinitionHandle)handle),
            HandleKind.MemberReference => _c.ResolveMemberRefMethod(_module, (MemberReferenceHandle)handle, _method.Context),
            _ => null,
        };
        if (target is null || target.Handle.IsNil || target.Rva == 0 || target.Name != ".ctor"
            || target.Module.AssemblyName != "System.Private.CoreLib"
            || target.DeclaringClass.FullName != "System.AggregateException"
            || target.DeclaringClass.Module != target.Module
            || target.Attributes != (MethodAttributes.Assembly | MethodAttributes.HideBySig
                | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName)
            || target.ImplAttributes != MethodImplAttributes.IL)
            return false;
        var declared = target.Signature;
        return declared.Header.RawValue == 0x20 && declared.GenericParameterCount == 0
            && declared.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Void }
            && declared.ParameterTypes.SequenceEqual(signature.ParameterTypes);
    }

    private (string Inner, string Message, bool PreserveNullMessage) EmitAggregateConstructorArguments(MethodSignature<TypeDesc> signature,
        EntityHandle handle = default)
    {
        var parameters = signature.ParameterTypes;
        if ((parameters.Length == 1 || parameters is [{ IsString: true }, _])
            && parameters[^1] is { Kind: TypeKind.Class, Class: { } ediList }
            && ediList.Module.AssemblyName == "System.Private.CoreLib"
            && Comp.GenericDefFullName(ediList) == "System.Collections.Generic.List"
            && ediList.Context.TypeArgs is [{ Kind: TypeKind.Class, Class: { } edi }]
            && edi.Module.AssemblyName == "System.Private.CoreLib"
            && edi.FullName == "System.Runtime.ExceptionServices.ExceptionDispatchInfo"
            && IsCoreLibAggregateDispatchConstructor(handle.IsNil ? SRME.EntityHandle(_callSiteToken) : handle, signature))
        {
            var list = Pop();
            string ediMessage = parameters.Length == 2 ? Cast(Pop(), "Dn2CppString*") : "nullptr";
            var countGetter = Comp.ReachManagedMethod(ediList, "get_Count", static ps => ps.Length == 0)
                ?? throw new NotSupportedException("AggregateException requires List<ExceptionDispatchInfo>.Count.");
            var itemGetter = Comp.ReachManagedMethod(ediList, "get_Item", static ps =>
                ps is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }])
                ?? throw new NotSupportedException("AggregateException requires List<ExceptionDispatchInfo>.Item.");
            var sourceGetter = Comp.ReachManagedMethod(edi, "get_SourceException", static ps => ps.Length == 0)
                ?? throw new NotSupportedException("AggregateException requires ExceptionDispatchInfo.SourceException.");
            var listType = CppTypes.Of(TypeDesc.MakeClass(ediList));
            var receiver = NewTemp(listType);
            Emit($"{receiver} = {Cast(list, listType)};");
            Emit($"dn2cpp_null_check({receiver});");
            string count = NewTemp("int32_t");
            Emit($"{count} = {DirectCall(countGetter, new List<string> { receiver })};");
            string array = NewTemp("Dn2CppArrayRef*");
            Emit($"{array} = dn2cpp_newarr_ref({count});");
            string item = NewTemp(CppTypes.Of(TypeDesc.MakeClass(edi)));
            string index = NewTemp("int32_t");
            Emit($"for ({index} = 0; {index} < {count}; ++{index}) {{");
            Emit($"    {item} = ({CppTypes.Of(TypeDesc.MakeClass(edi))})({DirectCall(itemGetter, new List<string> { receiver, index })});");
            Emit($"    dn2cpp_null_check({item});");
            Emit($"    dn2cpp_gc_store_ref(&{array}->data[{index}], (Dn2CppObject*)({DirectCall(sourceGetter, new List<string> { item })}));");
            Emit("}");
            return (array, ediMessage, parameters.Length == 2);
        }
        bool IsSequence(TypeDesc t) =>
            t is { Kind: TypeKind.SZArray, Element: { } e } && IsExceptionParam(e)
            || t is { Kind: TypeKind.Class, Class: { } c }
                && Comp.GenericDefFullName(c) == "System.Collections.Generic.IEnumerable"
                && c.Context.TypeArgs is [{ } element] && IsExceptionParam(element);
        if (!(parameters.Length == 0
            || parameters is [{ IsString: true }]
            || parameters is [{ } sequenceType] && IsSequence(sequenceType)
            || parameters is [{ IsString: true }, { } innerType]
                && (IsExceptionParam(innerType) || IsSequence(innerType))))
            throw new NotSupportedException("AggregateException constructor shape is not supported.");
        string innerArr = "nullptr";
        string singleInner = "nullptr";
        string message = "nullptr";
        bool arrayArgument = false;
        bool singleArgument = false;
        StackEntry? sequence = null;
        TypeDesc? sequenceElement = null;
        for (int i = parameters.Length - 1; i >= 0; i--)
        {
            var a = Pop();
            if (parameters[i].IsString)
                message = Cast(a, "Dn2CppString*");
            else if (parameters[i] is { Kind: TypeKind.SZArray })
            {
                innerArr = Cast(a, "Dn2CppArrayRef*");
                arrayArgument = true;
            }
            else if (IsExceptionParam(parameters[i]))
            {
                singleInner = Cast(a, "Dn2CppObject*");
                singleArgument = true;
            }
            else if (parameters[i] is { Kind: TypeKind.Class, Class: { } enumerable }
                && Comp.GenericDefFullName(enumerable) == "System.Collections.Generic.IEnumerable"
                && enumerable.Context.TypeArgs is [{ } element] && IsExceptionParam(element))
            {
                sequence = a;
                sequenceElement = element;
            }
        }
        if (sequence is not null && sequenceElement is not null)
        {
            // CoreLib's enumerable ctor materializes through List<Exception>, including
            // its ICollection fast path and exception-safe enumerator disposal.
            var listClass = Comp.ListOf(sequenceElement)
                ?? throw new NotSupportedException("AggregateException's enumerable constructor requires the managed List<Exception> type.");
            var listCtor = Comp.ReachManagedMethod(listClass, ".ctor", ps =>
                ps is [{ Kind: TypeKind.Class, Class: { } c }]
                    && Comp.GenericDefFullName(c) == "System.Collections.Generic.IEnumerable", allocates: true)
                ?? throw new NotSupportedException("AggregateException's enumerable constructor requires List<Exception>(IEnumerable<Exception>).");
            var toArray = Comp.ReachManagedMethod(listClass, "ToArray", static ps => ps.Length == 0)
                ?? throw new NotSupportedException("AggregateException's enumerable constructor requires List<Exception>.ToArray().");
            Comp.NoteArrayEnumerableElement(sequenceElement);
            Emit($"if ({sequence.Expr} == nullptr) dn2cpp_throw_argument_null_param(\"innerExceptions\");");
            string list = NewTemp(listClass.CppStructName + "*");
            Emit($"{list} = ({listClass.CppStructName}*)dn2cpp_alloc(sizeof({listClass.CppStructName}));");
            Emit($"((Dn2CppObject*){list})->type = &{listClass.CppTypeInfoName};");
            Emit($"{DirectCall(listCtor, new List<string> { list, Cast(sequence, CppTypes.Of(listCtor.Signature.ParameterTypes[0])) })};");
            innerArr = NewTemp("Dn2CppArrayRef*");
            Emit($"{innerArr} = (Dn2CppArrayRef*){DirectCall(toArray, new List<string> { list })};");
        }
        if (arrayArgument)
            Emit($"if ({innerArr} == nullptr) dn2cpp_throw_argument_null_param(\"innerExceptions\");");
        if (singleArgument)
        {
            Emit($"if ({singleInner} == nullptr) dn2cpp_throw_argument_null_param(\"innerException\");");
            innerArr = NewTemp("Dn2CppArrayRef*");
            Emit($"{innerArr} = dn2cpp_newarr_ref(1);");
            Emit($"dn2cpp_gc_store_ref(&{innerArr}->data[0], {singleInner});");
        }
        return (innerArr, message, false);
    }

    /// <summary>Whether a parameter names <c>System.Diagnostics.StackFrame</c> (loaded
    /// as a Class with CoreLib on the reference set; External without it).</summary>
    private static bool IsStackFrameParam(TypeDesc t) =>
        t is { Kind: TypeKind.Class, Class.FullName: "System.Diagnostics.StackFrame" }
            or { Kind: TypeKind.External, ExternalName: "System.Diagnostics.StackFrame" };

    /// <summary>Whether a parameter names <c>System.Exception</c> exactly (the declared
    /// param type of the StackTrace(Exception, ...) ctors — never a derived type).</summary>
    private static bool IsExceptionParam(TypeDesc t) =>
        t is { Kind: TypeKind.Class, Class.FullName: "System.Exception" }
            or { Kind: TypeKind.External, ExternalName: "System.Exception" };

    /// <summary>The precise <c>StackFrame[]</c> array handle a StackTrace's frame array
    /// is stamped with, so <c>GetFrames()</c> hands back an exactly-typed array (and
    /// noting the element emits the symbol). Falls back to the shared reference-array
    /// handle in the pathological case where the program names StackTrace without
    /// StackFrame being resolvable at all.</summary>
    private string StackFrameArrayTypeInfo()
    {
        if (_c.FindClassByFullName("System.Diagnostics.StackFrame") is not { } sfCls)
            return "&dn2cpp_array_ref_type";
        var elem = TypeDesc.MakeClass(sfCls);
        _c.NoteArrayElementType(elem);
        return PreciseArrayTypeInfoExpr(elem);
    }

    /// <summary>The stack-trace model's newobj lowering. Covers EVERY ctor of both
    /// families (the sibling-overload rule): an overload left out would fall through to a
    /// raw struct allocation plus a call to a ctor whose body reachability cut, failing at
    /// link time.
    ///
    /// <para>Current captures use the live shadow stack. Exception constructors use the
    /// saved trace. A disabled target has neither. Forward skipFrames and
    /// the file-info request independently of whether symbols were found.</para>
    ///
    /// <para>The non-capturing ctors carry exactly what the caller gave them.
    /// StackTrace(IEnumerable&lt;StackFrame&gt;) is the one shape the runtime cannot serve
    /// (enumerating a managed sequence from C++) and is a request for a SPECIFIC trace, so
    /// it fails loud with a catchable PlatformNotSupportedException rather than silently
    /// reporting zero frames.</para></summary>
    private void EmitStackDiagnosticNewobj(bool isTrace, System.Collections.Immutable.ImmutableArray<TypeDesc> ps)
    {
        if (isTrace)
        {
            // StackTrace(StackFrame frame): a trace over the one supplied frame.
            if (ps is [{ } only] && IsStackFrameParam(only))
            {
                string f = Cast(Pop(), "Dn2CppObject*");
                Push(StackKind.Ref, "Dn2CppStackTrace*",
                    $"dn2cpp_stacktrace_of_frame({StackFrameArrayTypeInfo()}, {f})");
                return;
            }
            // StackTrace(IEnumerable<StackFrame> frames): the caller wants a specific
            // trace, and we cannot build it. Fail loud (see the summary).
            if (ps.Length == 1 && ps[0].Kind == TypeKind.Class && ps[0].Class?.GenericArity > 0)
            {
                Pop();
                Emit("dn2cpp_throw_platform_not_supported(\"System.Diagnostics.StackTrace"
                     + "(IEnumerable<StackFrame>) is not supported in AOT\");");
                Push(StackKind.Ref, "Dn2CppStackTrace*", "nullptr");
                return;
            }
            // The eight capturing overloads: [Exception][, int skipFrames][, bool
            // fNeedFileInfo] in every combination. Classified by parameter TYPES,
            // never by count (the overload rule in AGENTS.md — the two families
            // share arities), and classified FULLY before anything is popped: a
            // shape this table does not recognize must reach the fall-through
            // below with the operand stack untouched — a name-gated route may
            // decline a shape, never pop one wrongly.
            int at = 0;
            bool hasEx = ps.Length > at && IsExceptionParam(ps[at]);
            if (hasEx)
                at++;
            bool hasSkip = ps.Length > at
                && ps[at] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 };
            if (hasSkip)
                at++;
            bool hasNeedFileInfo = ps.Length > at
                && ps[at] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean };
            if (hasNeedFileInfo)
                at++;
            if (at == ps.Length)
            {
                string files = hasNeedFileInfo ? Cast(Pop(), "bool") : "false";
                string skip = hasSkip ? Cast(Pop(), "int32_t") : "0";
                if (hasEx)
                {
                    string ex = Cast(Pop(), "Dn2CppObject*");
                    Push(StackKind.Ref, "Dn2CppStackTrace*",
                        $"dn2cpp_stacktrace_of_exception({StackFrameArrayTypeInfo()}, {ex}, {skip}, {files})");
                }
                else
                {
                    Push(StackKind.Ref, "Dn2CppStackTrace*",
                        $"dn2cpp_stacktrace_new({StackFrameArrayTypeInfo()}, {skip}, {files})");
                }
                return;
            }
            // An unrecognized capturing shape (a future overload): keep it safe — pop
            // exactly what the signature declares and answer the current-stack capture
            // with no skip, the same degrade-not-dangle posture as the flag-off
            // zero-frame trace.
            for (int i = 0; i < ps.Length; i++)
                Pop();
            Push(StackKind.Ref, "Dn2CppStackTrace*",
                $"dn2cpp_stacktrace_new({StackFrameArrayTypeInfo()}, 0)");
            return;
        }
        // StackFrame(fileName, line) / (fileName, line, column): honest synthetic frames.
        if (ps.Length >= 2 && ps[0].IsString)
        {
            string col = ps.Length >= 3 ? Cast(Pop(), "int32_t") : "0";
            string line = Cast(Pop(), "int32_t");
            string file = Cast(Pop(), "Dn2CppString*");
            Push(StackKind.Ref, "Dn2CppStackFrame*", $"dn2cpp_stackframe_new({file}, {line}, {col})");
            return;
        }
        // StackFrame() / (bool) / (int) / (int, bool).
        string includeFiles = ps.Length > 0 && ps[^1] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean }
            ? Cast(Pop(), "bool") : "false";
        string skipFrames = ps.Length > 0 && ps[0] is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 }
            ? Cast(Pop(), "int32_t") : "0";
        Push(StackKind.Ref, "Dn2CppStackFrame*", $"dn2cpp_stackframe_capture({skipFrames}, {includeFiles})");
    }

    /// <summary>Register a struct for P/Invoke field-by-field marshalling, and note the
    /// element of every <c>[MarshalAs(ByValArray)]</c> field so the emitter can name that
    /// element's precise <c>ti_arr_</c> handle in the copy-back.
    ///
    /// <para>The note has to happen HERE, in the body-compile phase, and not at the
    /// emitter's <c>MarshalOutField</c>: the marshal helpers are written by
    /// <c>EmitPInvokeMarshalStructs</c>, which runs BEFORE <c>EmitTypeInfos</c>, so at that
    /// point <see cref="CppEmitter.ArrayTypeInfoDeclared"/> cannot answer and the site has
    /// no way to note a new element either. Without the note the copy-back allocates through
    /// the untyped allocator and the freshly allocated array — which real .NET makes a
    /// genuine <c>T[]</c> — reports <c>System.Object[]</c>, or worse, carries a REF-array
    /// tag over packed value storage.</para>
    ///
    /// <para>A canonical placeholder element cannot reach here:
    /// <see cref="CppTypes.IsByValArrayField"/> requires a native ABI type for the element,
    /// which a placeholder has none of, so the field is not a ByValArray field at all and
    /// the emitter names no handle for it.</para></summary>
    private void NotePInvokeMarshalStruct(ClassInfo sc)
    {
        if (_c.PInvokeMarshalStructs.ContainsKey(sc))
            return;
        _c.NoteNativeRecordLayout(sc);
        _c.NoteForceEmit(sc);
        foreach (var f in sc.Fields)
        {
            if (!f.IsStatic && !f.IsLiteral && CppTypes.IsRecordField(f.Type))
            {
                if (!f.Type.Class!.IsValueType)
                    _c.NoteInlineLayoutClass(f.Type.Class!);
                NotePInvokeMarshalStruct(f.Type.Class!);
            }
            if (!f.IsStatic && !f.IsLiteral && CppTypes.IsErasedDelegate(f.Type))
                _c.UsesRuntimeDelegatePointers = true;
            else if (!f.IsStatic && !f.IsLiteral && CppTypes.IsCallbackField(f.Type))
            {
                _c.NoteNativeDelegate(f.Type.Class!);
            }
            if (f.IsStatic || f.IsLiteral || !CppTypes.IsByValArrayField(f))
                continue;
            // A fixed array can be the only use of its element's full C++
            // definition. The native mirror embeds values, not element pointers.
            if (f.Type.Element is { Class: { IsEnum: false } element })
                _c.NoteForceEmit(element);
            // The enumerable form, not the plain one: a precise handle without the SZArray
            // map is worse than the shared handle (see PrimArrayTypeInfoExpr).
            if (CppEmitter.IsSignatureArray(f.Type))
                _c.NoteMdArrayUse();
            else
                _c.NoteArrayEnumerableElement(f.Type.Element!);
        }
    }
}
