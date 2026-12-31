using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private void NoteMarshalLayoutRoot(TypeDesc? type)
    {
        if (type?.Class is not { GenericArity: 0, Handle.IsNil: false, IntrinsicCppName: null } cls
            || !cls.IsValueType && !Compilation.HasRuntimeObjectBase(cls)) return;
        RequireCoordinator("an interop layout root");
        if (_c.MarshalLayoutRoots.Add(cls))
            _c.NoteReferencedType(cls);
    }

    // PtrToStructure(IntPtr, Type) creates a real instance (nonPublic:
    // true). Neither its object header nor managed field offsets describe
    // the bytes at the native address. Reuse the P/Invoke record converter.
    private void EmitFormattedClassRead(TypeDesc type, StackEntry ptr, StackEntry owner)
    {
        var cls = type.Class!;
        if (CppTypes.HasCallbackField(cls))
            throw new NotSupportedException($"Unsupported delegate field in Marshal.PtrToStructure({cls.FullName})");
        NotePInvokeMarshalStruct(cls);
        string native = CppTypes.MarshalStructName(cls);
        string address = Cast(ptr, "void*");
        string result = NewTemp("Dn2CppObject*");
        Emit($"{result} = nullptr;");
        Emit($"if ({address}) {{");
        Emit($"    {result} = dn2cpp_activator_create_instance_nonpublic({Cast(owner, "Dn2CppType*")}, 1);");
        Emit($"    {native} input; std::memcpy(&input, {address}, sizeof(input));");
        Emit($"    dn2cpp_marshalout_{cls.CppName}(&input, ({cls.CppStructName}*){result}, &input);");
        Emit("}");
        Push(StackKind.Ref, "Dn2CppObject*", result);
    }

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

    // Use the same thunks as P/Invoke, but transfer ownership on a successful
    // StructureToPtr and borrow every pointer on a PtrToStructure read.
    private void EmitStructureCopy(TypeDesc type, string operation, MethodSignature<TypeDesc> sig)
    {
        TaintIfCanonical(type, "marshalled layout");
        bool store = operation == "StructureToPtr", destroy = operation == "DestroyStructure";
        bool populate = !store && !destroy && sig.ParameterTypes.Length == 2;
        if (sig.Header.RawValue != 0x10 || sig.GenericParameterCount != 1
            || sig.ParameterTypes.Length != (store ? 3 : populate ? 2 : 1)
            || sig.ParameterTypes[store ? 1 : 0] is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.IntPtr }
            || store && (!Compilation.SameTypeArg(type, sig.ParameterTypes[0])
                || sig.ParameterTypes[2] is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean })
            || populate && !Compilation.SameTypeArg(type, sig.ParameterTypes[1])
            || (store || destroy || populate ? !sig.ReturnType.IsVoid : !Compilation.SameTypeArg(type, sig.ReturnType)))
            throw new NotSupportedException($"Unsupported Marshal.{operation} overload for {type}");

        EmitStructureCopyCore(type, operation, store, destroy, populate);
    }

    private void EmitStructureCopyCore(TypeDesc type, string operation, bool store, bool destroy, bool populate)
    {
        if (type.Class is { IsEnum: false, IntrinsicCppName: null } declared)
            declared.EnsureMembers();
        bool layoutClass = CppTypes.IsFormattedClassArgument(type);
        if (populate && !layoutClass || layoutClass && !(populate || store || destroy))
            throw UnsupportedLayout("populating an existing instance requires a formatted class");

        // A raw store of a reference would copy a managed pointer. Keep
        // object headers and boxed references out of the native payload.
        if (!layoutClass && (type.Class is not { IsValueType: true, IsEnum: false, IsByRefLike: false,
                GenericArity: 0, IntrinsicCppName: null } || CppTypes.IsBlittableStruct(type)))
        {
            if (type.ContainsGcReferences())
                throw UnsupportedLayout("managed references require a concrete non-generic layout");
            EmitRawStructureCopy(type, store, destroy);
            return;
        }

        var cls = type.Class!;
        if (!CppTypes.IsRecordField(type) || CppTypes.HasCallbackField(cls))
        {
            foreach (var f in cls.Fields)
            {
                if (f.IsStatic || f.IsLiteral) continue;
                if (CppTypes.IsByValArrayField(f)) continue;
                if (f.Type.Kind == TypeKind.SZArray)
                    throw UnsupportedLayout($"array field '{f.Name}' requires a positive SizeConst and blittable elements");
                if (!CppTypes.StructFieldDescriptorSupported(f))
                    throw UnsupportedLayout($"field '{f.Name}' uses unsupported MarshalAs({f.MarshalAs})");
                if (CppTypes.IsCallbackField(f.Type) || CppTypes.PInvokeStructFieldNativeType(f) is null)
                    throw UnsupportedLayout($"field '{f.Name}' has unsupported type '{f.Type}'");
            }
            throw UnsupportedLayout("unable to represent all fields");
        }

        RequireCoordinator("a marshalled structure copy");
        NotePInvokeMarshalStruct(cls);
        string native = CppTypes.MarshalStructName(cls);
        string managed = cls.CppStructName;
        var deleteOld = store ? Pop() : null;
        var target = populate ? Pop() : null;
        string address = Cast(Pop(), "void*");
        string? instance = null;
        if (layoutClass && !destroy)
        {
            instance = NewTemp(managed + "*");
            Emit($"{instance} = {Cast(target ?? Pop(), managed + "*")};");
            Emit($"if (!{instance}) dn2cpp_throw_argument_null_param(\"structure\");");
            Emit($"if (((Dn2CppObject*){instance})->type != &{cls.CppTypeInfoName}) "
                + "dn2cpp_throw_platform_not_supported(\"Derived native layouts are not supported.\");");
        }
        Emit(store || destroy || populate
            ? $"if (!({address})) dn2cpp_throw_argument_null_param(\"ptr\");"
            : $"if (!({address})) dn2cpp_throw_null_reference();");
        if (!store && !destroy)
        {
            string result = instance ?? NewTemp(managed);
            string destination = instance ?? "&" + result;
            if (!populate) Emit($"{result} = {{}};");
            Emit($"{{ {native} input; std::memcpy(&input, {address}, sizeof(input));");
            Emit($"dn2cpp_marshalout_{cls.CppName}(&input, {destination}, &input); }}");
            if (!populate) Push(StackKind.Struct, managed, result);
            return;
        }

        if (!store)
        {
            ReleaseOld();
            return;
        }

        Emit($"{{ {native} buffer{{}};");
        if (!layoutClass) Emit($"{managed} source = {Cast(Pop(), managed)};");
        Emit($"Dn2CppPInvokeFields<{native}> guard{{ &buffer, 1, dn2cpp_cleanup_{cls.CppName} }};");
        Emit($"dn2cpp_marshalin_{cls.CppName}({instance ?? "&source"}, &buffer);");
        // Conversion can throw after earlier fields have been allocated.
        // Keep ownership until all fields are ready to commit.
        if (CppTypes.NeedsNativeCleanup(cls))
        {
            Emit($"if ({deleteOld!.Expr})");
            ReleaseOld();
        }
        Emit($"std::memcpy({address}, &buffer, sizeof(buffer)); guard.count = 0; }}");

        NotSupportedException UnsupportedLayout(string reason) =>
            new($"Unsupported native field layout for Marshal.{operation}<{type}> ({reason})");

        void ReleaseOld()
        {
            // A blittable payload has no owned substructures. In particular
            // DestroyStructure must not dereference its address in that case.
            if (!CppTypes.NeedsNativeCleanup(cls)) return;
            Emit($"{{ {native} old; std::memcpy(&old, {address}, sizeof(old));");
            Emit($"dn2cpp_cleanup_{cls.CppName}(&old); }}");
        }
    }
}
