using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // A byref LPArray permits the callee to reallocate or replace the
    // buffer. The managed input length controls the copy in. The metadata
    // and the post-call value of any count parameter control the copy out.
    private string MarshalByRefArray(MethodInfo callee, PInvokeInfo pinv, StackEntry[] values, int index,
        TypeDesc element, bool input, bool output, string buffer, Action<string> writeBack)
    {
        string where = $"P/Invoke {callee.DeclaringClass.FullName}.{callee.Name} parameter {index}";
        if (pinv.ParamArraySubTypes?.TryGetValue(index, out var subtype) == true
            && !CppTypes.MatchesBlittableDescriptor(element, subtype))
            throw new NotSupportedException($"{where} cannot use ArraySubType {subtype} with {element}.");

        string slot = NewTemp("Dn2CppObject**");
        Emit($"{slot} = dn2cpp_null_check((Dn2CppObject**)({SlotAddressForAccess(values[index], "Dn2CppObject*")}));");
        string array = CppTypes.ArrayCppType(element);
        string width = $"sizeof({SizeofStorageType(element)})";
        if (input)
        {
            string source = NewTemp(array);
            Emit($"{source} = ({array})dn2cpp_byref_load_ref({slot});");
            Emit($"if ({source}) {{");
            Emit($"if ((size_t){source}->length > INT32_MAX / {width}) dn2cpp_overflow();");
            Emit($"{buffer}.allocate((size_t){source}->length * {width});");
            Emit($"std::memcpy({buffer}.data, {source}->data, (size_t){source}->length * {width});");
            Emit("}");
        }
        if (output)
        {
            _c.NoteConstructedArrayElement(element);
            _c.AddConservativeArraySearchType(element);
            string ti = PreciseArrayTypeInfoExpr(element);
            string result = NewTemp(array);
            string count = NewTemp("int32_t");
            writeBack($"{result} = nullptr;");
            writeBack($"if ({buffer}.data) {{");
            var (parameter, constant) = pinv.ParamArraySizes?.TryGetValue(index, out var size) == true
                ? size : ((int?)null, 1);
            if (parameter is { } position)
            {
                var types = callee.Signature.ParameterTypes;
                if ((uint)position >= (uint)types.Length)
                    throw new NotSupportedException($"{where} has out-of-range SizeParamIndex {position}.");
                var type = types[position];
                bool byRef = type.Kind == TypeKind.ByRef;
                if (byRef) type = type.Element!;
                if (type.Kind != TypeKind.Primitive || type.Primitive is PrimitiveTypeCode.Single or PrimitiveTypeCode.Double
                    || CppTypes.NativeAbiType(type) is not { } storage)
                    throw new NotSupportedException($"{where} requires an integer at SizeParamIndex {position}, got {type}.");
                string length = NewTemp(storage);
                var value = values[position];
                if (byRef)
                    writeBack($"std::memcpy(&{length}, dn2cpp_null_check((const void*)({SlotAddressForAccess(value, storage)})), sizeof({length}));");
                else
                    writeBack($"{length} = {Cast(value, storage)};");
                writeBack($"{count} = dn2cpp_create_checked<int32_t>({length});");
                if (constant != 0)
                    writeBack($"{count} = dn2cpp_create_checked<int32_t>((int64_t){count} + {constant});");
            }
            else
                writeBack($"{count} = {constant};");
            writeBack($"if ({count} < 0 || (size_t){count} > INT32_MAX / {width}) dn2cpp_overflow();");
            string allocate = RepOf(element) == ArrRep.I4
                ? $"dn2cpp_newarr_i4_t({count}, {ti})"
                : $"dn2cpp_newarr_n_atomic_t({count}, (int32_t){width}, {ti})";
            writeBack($"{result} = {allocate};");
            writeBack($"std::memcpy({result}->data, {buffer}.data, (size_t){count} * {width});");
            writeBack("}");
            writeBack($"dn2cpp_store_release({slot}, (Dn2CppObject*){result});");
            writeBack($"dn2cpp_gc_write_barrier_if_heap({slot});");
        }
        return $"&{buffer}.data";
    }
}
