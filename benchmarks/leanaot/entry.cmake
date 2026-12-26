# Extend the pinned aot-tester in the build directory. Keep the upstream checkout intact.
function(wind_bench_entry)
    file(READ "${CMAKE_CURRENT_SOURCE_DIR}/main.cpp" host)
    if(BENCH_RACE)
        # The unqualified String.GetHashCode intrinsic expects an object. Bind the
        # static span overload before CoreLib resolves it and use the VM's own hash.
        string(REPLACE "auto init_result = vm::Runtime::initialize();" [=[
    vm::Intrinsics::register_intrinsic("System.String::GetHashCode(System.ReadOnlySpan`1<System.Char>)", nullptr,
        [](metadata::RtManagedMethodPointer, const metadata::RtMethodInfo*, const interp::RtStackObject* args,
           interp::RtStackObject* ret) noexcept -> RtResultVoid {
            auto* text = vm::String::create_string_from_utf16chars(static_cast<const Utf16Char*>(args[0].ptr), args[1].i32);
            if (!text) RET_ERR(RtErr::OutOfMemory);
            ret->i32 = vm::String::get_hash_code(text);
            RET_VOID_OK();
        });
    auto init_result = vm::Runtime::initialize();
]=] host "${host}")
        string(REPLACE "// Load assembly" [=[
#if !defined(LEANCLR_EXECUTION_FULL)
    // MINIMAL drops OVERLAPPED.Offset in FileStream reads. Match .NET 10.0.16 exactly.
    const auto read_file = [](metadata::RtManagedMethodPointer, const metadata::RtMethodInfo*, const interp::RtStackObject* args,
                              interp::RtStackObject* ret) noexcept -> RtResultVoid {
        SetLastError(ERROR_SUCCESS);
        ret->i32 = ::ReadFile(static_cast<HANDLE>(args[0].ptr), args[1].ptr, args[2].u32, static_cast<DWORD*>(args[3].ptr),
                            static_cast<OVERLAPPED*>(args[4].ptr));
        vm::Marshal::set_last_win32_error(static_cast<int32_t>(GetLastError()));
        RET_VOID_OK();
    };
    vm::PInvokes::register_pinvoke("[System.Private.CoreLib]Interop/Kernel32::<ReadFile>g____PInvoke|199_0(System.IntPtr,System.Byte*,System.Int32,System.IntPtr,System.Threading.NativeOverlapped*)", nullptr, read_file);
    vm::PInvokes::register_pinvoke("[System.Private.CoreLib]Interop/Kernel32::<ReadFile>g____PInvoke|200_0(System.IntPtr,System.Byte*,System.Int32,System.Int32*,System.Threading.NativeOverlapped*)", nullptr, read_file);
#endif
    vm::PInvokes::register_pinvoke("[System.Private.CoreLib]Interop/Ucrtbase::malloc", nullptr,
        [](metadata::RtManagedMethodPointer, const metadata::RtMethodInfo*, const interp::RtStackObject* args,
           interp::RtStackObject* ret) noexcept -> RtResultVoid {
            ret->ptr = std::malloc(args[0].size);
            RET_VOID_OK();
        });
    vm::PInvokes::register_pinvoke("[System.Private.CoreLib]Interop/Ucrtbase::free", nullptr,
        [](metadata::RtManagedMethodPointer, const metadata::RtMethodInfo*, const interp::RtStackObject* args,
           interp::RtStackObject*) noexcept -> RtResultVoid {
            std::free(args[0].ptr);
            RET_VOID_OK();
        });
    vm::PInvokes::register_pinvoke("@kernel32!GetModuleFileNameW#3", nullptr,
        [](metadata::RtManagedMethodPointer, const metadata::RtMethodInfo*, const interp::RtStackObject* args,
           interp::RtStackObject* ret) noexcept -> RtResultVoid {
            SetLastError(ERROR_SUCCESS);
            auto n = GetModuleFileNameW(static_cast<HMODULE>(args[0].ptr), static_cast<wchar_t*>(args[1].ptr), args[2].u32);
            vm::Marshal::set_last_win32_error(static_cast<int32_t>(GetLastError()));
            interp::EvalStackOp::set_return(ret, static_cast<uint32_t>(n));
            RET_VOID_OK();
        });
    vm::PInvokes::register_pinvoke("@qcall!RuntimeTypeHandle_AllocateTypeAssociatedMemory#2", nullptr,
        [](metadata::RtManagedMethodPointer, const metadata::RtMethodInfo*, const interp::RtStackObject* args,
           interp::RtStackObject* ret) noexcept -> RtResultVoid {
            static_assert(sizeof(void*) == 8, "QCallTypeHandle takes two slots on x64");
            DECLARING_AND_UNWRAP_OR_RET_ERR_ON_FAIL(const metadata::RtTypeSig*, sig,
                vm::Reflection::get_type_sig_from_qcall_type_handle(args[0].ptr, args[1].ptr));
            DECLARING_AND_UNWRAP_OR_RET_ERR_ON_FAIL(metadata::RtClass*, klass, vm::Class::get_class_from_typesig(sig));
            ret->ptr = klass->image->get_mem_pool().malloc_zeroed(args[2].u32);
            if (!ret->ptr) RET_ERR(RtErr::OutOfMemory);
            RET_VOID_OK();
        });
]=] host "${host}")
    endif()
    string(REPLACE "get_param_count_include_this(entry_method) != 0"
                   "get_param_count_include_this(entry_method) != 1" host "${host}")
    string(REPLACE "Entry method must have no parameters"
                   "Expected int Main(string[])" host "${host}")
    string(REPLACE "auto invoke_result = vm::Runtime::invoke_array_arguments_with_run_cctor(entry_method, nullptr, nullptr);" [=[
    using E = metadata::RtElementType;
    auto* param = entry_method->parameters[0];
    if (param->is_by_ref() || param->ele_type != E::SZArray || param->data.element_type->ele_type != E::String ||
        entry_method->return_type->is_by_ref() || entry_method->return_type->ele_type != E::I4)
        return report_error("Expected int Main(string[])");
    auto* original = vm::Environment::get_command_line_args();
    const int count = static_cast<int>(dll_args.size());
    if (!original || original->length != count + 1)
        return report_error("Bad command line");
    auto args = LEANCLR_NEW_SZARRAY_FROM_ELE_KLASS_INTERNAL(vm::Class::get_corlib_types().cls_string, count, "Main");
    if (args.is_err())
        return report_error("Cannot allocate arguments", args.unwrap_err());
    for (int i = 0; i < count; ++i)
        vm::Array::set_array_data_at(args.unwrap(), i, vm::Array::get_array_data_at<vm::RtString*>(original, i + 1));
    interp::RtStackObject input{}, output{};
    input.ptr = args.unwrap();
    auto invoke_result = vm::Runtime::invoke_stackobject_arguments_with_run_cctor(entry_method, &input, &output);
#if LEANCLR_PGO_PROFILE
    std::vector<profile::ProfileEntry> calls(profile::Profile::get_period_entries(nullptr, 0));
    profile::Profile::get_period_entries(calls.data(), calls.size());
    for (const auto& call : calls)
    {
        const auto* m = call.method;
        using Backend = metadata::RtInvokerType;
        const auto type = m->invoker_type;
        const char* backend = type == Backend::Aot || type == Backend::AotVirtualAdjustThunk ? "AOT" :
                              type == Backend::Interpreter || type == Backend::InterpreterVirtualAdjustThunk ? "IL" : "OTHER";
        const char* module = m->parent->image ? m->parent->image->get_name_no_ext() : "?";
        std::cerr << backend << '\t' << call.calls << '\t' << module
                  << '\t' << m->token << '\t' << m->parent->name << "::" << m->name << '\n';
    }
#endif
]=] host "${host}")
    string(REPLACE "return 0;\n}" "return output.i32;\n}" host "${host}")
    string(REPLACE "std::cout << \"ok!\" << std::endl;" "" host "${host}")
    set(entry "${CMAKE_CURRENT_BINARY_DIR}/entry.cpp")
    file(CONFIGURE OUTPUT "${entry}" CONTENT
        "#include \"vm/environment.h\"\n#include \"vm/rt_array.h\"\n#include \"vm/reflection.h\"\n#include \"vm/marshal.h\"\n#include \"vm/intrinsics.h\"\n#include \"vm/rt_string.h\"\n#include \"profile/profile.h\"\n@host@" @ONLY)
    set_property(TARGET aot-tester PROPERTY SOURCES "${entry};pinvoke_impl.cpp;${CPP_SOURCES}")
endfunction()
cmake_language(DEFER CALL wind_bench_entry)
