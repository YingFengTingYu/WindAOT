namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal bool UsesAsAny { get; set; }
    internal HashSet<ClassInfo> AsAnyCandidates { get; } = new();
}

internal sealed partial class MethodCompiler
{
    // NativeAOT's InteropHelpers.AsAny* select the struct marshalling stubs
    // by runtime type. A typed P/Invoke already requests those stubs. Also
    // retain layouts named by SizeOf<T>, independent of method traversal order.
    private void NoteAsAnyCandidate(ClassInfo cls)
    {
        RequireCoordinator("a marshalled layout query");
        if (_c.AsAnyCandidates.Add(cls) && _c.UsesAsAny)
            NoteAsAnyLayout(cls);
    }

    private void NoteAsAnyUse()
    {
        RequireCoordinator("an AsAny parameter");
        if (_c.UsesAsAny) return;
        _c.UsesAsAny = true;
        foreach (var cls in _c.AsAnyCandidates.ToArray())
            NoteAsAnyLayout(cls);
    }

    private void NoteAsAnyLayout(ClassInfo cls)
    {
        if (CppTypes.IsRecordField(TypeDesc.MakeClass(cls)) && !CppTypes.HasCallbackField(cls))
            NotePInvokeMarshalStruct(cls);
    }
}

internal sealed partial class CppEmitter
{
    private void EmitAsAny(CppOutput output)
    {
        output.Header.AppendLine("""
            struct Dn2CppAsAny
            {
                Dn2CppObject* managed = nullptr;
                Dn2CppPInvokeBuffer native;
                void prepare(Dn2CppObject* source, bool copy_in);
                void copy_back();
                ~Dn2CppAsAny();
            };
            """);
        var sb = output.BeginDataBlock();
        var records = _c.PInvokeMarshalStructs.Keys
            .Where(c => c.GenericArity == 0 && !CppTypes.HasCallbackField(c))
            .OrderBy(c => c.CppName, StringComparer.Ordinal).ToList();
        // A class helper expects the object. A value helper expects the
        // contents of the original box so [Out] updates that precise box.
        static string Value(ClassInfo c) =>
            $"({c.CppStructName}*)(managed{(c.IsValueType ? " + 1" : "")})";

        sb.AppendLine("""
            void Dn2CppAsAny::prepare(Dn2CppObject* source, bool copy_in)
            {
                managed = source;
                if (!managed) return;
                if (dn2cpp_type_is_array(managed->type) || managed->type == &dn2cpp_string_type
                    || managed->type == &dn2cpp_stringbuilder_type)
                    dn2cpp_throw_platform_not_supported("AsAny does not support arrays, strings or StringBuilder.");
            """);
        foreach (var c in records)
        {
            string tn = CppTypes.MarshalStructName(c);
            sb.AppendLine($"    if (managed->type == &{c.CppTypeInfoName}) {{");
            sb.AppendLine($"        native.allocate(sizeof({tn}));");
            sb.AppendLine($"        std::memset(native.data, 0, sizeof({tn}));");
            sb.AppendLine($"        if (copy_in) dn2cpp_marshalin_{c.CppName}({Value(c)}, ({tn}*)native.data);");
            sb.AppendLine("        return; }");
        }
        sb.AppendLine("""
                // Raw copies must pass the same representation check in both
                // directions, including for [Out] with no managed input.
                int32_t size = dn2cpp_marshal_require_size(managed->type);
                native.allocate((size_t)size);
                dn2cpp_marshal_structure_to_ptr(managed, native.data);
                if (!copy_in) std::memset(native.data, 0, (size_t)size);
            }
            void Dn2CppAsAny::copy_back()
            {
                if (!managed) return;
            """);
        foreach (var c in records)
        {
            string address = $"({CppTypes.MarshalStructName(c)}*)native.data";
            sb.AppendLine($"    if (managed->type == &{c.CppTypeInfoName}) {{");
            sb.AppendLine($"        dn2cpp_marshalout_{c.CppName}({address}, {Value(c)}, {address});");
            sb.AppendLine("        return; }");
        }
        sb.AppendLine("""
                std::memcpy(managed + 1, native.data, (size_t)managed->type->instanceSize);
            }
            Dn2CppAsAny::~Dn2CppAsAny()
            {
                if (!native.data) return;
            """);
        foreach (var c in records)
            sb.AppendLine($"    if (managed->type == &{c.CppTypeInfoName}) "
                + $"dn2cpp_cleanup_{c.CppName}(({CppTypes.MarshalStructName(c)}*)native.data);");
        sb.AppendLine("}");
    }
}
