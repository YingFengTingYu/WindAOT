using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // Marshal accepts an arbitrary native byte address. Use an aligned local
    // for the copy even if managed and native layouts are identical. BOOL and
    // the default ANSI char use their marshalled width, not their IL width.
    private void EmitRawStructureCopy(TypeDesc type, bool store, bool destroy)
    {
        if (store) Pop(); // fDeleteOld has no work for a raw value.
        string address = Cast(Pop(), "void*");
        if (store || destroy)
            Emit($"if (!({address})) dn2cpp_throw_argument_null_param(\"ptr\");");
        else
            Emit($"if (!({address})) dn2cpp_throw_null_reference();");
        if (destroy)
        {
            if (!CppTypes.IsBlittableStruct(type) && Compilation.MarshalKnownSize(type) is null)
                throw new NotSupportedException($"Unsupported Marshal.DestroyStructure<{type}>");
            return;
        }

        bool boolean = type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean };
        bool ansi = type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char };
        string slot = CppTypes.Of(type);
        string storage = boolean ? "int32_t" : ansi ? "uint8_t" : CppTypes.StorageOf(type);
        string local = NewTemp(storage);
        if (store)
        {
            string value = Cast(Pop(), slot);
            string encoded = boolean ? $"(({value}) != 0 ? 1 : 0)"
                : ansi ? $"dn2cpp_pinvoke_char_to_ansi((char16_t)({value}))"
                : storage == slot ? value : $"({storage})({value})";
            Emit($"{local} = {encoded};");
            Emit($"std::memcpy({address}, &{local}, sizeof({local}));");
        }
        else
        {
            Emit($"std::memcpy(&{local}, {address}, sizeof({local}));");
            string value = boolean ? $"({local} != 0 ? 1 : 0)"
                : ansi ? $"dn2cpp_pinvoke_char_from_ansi({local})"
                : storage == slot ? local : $"({slot})({local})";
            Push(CppTypes.KindOf(type), slot, value);
        }
    }

    // StructureToPtr transfers ownership. A P/Invoke input buffer rooted only
    // by the call frame would be invalid once a caller copied the native bytes.
    private void EmitStructureCopy(TypeDesc type, string operation, MethodSignature<TypeDesc> sig)
    {
        TaintIfCanonical(type, "marshalled layout");
        bool store = operation == "StructureToPtr", destroy = operation == "DestroyStructure";
        if (sig.Header.RawValue != 0x10 || sig.GenericParameterCount != 1
            || sig.ParameterTypes.Length != (store ? 3 : 1)
            || sig.ParameterTypes[store ? 1 : 0] is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr }
            || store && (!Compilation.SameTypeArg(type, sig.ParameterTypes[0])
                || sig.ParameterTypes[2] is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean })
            || (store || destroy ? !sig.ReturnType.IsVoid : !Compilation.SameTypeArg(type, sig.ReturnType)))
            throw new NotSupportedException($"Unsupported Marshal.{operation} overload for {type}");

        // A raw store of a reference writes a managed object header address
        // into native memory. Reject unsupported reference-bearing layouts,
        // including closed generics and nested non-blittable structures.
        if (type.Class is { IsValueType: true, IsEnum: false } declared)
            declared.EnsureMembers();
        if (type.Class is not { IsValueType: true, IsEnum: false, IsByRefLike: false,
                GenericArity: 0, IntrinsicCppName: null } cls || CppTypes.IsBlittableStruct(type))
        {
            if (type.ContainsGcReferences())
                throw UnsupportedLayout("managed references require a concrete non-generic value type");
            EmitRawStructureCopy(type, store, destroy);
            return;
        }
        if (cls.IsExplicitLayout || cls.IsAutoLayout || cls.LayoutSize > 0)
            throw UnsupportedLayout("non-blittable fields require sequential layout without explicit size");
        if (!CppTypes.IsMarshalableNonBlittableStruct(type)
            || cls.Fields.Any(f => !f.IsStatic && (CppTypes.IsCallbackField(f.Type)
                || CppTypes.IsMarshalableNonBlittableStruct(f.Type))))
        {
            foreach (var f in cls.Fields)
            {
                if (f.IsStatic || f.IsLiteral) continue;
                if (CppTypes.IsByValArrayField(f)) continue;
                if (f.Type.Kind == TypeKind.SZArray)
                    throw UnsupportedLayout($"array field '{f.Name}' requires a positive SizeConst and blittable elements");
                if (!CppTypes.StructFieldDescriptorSupported(f))
                    throw UnsupportedLayout($"field '{f.Name}' uses unsupported MarshalAs({f.MarshalAs})");
                if (CppTypes.IsCallbackField(f.Type) || CppTypes.IsMarshalableNonBlittableStruct(f.Type)
                    || CppTypes.PInvokeStructFieldNativeType(f.Type) is null)
                    throw UnsupportedLayout($"field '{f.Name}' has unsupported type '{f.Type}'");
            }
            throw UnsupportedLayout("unable to represent all fields");
        }

        RequireCoordinator("a marshalled structure copy");
        NotePInvokeMarshalStruct(cls);
        string native = CppTypes.MarshalStructName(cls);
        string managed = cls.CppStructName;
        var deleteOld = store ? Pop() : null;
        string address = Cast(Pop(), "void*");
        if (!store && !destroy)
        {
            // Read through an aligned temporary, even for a packed field or
            // unaligned address. The unchanged snapshot keeps all strings owned
            // by the caller, so the native structure can be read repeatedly.
            string result = NewTemp(managed);
            Emit($"if (!({address})) dn2cpp_throw_null_reference();");
            Emit($"{{ {native} input; std::memcpy(&input, {address}, sizeof(input));");
            Emit($"dn2cpp_marshalout_{cls.CppName}(&input, &{result}, &input); }}");
            Push(StackKind.Struct, managed, result);
            return;
        }

        Emit($"if (!({address})) dn2cpp_throw_argument_null_param(\"ptr\");");
        var fields = cls.Fields.Where(f => !f.IsStatic && !f.IsLiteral).ToArray();
        var strings = fields.Where(f => f.Type.IsString && !CppTypes.IsInlineString(f)).ToArray();
        string? free = strings.Length > 0 && Comp.UseWindowsMarshalling
            ? DirectCallSym(Comp.ReachIntrinsicStaticMethod("System.Runtime.InteropServices.Marshal", "FreeCoTaskMem",
                m => m.Module.AssemblyName == "System.Private.CoreLib" && m.Signature.ReturnType.IsVoid
                    && m.Signature.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr }]))
            : null;
        if (destroy)
        {
            if (strings.Length > 0)
                ReleaseOld();
            return;
        }

        string value = Cast(Pop(), managed);
        Emit($"{{ {managed} source = {value}; {native} buffer{{}};");
        Emit("auto* src = &source; auto* dst = &buffer;");
        if (strings.Length > 0) Emit("try {");
        foreach (var f in fields)
        {
            if (f.Type.IsString && !CppTypes.IsInlineString(f))
            {
                var enc = CppTypes.StringMarshalEncoding(f.MarshalAs, cls.LayoutCharSetUnicode);
                Emit($"dst->{f.CppName} = (void*){Allocate(enc)}(src->{f.CppAccess});");
            }
            else
                Emit(CppEmitter.MarshalInField(f, cls.LayoutCharSetUnicode));
        }
        if (strings.Length > 0)
        {
            // Commit only after every conversion succeeds. Release completed
            // fields on an exception without touching the previous contents.
            Emit("} catch (...) {");
            Release("buffer");
            Emit("throw; }");
            Emit($"if ({deleteOld!.Expr})");
            ReleaseOld();
        }
        Emit($"std::memcpy({address}, &buffer, sizeof(buffer)); }}");

        NotSupportedException UnsupportedLayout(string reason) =>
            new($"Unsupported native field layout for Marshal.{operation}<{type}> ({reason})");

        void ReleaseOld()
        {
            Emit($"{{ {native} old; std::memcpy(&old, {address}, sizeof(old));");
            Release("old");
            Emit("}");
        }

        void Release(string local)
        {
            foreach (var f in strings)
            {
                string field = $"{local}.{f.CppName}";
                Emit(free is null ? $"dn2cpp_native_free({field});" : $"{free}((intptr_t){field});");
            }
        }

        string Allocate(CppTypes.PInvokeStrEnc enc)
        {
            if (!Comp.UseWindowsMarshalling)
                return enc switch
                {
                    CppTypes.PInvokeStrEnc.Unicode => "dn2cpp_marshal_string_to_utf16",
                    CppTypes.PInvokeStrEnc.Utf8 => "dn2cpp_marshal_string_to_utf8",
                    _ => "dn2cpp_marshal_string_to_ansi"
                };
            string method = enc switch
            {
                CppTypes.PInvokeStrEnc.Unicode => "StringToCoTaskMemUni",
                CppTypes.PInvokeStrEnc.Utf8 => "StringToCoTaskMemUTF8",
                _ => "StringToCoTaskMemAnsi"
            };
            return DirectCallSym(Comp.ReachIntrinsicStaticMethod("System.Runtime.InteropServices.Marshal", method,
                m => m.Module.AssemblyName == "System.Private.CoreLib"
                    && m.Signature.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr }
                    && m.Signature.ParameterTypes is [{ IsString: true }]));
        }
    }
}
