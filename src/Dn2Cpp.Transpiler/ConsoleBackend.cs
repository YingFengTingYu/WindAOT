using System.Text;

namespace Dn2Cpp;

/// <summary>Default backend: emits a native console <c>main</c> that runs the
/// assembly's managed entry point. Pure .NET — no target dependencies.</summary>
internal sealed class ConsoleBackend : IEmitBackend
{
    internal bool CustomNativeMain { get; init; }
    internal bool NativeLibrary { get; init; }
    internal bool Hosted => CustomNativeMain || NativeLibrary;

    public string RuntimeHeader => "dn2cpp.h";

    public ICallIntrinsics? CallIntrinsics => null;

    public bool ShouldSkipMethodBody(ClassInfo cls, MethodInfo m) => false;

    public void EmitEpilogue(CppEmitter emitter, StringBuilder sb, IReadOnlyList<MethodInfo> cctors)
    {
        if (NativeLibrary)
        {
            if (emitter.EntryPoint != null)
                throw new NotSupportedException("A native library cannot have a managed Main.");
            EmitHostInitialization(emitter, sb, cctors);
            return;
        }
        var ep = emitter.EntryPoint
            ?? throw new NotSupportedException("Input assembly has no managed entry point (must be an exe)");
        bool returnsInt = !ep.Signature.ReturnType.IsVoid;
        var reader = ep.Module.Reader;
        bool sta = !ep.Handle.IsNil && reader.GetMethodDefinition(ep.Handle).GetCustomAttributes().Any(h =>
            Compilation.AttributeTypeName(reader, reader.GetCustomAttribute(h)) == "System.STAThreadAttribute");

        // The managed args array excludes argv[0] and keeps the precise string[]
        // identity noted by CppEmitter.Emit before EmitTypeInfos.
        var ps = ep.Signature.ParameterTypes;
        bool takesArgs = ps.Length == 1
            && ps[0] is { Kind: TypeKind.SZArray, Element: { } el } && el.IsString;
        if (ps.Length != 0 && !takesArgs)
            throw new NotSupportedException(
                "Only a parameterless entry point or 'static Main(string[] args)' is supported");

        bool needsArgv = takesArgs || emitter.CommandLineSlot is not null;
        string callArgs = !takesArgs ? "" : emitter.CommandLineSlot is not null
            ? "dn2cpp_array_subarray_ref(commandLine, argc > 0 ? 1 : 0, argc > 1 ? argc - 1 : 0)"
            : $"dn2cpp_argv_to_string_array(argc, argv, &ti_arr_{Compilation.ArrayElemMangle(ps[0].Element!)})";

        if (CustomNativeMain)
        {
            EmitHostInitialization(emitter, sb, cctors);
            sb.AppendLine(emitter.TargetsApple
                ? "extern \"C\" DN2CPP_RT_EXPORT int __managed__Main(int argc, char** argv)"
                : "extern \"C\" DN2CPP_RT_EXPORT int __cdecl __managed__Main(int argc, wchar_t** argv)");
        }
        else
            EmitConsoleSignature(emitter, sb, sta, needsArgv);

        sb.AppendLine("{");
        if (emitter.TargetsAndroid && !needsArgv)
        {
            sb.AppendLine("#if defined(__ANDROID__) && defined(DN2CPP_ANDROID_JNI)");
            sb.AppendLine("    (void)argc; (void)argv;");
            sb.AppendLine("#endif");
        }
        sb.AppendLine("    Dn2CppTaskEntryScope __entryScope;");
        if (CustomNativeMain)
        {
            sb.AppendLine("    dn2cpp_initialize_host();");
            sb.AppendLine("    dn2cpp_native_callback_prologue();");
        }
        else
            emitter.EmitInitCalls(sb, Array.Empty<MethodInfo>());
        sb.AppendLine("    int32_t __rc;");
        sb.AppendLine("    try {");
        if (CustomNativeMain)
            emitter.EmitCommandLine(sb);
        // NativeAOT initializes COM before module constructors. A shared
        // library inherits its caller's apartment. Release our own reference
        // when leaving this scope, before main_exit skips native destructors.
        if (!emitter.TargetsApple)
        {
            if (!CustomNativeMain)
                sb.AppendLine("#if defined(_WIN32) && !defined(DN2CPP_SHARED) && !defined(_WIN32_WCE)");
            sb.AppendLine($"        Dn2CppWindowsApartment __apartment({(sta ? "true" : "false")});");
            if (!CustomNativeMain) sb.AppendLine("#endif");
        }
        if (!CustomNativeMain)
            EmitStartup(emitter, sb, cctors);
        // The entry point runs with no IL caller, so main triggers its type's initializer;
        // inside the handler, a throwing one is unhandled as in .NET.
        if (emitter.EntryInitializer is { } entryInitializer)
            sb.AppendLine($"        {entryInitializer}();");
        sb.AppendLine(returnsInt
            ? $"        __rc = {ep.CppName}({callArgs});"
            : $"        {ep.CppName}({callArgs});\n        __rc = dn2cpp_environment_exit_code().load(std::memory_order_relaxed);");
        if (CustomNativeMain)
        {
            // StartupCodeMain returns the latched exit code to native code.
            // The native host owns process termination and its CRT shutdown.
            EmitForegroundWait(sb, returnsInt, "        ");
            if (emitter.HasProcessExit)
                sb.AppendLine("        __rc = dn2cpp_notify_process_exit(__rc);");
            sb.AppendLine("        dn2cpp_thread_finish_waits();");
            if (emitter.TargetsApple)
                sb.AppendLine("        dn2cpp_apple_shutdown_process();");
            sb.AppendLine("        return __rc;");
            EmitHostFailure(sb);
            sb.AppendLine("}");
            return;
        }
        sb.AppendLine("#ifndef DN2CPP_SHARED");
        sb.AppendLine("#ifdef DN2CPP_WINDOWS_HOST");
        sb.AppendLine("        if (dn2cpp_windows_foreground_wait_enabled()) {");
        EmitForegroundWait(sb, returnsInt, "            ");
        sb.AppendLine("        }");
        if (emitter.HasProcessExit) sb.AppendLine("        else");
        sb.AppendLine("#endif");
        if (emitter.HasProcessExit)
        {
            // Hosts that waited already marked the entry thread as background.
            sb.AppendLine("        {");
            sb.AppendLine("            dn2cpp_thread_set_background(dn2cpp_thread_current(), 1);");
            sb.AppendLine("        }");
            sb.AppendLine("        __rc = dn2cpp_notify_process_exit(__rc);");
        }
        sb.AppendLine("#endif");
        sb.AppendLine("    } catch (Dn2CppException& __ex) {");
        sb.AppendLine("        dn2cpp_report_unhandled_exception(__ex.obj);");
        sb.AppendLine("        dn2cpp_main_abort();");
        sb.AppendLine("        return 1;");
        sb.AppendLine("    }");
        sb.AppendLine("    dn2cpp_main_exit(__rc);");
        sb.AppendLine("    return __rc;");
        sb.AppendLine("}");
    }

    private static void EmitForegroundWait(StringBuilder sb, bool returnsInt, string indent)
    {
        // A void Main leaves Environment.ExitCode intact. Foreground threads
        // can still change that code before ProcessExit observes it.
        if (returnsInt)
            sb.Append(indent).AppendLine("dn2cpp_environment_exit_code().store(__rc, std::memory_order_relaxed);");
        sb.Append(indent).AppendLine("dn2cpp_thread_wait_for_foreground();");
        sb.Append(indent).AppendLine("__rc = dn2cpp_environment_exit_code().load(std::memory_order_relaxed);");
    }

    internal static void EmitHostFailure(StringBuilder sb, string indent = "    ", bool allowNativePropagation = false)
    {
        sb.Append(indent).AppendLine("} catch (Dn2CppException& ex) {");
        sb.Append(indent).AppendLine("    dn2cpp_report_unhandled_exception(ex.obj);");
        sb.Append(indent).AppendLine("    dn2cpp_fail(\"Unhandled managed exception at a native entry point\");");
        // ObjectiveCMarshal can intentionally translate a managed failure
        // into a native exception for the caller of an exported method.
        if (!allowNativePropagation)
        {
            sb.Append(indent).AppendLine("} catch (...) {");
            sb.Append(indent).AppendLine("    dn2cpp_fail(\"Unhandled native exception at a managed entry point\");");
        }
        sb.Append(indent).AppendLine("}");
    }

    private void EmitStartup(CppEmitter emitter, StringBuilder sb, IReadOnlyList<MethodInfo> cctors)
    {
        // NativeAOT runs the CoreLib startup hook provider before application
        // module initializers. CustomMain initializes on the first transition.
        if (emitter.ProcessStartupHooks is { } provider)
        {
            const string variable = "DOTNET_STARTUP_HOOKS";
            if (!CustomNativeMain) sb.AppendLine("#ifndef DN2CPP_SHARED");
            sb.AppendLine($"        {provider.Emittable.CppName}(dn2cpp_env_get_variable(dn2cpp_string_from_utf8(\"{variable}\", {variable.Length})));");
            if (!CustomNativeMain) sb.AppendLine("#endif");
        }
        emitter.EmitModuleInitializerCalls(sb, cctors, propagateFailure: true);
    }

    private void EmitHostInitialization(CppEmitter emitter, StringBuilder sb, IReadOnlyList<MethodInfo> cctors)
    {
        // NativeAOT --splitinit runs module initializers on the first transition,
        // even when the native host calls an exported method before managed Main.
        sb.AppendLine("static void dn2cpp_initialize_image()");
        sb.AppendLine("{");
        sb.AppendLine("#ifdef DN2CPP_SHARED");
        sb.AppendLine("    dn2cpp_pin_native_library();");
        sb.AppendLine("#endif");
        if (CustomNativeMain && emitter.TargetsApple)
            sb.AppendLine("    dn2cpp_apple_configure_process();");
        sb.AppendLine("    Dn2CppTaskEntryScope scope;");
        sb.AppendLine("    dn2cpp_set_native_callback_gc_registration(1);");
        if (CustomNativeMain)
            sb.AppendLine("    dn2cpp_thread_enable_foreground_wait();");
        emitter.EmitInitCalls(sb, Array.Empty<MethodInfo>());
        EmitStartup(emitter, sb, cctors);
        sb.AppendLine("}");
        sb.AppendLine("""
            static void dn2cpp_initialize_host()
            {
                // A module initializer can call back into the same image.
                DN2CPP_LOCAL_THREAD_VALUE(bool, starting);
                if (starting) return;
                auto initialize = [&]() {
                    starting = true;
                    try {
                        dn2cpp_initialize_image();
            """);
        // Handle failure before releasing the initialization guard, so a
        // second native caller cannot retry a partially initialized image.
        EmitHostFailure(sb, "        ");
        sb.AppendLine("        starting = false;");
        sb.AppendLine("        return true;");
        sb.AppendLine("    };");
        sb.AppendLine("    DN2CPP_LOCAL_STATIC(const bool, ready, initialize());");
        sb.AppendLine("    (void)ready;");
        sb.AppendLine("}");
    }

    private static void EmitConsoleSignature(CppEmitter emitter, StringBuilder sb, bool sta, bool needsArgv)
    {
        // Every exit goes through dn2cpp_main_exit rather than a plain `return`: in an
        // executable that terminates the process without running static destructors,
        // which the never-stopping finalizer thread and pool workers would otherwise
        // lock after destruction. An unhandled exception leaves through
        // dn2cpp_main_abort, because real .NET dies of SIGABRT there rather than
        // exit(1). Both return only in a shared library, whose host owns the process;
        // the `return`s below are that path and are unreachable in an executable.
        // DN2CPP_RT_EXPORT: a DN2CPP_SHARED host dlsym's "main", and the library
        // compiles with -fvisibility=hidden, which would otherwise hide the symbol.
        // Windows narrow argv uses the active code page, not UTF-8. Shared
        // library hosts retain the exported main(argc, UTF-8 argv) ABI.
        sb.AppendLine("#if defined(DN2CPP_WINDOWS_HOST)");
        sb.AppendLine($"extern \"C\" bool windaot_windows_sta() {{ return {(sta ? "true" : "false")}; }}");
        sb.AppendLine("extern \"C\" int windaot_windows_main(int argc, wchar_t** argv)");
        sb.AppendLine("#elif defined(_WIN32) && !defined(DN2CPP_SHARED)");
        sb.AppendLine(needsArgv
            ? "DN2CPP_RT_EXPORT int wmain(int argc, wchar_t** argv)"
            : "DN2CPP_RT_EXPORT int wmain()");
        if (emitter.TargetsAndroid)
        {
            sb.AppendLine("#elif defined(__ANDROID__) && defined(DN2CPP_ANDROID_JNI)");
            // A JNI host needs the same ABI with and without managed arguments.
            sb.AppendLine("extern \"C\" DN2CPP_RT_EXPORT int windaot_main(int argc, char** argv)");
        }
        sb.AppendLine("#else");
        sb.AppendLine(needsArgv
            ? "DN2CPP_RT_EXPORT int main(int argc, char** argv)"
            : "DN2CPP_RT_EXPORT int main()");
        sb.AppendLine("#endif");
    }
}
