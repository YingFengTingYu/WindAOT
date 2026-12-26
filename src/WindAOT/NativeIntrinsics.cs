using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool DesktopNative(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        string Error(string type) => c.Describe(c.SystemType("System." + type)).Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        bool SetBits(string expression, int offset = 0)
        {
            var v = Temp(result);
            Line($"store<uint64_t>(addr({v.Name}) + {offset}, {expression});");
            stack.Add(v);
            return true;
        }
        string Bits(int i = 0) => $"load<uint64_t>(addr({X(i)}))";
        if (name == "ConvertToUnmanaged" && env.Owner is GenericInstanceType g &&
            g.ElementType.FullName == "System.Runtime.InteropServices.Marshalling.ComInterfaceMarshaller`1")
            return Return($"expose_interface({X()}, {c.PrepareComInterface(g.GenericArguments[0])})");
        switch (owner)
        {
            case "System.TimeProvider":
            case "System.Diagnostics.Stopwatch":
                if (name == "get_System") return Return(c.Shared(result));
                if (name == "GetTimestamp") return Return("performance_ticks()");
                if (owner == "System.Diagnostics.Stopwatch")
                {
                    // Payload is an accumulated counter, a start timestamp and
                    // a running flag. Each operation samples the clock at most once.
                    if (name == "StartNew" || create && name == ".ctor" && p.Length == 0)
                    {
                        var timer = Temp(env.Owner, $"allocate({c.Describe(env.Owner).Name}, 2*sizeof(uint64_t)+1)");
                        Check();
                        if (name == "StartNew")
                        {
                            Line($"store<uint64_t>(data({timer.Name}) + 8, performance_ticks());");
                            Line($"data({timer.Name})[16] = 1;");
                        }
                        stack.Add(timer);
                        return true;
                    }
                    string total = $"data({r})", begin = $"data({r}) + 8", running = $"data({r})[16]";
                    string ticks = $"(load<uint64_t>({total}) + ({running} ? performance_ticks() - load<uint64_t>({begin}) : 0u))";
                    string elapsed = $"uint64_t(double({ticks}) * (10000000.0 / performance_frequency()))";
                    switch (name)
                    {
                        case "get_IsRunning": return Return(running);
                        case "get_ElapsedTicks": return Return(ticks);
                        case "get_ElapsedMilliseconds": return Return(elapsed + " / 10000u");
                        case "get_Elapsed": return SetBits(elapsed);
                        case "Start":
                            Line($"if (!{running}) {{ store<uint64_t>({begin}, performance_ticks()); {running} = 1; }}");
                            return true;
                        case "Stop":
                            Line($"if ({running}) {{ store<uint64_t>({total}, {ticks}); {running} = 0; }}");
                            return true;
                        case "Restart":
                            Line($"store<uint64_t>({total}, 0); store<uint64_t>({begin}, performance_ticks()); {running} = 1;");
                            return true;
                        case "Reset":
                            Line($"store<uint64_t>({total}, 0); {running} = 0;");
                            return true;
                    }
                }
                if (name == "get_TimestampFrequency") return Return("performance_frequency()");
                if (name == "GetElapsedTime")
                    return SetBits($"uint64_t(int64_t(double(signed_bits({(p.Length == 1 ? "performance_ticks()" : X(1))} - {X()})) * (10000000.0 / performance_frequency())))");
                break;
            case "System.DateTime" when name == "get_SystemSupportsLeapSeconds":
                // The tick clock has no separate representation of second 60.
                // Let the managed constructor validate the ordinary range 0..59.
                stack.Add(Temp(Core.Boolean, "0u") with { KnownTruth = false });
                return true;
            case "System.DateTime" when name is "ThrowMillisecondOutOfRange" or "ThrowMicrosecondOutOfRange":
                Guard("true", "ArgumentOutOfRangeException");
                return true;
            case "System.Runtime.CompilerServices.RuntimeHelpers" when name == "IsKnownConstant":
                stack.Add(Temp(Core.Boolean, "0u") with { KnownTruth = false });
                return true;
            case "System.DateTimeOffset":
                if (name == "get_UtcNow") return SetBits("utc_ticks()", c.Describe(result).Fields["_dateTime"].Offset);
                if (name == "op_LessThanOrEqual") return Return($"{Bits()} <= {Bits(1)}");
                if (name == "op_Subtraction" && result.FullName == "System.TimeSpan") return SetBits($"{Bits()} - {Bits(1)}");
                break;
            case "System.Guid":
                if (name is "op_Equality" or "op_Inequality")
                    return Return($"std::memcmp(addr({X()}), addr({X(1)}), 16) {(name == "op_Equality" ? "==" : "!=")} 0");
                if (name == "ToString") return Return($"guid_string({r}, {(p.Length == 0 ? "nullptr" : X())})");
                if (name == "NewGuid" || name == ".ctor" && p.Length == 1 && p[0].MetadataType == MetadataType.String)
                {
                    if (create || name == "NewGuid")
                    {
                        var dest = Temp(env.Owner);
                        stack.Add(dest);
                        r = $"addr({dest.Name})";
                    }
                    Line(name == "NewGuid" ? $"guid_new({r});" : $"guid_read({r}, {X()});");
                    Check();
                    return true;
                }
                break;
            case "System.Runtime.InteropServices.NativeMemory":
                if (name == "Free") return Return($"std::free(reinterpret_cast<void*>({X()}))");
                if (name is "Alloc" or "AllocZeroed")
                    return Return($"native_alloc({X()}, {(p.Length == 1 ? "1" : X(1))}, {(name == "Alloc" ? "false" : "true")})");
                break;
            case "System.Runtime.InteropServices.NativeLibrary":
                switch (name)
                {
                    case "Free": Line($"if ({X()}) FreeLibrary(reinterpret_cast<HMODULE>({X()}));"); return true;
                    case "Load": return Return($"native_library({X()}, nullptr, {Error("DllNotFoundException")})");
                    case "TryLoad": return Return($"native_library({X()}, {Pointer(a[^1])}, 0) != 0");
                    case "GetExport": return Return($"native_symbol({X()}, {X(1)}, nullptr, {Error("EntryPointNotFoundException")})");
                    case "TryGetExport": return Return($"native_symbol({X()}, {X(1)}, {Pointer(a[2])}, 0) != 0");
                }
                break;
            case "System.ComponentModel.Win32Exception":
                if (name == "get_NativeErrorCode") return Return($"{r}->length");
                if (name == ".ctor" && create && p.Length > 0 && p[0].MetadataType == MetadataType.Int32)
                    return Return($"native_error({c.Describe(env.Owner).Name}, {X()}, {(p.Length > 1 ? X(1) : "nullptr")})");
                break;
            case "System.Runtime.InteropServices.COMException" when create && p.Length == 2:
                return Return($"native_error({c.Describe(env.Owner).Name}, {X(1)}, {X()})");
            case "System.Runtime.InteropServices.Marshal":
                switch (name)
                {
                    case "GetLastPInvokeError": case "GetLastWin32Error": return Return("last_win_error");
                    case "GetFunctionPointerForDelegate" when p.Length == 1:
                        Guard($"!{X()}", "ArgumentNullException");
                        var handler = env.MethodArgs.Length == 1 ? env.MethodArgs[0] : a[0].Type;
                        if (!Meta.Delegate(handler)) return false;
                        if (handler.IsGenericInstance)
                        {
                            Guard("true", "ArgumentException");
                            Push(result, "0");
                            return true;
                        }
                        var invoke = handler.Definition().Methods.Single(m => m.Name == "Invoke");
                        if (c.Category(invoke.ReturnType) == Kind.Reference ||
                            invoke.Parameters.Any(parameter => c.Category(parameter.ParameterType) == Kind.Reference))
                            throw new Diagnostic("Native delegate callbacks require unmanaged parameters and results.");
                        return Return($"delegate_id({X()}) == 0 ? delegate_fn({X()}) : {c.Callback(handler, X())}");
                    case "GetDelegateForFunctionPointer" when env.MethodArgs.Length == 1:
                        c.NativeDelegate(result);
                        return Return($"native_delegate({c.Describe(result).Name}, {X()})");
                    case "SizeOf" when env.MethodArgs.Length == 1: return Return($"{c.WinLayout(env.MethodArgs[0]).Size}u");
                    case "PtrToStructure" when env.MethodArgs.Length == 1 && c.WinLayout(result).Fields.Count == 0:
                        Guard($"!{X()}", "ArgumentNullException");
                        return Return($"load<{c.Storage(result)}>(reinterpret_cast<void*>({X()}))");
                    case "StructureToPtr" when env.MethodArgs.Length == 1 && c.WinLayout(p[0]).Fields.Count == 0:
                        Guard($"!{X(1)}", "ArgumentNullException");
                        return Return($"store<{c.Storage(p[0])}>(reinterpret_cast<void*>({X(1)}), {X()})");
                    case "AllocHGlobal": return Return($"native_local(0, {X()})");
                    case "ReAllocHGlobal": return Return($"native_local({X()}, {X(1)})");
                    case "FreeHGlobal": return Return($"LocalFree(reinterpret_cast<HLOCAL>({X()}))");
                    case "StringToBSTR": return Return($"{X()} ? reinterpret_cast<uintptr_t>(SysAllocStringLen(wptr({X()}), {X()}->length)) : 0");
                    case "FreeBSTR": return Return($"SysFreeString(reinterpret_cast<BSTR>({X()}))");
                    case "StringToCoTaskMemUTF8": return Return($"native_utf8({X()})");
                    case "FreeCoTaskMem": return Return($"CoTaskMemFree(reinterpret_cast<void*>({X()}))");
                    case "PtrToStringUni": case "PtrToStringUTF8": case "PtrToStringAnsi":
                        if (p.Length == 2)
                        {
                            Guard($"!{X()}", "ArgumentNullException");
                            Guard($"signed_bits({X(1)}) < 0", "ArgumentOutOfRangeException");
                        }
                        string codePage = name switch { "PtrToStringUni" => "1200u", "PtrToStringAnsi" => "CP_ACP", _ => "CP_UTF8" };
                        return Return($"native_string({X()}, {codePage}{(p.Length == 2 ? ", " + X(1) : "")})");
                    case "Copy" when p.Length == 4:
                        bool read = !p[0].IsArray;
                        var t = ((ArrayType)p[read ? 1 : 0]).ElementType;
                        return Return($"native_copy({X(read ? 1 : 0)}, {X(read ? 2 : 1)}, {X(read ? 0 : 2)}, {X(3)}, {c.SizeOf(t)}, {(read ? 1 : 0)})");
                    case "Release":
                        Guard($"!{X()}", "ArgumentNullException");
                        return Return($"reinterpret_cast<IUnknown*>({X()})->Release()");
                    case "ThrowExceptionForHR":
                        return Return($"check_hresult({X()}, {Error("Runtime.InteropServices.COMException")})");
                }
                break;
        }
        return false;
    }
}
