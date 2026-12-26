using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool DesktopPaths(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        switch (owner)
        {
            case "System.IO.Path":
                switch (name)
                {
                    case "GetTempPath": return Return("temporary_directory()");
                    case "GetFullPath" when p.Length == 1: return Return($"from_wide(absolute_path({X()}))");
                    case "GetRelativePath" when p.Length == 2: return Return($"relative_path({X()}, {X(1)})");
                    case "Combine" when p.Length >= 2 && p.All(t => t.MetadataType == MetadataType.String):
                        foreach (var value in a) Guard($"!{value.Name}", "ArgumentNullException");
                        string s = a.Select(x => $"wide({x.Name})").Aggregate((x, y) => $"combine_text({x}, {y})");
                        return Return($"from_wide({s})");
                    case "IsPathFullyQualified": return Return($"full_path(wide({X()}))");
                    case "IsPathRooted" when p[0].MetadataType == MetadataType.String: return Return($"path_root(wide({X()})) != 0");
                    case "GetDirectoryName": return Return($"path_part({X()}, 0)");
                    case "GetFileName": return Return($"path_part({X()}, 1)");
                    case "GetExtension": return Return($"path_part({X()}, 2)");
                    case "TrimEndingDirectorySeparator": return Return($"path_part({X()}, 3)");
                }
                break;
            case "System.Console" when name == "get_Error": return Return(c.Shared(result, "2"));
            case "System.IO.TextWriter" when name == "WriteLine" && p.Length == 1 && p[0].MetadataType == MetadataType.String:
                return Return($"write_error({X()})");
            case "System.IO.TextWriter" when name == "WriteLine" && p.Length == 1 && p[0].MetadataType == MetadataType.Object:
                return Return($"write_error(object_text({X()}))");
            case "System.Diagnostics.Trace" when name == "get_Listeners":
                return Return(c.Shared(result));
            case "System.Diagnostics.ConsoleTraceListener" when create && p.Length <= 1:
                return Return($"allocate({c.Describe(env.Owner).Name}, 0, {(p.Length == 0 ? "0u" : X())})");
            case "System.Diagnostics.TraceListenerCollection" when name == "Add":
                Guard($"!{X()}", "ArgumentNullException");
                return Return($"add_console_listener({X()})");
            case "System.Diagnostics.TraceListenerCollection" when name == "get_Count":
                return Return("uint32_t(trace_outputs.size() + 1)");
            case "System.Diagnostics.Trace" when name is "TraceError" or "TraceWarning" or "WriteLine" && p.Length == 1:
                string message = p[0].MetadataType == MetadataType.String ? X() : $"object_text({X()})";
                return Return($"trace_message({message})");
            case "System.AppContext" when name == "get_BaseDirectory": return Return("from_wide(process_path(true))");
            case "System.Environment":
                switch (name)
                {
                    case "get_ProcessPath": return Return("from_wide(process_path(false))");
                    case "get_SystemDirectory": return Return("system_directory()");
                    case "GetEnvironmentVariable" when p.Length == 1: return Return($"environment_value({X()})");
                    case "get_TickCount64": return Return("GetTickCount64()");
                }
                break;
            case "System.OperatingSystem" when name == "IsWindowsVersionAtLeast":
                return Return($"check_os({string.Join(", ", a.Select(t => t.Name))})");
            case "System.Runtime.InteropServices.RuntimeInformation" when name == "get_ProcessArchitecture": return Return(c.Win32 ? "0u" : "1u");
            case "System.ArgumentException" when name is "ThrowIfNullOrEmpty" or "ThrowIfNullOrWhiteSpace":
                Guard($"!{X()}", "ArgumentNullException");
                Guard(name == "ThrowIfNullOrEmpty" ? $"!{X()}->length" : $"is_blank({X()})", "ArgumentException");
                return true;
            case "System.ArgumentOutOfRangeException" when name == "ThrowIfGreaterThan":
                Guard(c.ValueOp("order", p[0], X(), X(1)) + " > 0", "ArgumentOutOfRangeException");
                return true;
            case "System.ArgumentOutOfRangeException" when name is "ThrowIfNegativeOrZero" or "ThrowIfZero":
                Guard(name == "ThrowIfNegativeOrZero" && Signed(p[0]) ? $"signed_bits({X()}) <= 0" : $"{X()} == 0", "ArgumentOutOfRangeException");
                return true;
            case "System.ArgumentOutOfRangeException" when name == ".ctor" && create && p.Length == 3:
                return Return($"native_error({c.Describe(env.Owner).Name}, 0x80131502u, {X(2)})");
            case "System.ObjectDisposedException" when name == "ThrowIf":
                Guard(X(), "ObjectDisposedException");
                return true;
            case "System.IntPtr":
            case "System.UIntPtr":
                if (name == ".ctor" && p.Length == 1)
                {
                    string expr = p[0].MetadataType == MetadataType.Int32 ? $"uintptr_t(signed_bits({X()}))" : As(a[0], env.Owner);
                    if (create) return Return(expr);
                    Line($"store<uintptr_t>({r}, {expr});");
                    return true;
                }
                if (name is "ToPointer" or "ToInt64" or "ToUInt64") return Return($"load<uintptr_t>({r})");
                break;
        }
        return false;
    }
}
