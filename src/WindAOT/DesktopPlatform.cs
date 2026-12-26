using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool PlatformOperation(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        string RegistryTypes() => $"{c.Describe(Core.Int32).Name}, {c.Describe(Core.Int64).Name}, {c.Describe(new ArrayType(Core.Byte)).Name}";
        switch (owner)
        {
            case "Microsoft.Win32.Registry" when name == "GetValue":
                return Return($"registry_value({X()}, {X(1)}, {X(2)}, {RegistryTypes()})");
            case "Microsoft.Win32.RegistryKey":
                switch (name)
                {
                    case "OpenSubKey": case "CreateSubKey":
                        c.Constructed(result);
                        return Return($"registry_open({r}, {X()}, {(name == "OpenSubKey" ? 0 : 1)}, {(p.Length > 1 ? X(1) : "false")})");
                    case "GetSubKeyNames": return Return($"registry_names({r}, {c.Describe(result).Name})");
                    case "GetValue":
                        return Return($"registry_get(registry_root({r}), nullptr, {X()}, {(p.Length > 1 ? X(1) : "nullptr")}, {RegistryTypes()})");
                    case "SetValue":
                        return Return($"registry_set({r}, {X()}, {X(1)}, {c.Describe(Core.Int32).Name}, {c.Describe(new ArrayType(Core.Byte)).Name})");
                    case "Dispose": return Return($"registry_close({r})");
                }
                break;
            case "System.Diagnostics.ProcessStartInfo":
                if (name == ".ctor" && create && p.Length == 1) return Return($"launch_info({c.Describe(env.Owner).Name}, {X()})");
                if (name == "set_UseShellExecute") return Return($"resource<StartData>({r})->shell = {X()} != 0");
                break;
            case "System.Diagnostics.Process":
                if (name is "GetCurrentProcess" or "Start")
                {
                    c.Constructed(result);
                    return Return(name == "Start" ? $"launch_process({c.Describe(result).Name}, {X()})" :
                        $"process_object({c.Describe(result).Name}, GetCurrentProcessId(), nullptr)");
                }
                if (name == "get_MainWindowHandle") return Return($"process_window({r})");
                break;
            case "System.Environment" when name == "get_NewLine": return Return(c.Literal("\r\n"));
            case "System.Environment" when name == "get_ProcessId": return Return("uint32_t(GetCurrentProcessId())");
            case "System.Environment" when name == "get_ProcessorCount": return Return("processor_count()");
            case "System.Environment" when name == "get_IsSingleProcessor": return Return("processor_count() == 1");
            case "System.Environment" when name == "get_TickCount": return Return("uint32_t(GetTickCount64())");
            case "System.Environment" when name == "get_StackTrace": return Return("text_from_utf8(stack_text().c_str())");
            case "System.Environment" when name == "GetCommandLineArgs": return Return($"process_args({c.Describe(result).Name})");
            case "System.AppContext" when name == "GetData":
                Guard($"!{X()}", "ArgumentNullException");
                return Return($"wide({X()}) == L\"APP_CONTEXT_BASE_DIRECTORY\" ? from_wide(process_path(true)) : nullptr");
            case "System.Globalization.TextInfo" when name is "ChangeCaseToUpper" or "ChangeCaseToLower":
                return Return($"span_change_case(addr({X()}), addr({X(1)}), {(name.EndsWith("Lower") ? 1 : 0)})");
            case "System.Globalization.CharUnicodeInfo" when name == "ToUpper": return Return($"upper_scalar({X()})");
            case "System.DateTimeOffset" when name == "ToFileTime": return Return($"load<uint64_t>({r}) - 504911232000000000ull");
            case "System.IO.Path" when name == "GetFileNameWithoutExtension": return Return($"path_part({X()}, 4)");
            case "System.Guid" when name == "TryParse" && p.Length == 2:
                return Return($"guid_try({Pointer(a[1])}, {X()})");
            case "System.Guid" when name == "ParseExact":
                var guid = Temp(result);
                Line($"guid_exact(addr({guid.Name}), {X()}, {X(1)});");
                Check();
                stack.Add(guid);
                return true;
            case "System.Runtime.CompilerServices.FormattableStringFactory" when name == "Create":
                NotNull(a[1]);
                return Return($"format_objects({X()}, data({X(1)}), {X(1)}->length)");
            case "System.FormattableString" when name == "Invariant":
                Guard($"!{X()}", "ArgumentNullException");
                return Return(X());
        }
        return false;
    }
}
