namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // Stubs in both directions use the same ABI and descriptor. The native
    // owner of callback inputs retains its buffers, including stack arrays.
    private sealed class CallbackArguments
    {
        internal readonly List<string> NativeTypes = new();
        internal readonly List<string> Arguments = new();
        private readonly List<string> _before = new();
        private readonly List<string> _after = new();

        internal CallbackArguments(MethodInfo invoke, CppTypes.DelegateInput[]? inputs, bool reverse,
            Func<TypeDesc, bool, string> nativeOf)
        {
            var types = invoke.Signature.ParameterTypes;
            if (reverse) Arguments.Add("dg");
            for (int i = 0; i < types.Length; ++i)
            {
                var arg = inputs?[i] ?? default;
                var type = types[i];
                switch (arg.Kind)
                {
                    case CppTypes.DelegateInputKind.Direct:
                        string native = nativeOf(type, false);
                        NativeTypes.Add(native);
                        Arguments.Add($"({(reverse ? CppTypes.Of(type) : native)})a{i}");
                        break;
                    case CppTypes.DelegateInputKind.String:
                        NativeTypes.Add("void*");
                        string convert = arg.Encoding switch
                        {
                            CppTypes.PInvokeStrEnc.Unicode => "dn2cpp_pinvoke_str_to_utf16",
                            CppTypes.PInvokeStrEnc.Utf8 => "dn2cpp_pinvoke_str_to_utf8",
                            _ => "dn2cpp_pinvoke_str_to_ansi"
                        };
                        Arguments.Add(reverse ? $"dn2cpp_decode_marshaled_string(a{i}, {(int)arg.Encoding})"
                            : $"(void*){convert}(a{i})");
                        break;
                    case CppTypes.DelegateInputKind.ByRefString:
                        NativeTypes.Add("void**");
                        StringReference(i, arg, reverse);
                        break;
                    case CppTypes.DelegateInputKind.Array:
                        NativeTypes.Add("void*");
                        if (reverse) ArrayArgument(i, arg, invoke);
                        else Arguments.Add($"(a{i} ? (void*)a{i}->data : nullptr)");
                        break;
                    default:
                        throw new InvalidOperationException($"Unknown callback input {arg.Kind}.");
                }
            }
        }

        private void StringReference(int i, CppTypes.DelegateInput arg, bool reverse)
        {
            int enc = (int)arg.Encoding;
            _before.Add($"dn2cpp_null_check(a{i});");
            if (reverse)
            {
                string initial = arg.In ? $"dn2cpp_decode_marshaled_string(*a{i}, {enc})" : "nullptr";
                _before.Add($"Dn2CppString* text{i} = {initial};");
                Arguments.Add($"&text{i}");
                if (arg.Out)
                {
                    // Move the new interop allocation to the native caller.
                    // An out-only slot may hold uninitialized native storage.
                    _after.Add($"Dn2CppPInvokeBuffer output{i};");
                    _after.Add($"output{i}.from_string(text{i}, {enc});");
                    _after.Add($"*a{i} = output{i}.data; output{i}.data = nullptr;");
                }
            }
            else
            {
                _before.Add($"Dn2CppPInvokeBuffer buffer{i};");
                if (arg.In)
                    _before.Add($"buffer{i}.from_string((Dn2CppString*)dn2cpp_byref_load_ref(a{i}), {enc});");
                Arguments.Add($"&buffer{i}.data");
                if (arg.Out)
                    _after.Add($"dn2cpp_store_release(a{i}, buffer{i}.to_string({enc})); dn2cpp_gc_write_barrier_if_heap(a{i});");
            }
        }

        private void ArrayArgument(int i, CppTypes.DelegateInput arg, MethodInfo invoke)
        {
            var types = invoke.Signature.ParameterTypes;
            var element = types[i].Element!;
            string width = $"sizeof({CppTypes.StorageOf(element)})";
            string ti = MethodCompiler.PreciseArrayTypeInfoExprOf(element);
            string count = $"count{i}";
            string length = arg.Size.Constant.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (arg.Size.Index is { } index)
            {
                string size = types[index].Kind == TypeKind.ByRef ? $"*dn2cpp_null_check(a{index})" : $"a{index}";
                length = $"dn2cpp_create_checked<int32_t>((int64_t)dn2cpp_create_checked<int32_t>({size}) + {length})";
            }
            _before.Add($"{CppTypes.ArrayCppType(element)} values{i} = nullptr;");
            _before.Add($"int32_t {count} = 0;");
            _before.Add($"if (a{i}) {{");
            _before.Add($"    {count} = {length};");
            _before.Add($"    if ({count} < 0 || (size_t){count} > INT32_MAX / {width}) dn2cpp_overflow();");
            string alloc = CppTypes.ArrayRepOf(element) == ArrRep.I4
                ? $"dn2cpp_newarr_i4_t({count}, {ti})"
                : $"dn2cpp_newarr_n_atomic_t({count}, (int32_t){width}, {ti})";
            _before.Add($"    values{i} = {alloc};");
            if (arg.In)
                _before.Add($"    std::memcpy(values{i}->data, a{i}, (size_t){count} * {width});");
            _before.Add("}");
            Arguments.Add($"values{i}");
            if (arg.Out)
                _after.Add($"if (a{i}) std::memcpy(a{i}, values{i}->data, (size_t){count} * {width});");
        }

        internal IEnumerable<string> Body(string call, string resultType, bool normalizeBool = false)
        {
            foreach (string line in _before) yield return line;
            bool returns = resultType != "void";
            yield return returns ? $"auto result = {call};" : call + ";";
            foreach (string line in _after) yield return line;
            if (returns) yield return normalizeBool ? "return result != 0 ? 1 : 0;" : $"return ({resultType})result;";
        }
    }
}
