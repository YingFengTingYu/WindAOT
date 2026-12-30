using System.Text;

namespace Dn2Cpp;

/// <summary>A process-lifetime Android .so. The caller owns the Java VM, threads
/// and application lifecycle. A managed Main is never synthesized or invoked.</summary>
internal sealed class AndroidLibraryBackend : IEmitBackend
{
    public string RuntimeHeader => "dn2cpp.h";
    public ICallIntrinsics? CallIntrinsics => null;
    public bool ShouldSkipMethodBody(ClassInfo cls, MethodInfo m) => false;

    private readonly List<string> _exports = [];
    private int _index;

    internal void ValidateExports(IReadOnlyList<MethodInfo> exports)
    {
        _exports.Clear();
        if (exports.Count == 0)
            throw new NotSupportedException("An Android library requires a named [UnmanagedCallersOnly(EntryPoint = ...)] method.");
        foreach (var m in exports)
        {
            string name = m.UnmanagedEntryPoint!;
            if (!CppEmitter.IsBareCIdentifier(name) || name == "windaot_runtime_init")
                throw new NotSupportedException($"Invalid or reserved Android export name '{name}'.");
            if (m.Signature.GenericParameterCount != 0 || m.DeclaringClass.GenericArity != 0)
                throw new NotSupportedException($"Android export '{name}' must be a non-generic method on a non-generic type.");
            if (!CanExport(m.Signature.ReturnType, isReturn: true) ||
                m.Signature.ParameterTypes.Any(p => !CanExport(p, isReturn: false)))
                throw new NotSupportedException($"Android export '{name}' requires a blittable unmanaged signature.");
            _exports.Add(name);
        }
        static bool CanExport(TypeDesc type, bool isReturn) =>
            CppTypes.NativeAbiType(type, isReturn) != null || CppTypes.IsBlittableStruct(type);
    }

    internal void WriteExportMap(string directory)
    {
        // Localize runtime and archive symbols, including GC internals. A host
        // must never satisfy another image's runtime references by accident.
        var map = new StringBuilder("{\n  global:\n    windaot_runtime_init;\n");
        foreach (string name in _exports)
            map.Append("    ").Append(name).Append(";\n");
        map.Append("  local: *;\n};\n");
        File.WriteAllText(Path.Combine(directory, "windaot.exports"), map.ToString());
    }

    internal void EmitExport(StringBuilder sb, MethodInfo method, string result, string parameters,
        string guard, string call)
    {
        // Clang's asm label keeps even C++ keywords and preprocessor macros
        // out of the C++ identifier namespace. The public name is validated.
        string prototype = $"DN2CPP_UCO_EXPORT {result} windaot_export_{_index++}({parameters})";
        sb.AppendLine($"{prototype} __asm__(\"{method.UnmanagedEntryPoint}\");");
        sb.AppendLine(prototype);
        sb.AppendLine("{");
        sb.AppendLine("    if (windaot_runtime_init() != 0) dn2cpp_fail(\"Managed library startup failed\");");
        sb.AppendLine("    try {");
        sb.AppendLine($"        {guard}{(method.Signature.ReturnType.IsVoid ? "" : "return ")}{call};");
        sb.AppendLine("    } catch (Dn2CppException& ex) {");
        sb.AppendLine("        dn2cpp_report_unhandled_exception(ex.obj);");
        sb.AppendLine("        dn2cpp_fail(\"Unhandled managed exception at an unmanaged entry point\");");
        sb.AppendLine("    } catch (...) {");
        sb.AppendLine("        dn2cpp_fail(\"Unhandled native exception at an unmanaged entry point\");");
        sb.AppendLine("    }");
        sb.AppendLine("}");
    }

    public void EmitEpilogue(CppEmitter emitter, StringBuilder sb, IReadOnlyList<MethodInfo> cctors)
    {
        if (!emitter.TargetsAndroid || emitter.EntryPoint != null)
            throw new NotSupportedException("Expected an Android library without a managed entry point.");

        // C++11 local static initialization serializes first use and publishes
        // the result to every thread. Catch inside the initializer so a failed
        // startup cannot retry on a partially initialized heap. Detect a call
        // from a module initializer before reaching the same static guard.
        sb.AppendLine("static thread_local bool windaot_starting;");
        sb.AppendLine("static void windaot_start_managed_library()");
        sb.AppendLine("{");
        sb.AppendLine("    Dn2CppTaskEntryScope scope;");
        sb.AppendLine("    dn2cpp_set_native_callback_gc_registration(1);");
        emitter.EmitInitCalls(sb, Array.Empty<MethodInfo>());
        emitter.EmitModuleInitializerCalls(sb, cctors, propagateFailure: true);
        sb.AppendLine("}");
        sb.AppendLine("""
            extern "C" DN2CPP_RT_EXPORT int32_t windaot_runtime_init(void)
            {
                if (windaot_starting) return -2;
                static const int32_t status = []() -> int32_t {
                    windaot_starting = true;
                    int32_t result = -1;
                    try {
                        windaot_start_managed_library();
                        result = 0;
                    } catch (Dn2CppException& ex) {
                        dn2cpp_report_unhandled_exception(ex.obj);
                    } catch (...) {
                        // No exception may escape into the native host.
                    }
                    windaot_starting = false;
                    return result;
                }();
                return status;
            }
            """);
    }
}
