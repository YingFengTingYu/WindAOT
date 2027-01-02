using System.Reflection.Metadata;
using ImportFlags = System.Reflection.MethodImportAttributes;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // EventWaitHandleAcl.Create also contains the ordinary named constructor
    // in its no-descriptor branch. Limit this to the classic Win32 overloads.
    private bool TryEmitDesktopEventConstructor(MethodSignature<TypeDesc> sig)
    {
        var ps = sig.ParameterTypes;
        if (!Comp.TargetsWindows || Comp.WindowsAppModel != null ||
            !sig.Header.IsInstance || sig.GenericParameterCount != 0 || !sig.ReturnType.IsVoid ||
            ps.Length is not (3 or 4) || ps[0].Primitive != PrimitiveTypeCode.Boolean ||
            (ps[1].Class?.FullName ?? ps[1].ExternalName) != "System.Threading.EventResetMode" ||
            ps[2].Primitive != PrimitiveTypeCode.String ||
            (ps.Length == 4 && ps[3] is not { Kind: TypeKind.ByRef, Element.Primitive: PrimitiveTypeCode.Boolean }))
            return false;
        string created = ps.Length == 4 ? $"(uint8_t*)({Pop().Expr})" : "nullptr";
        string name = Cast(Pop(), "Dn2CppString*");
        var mode = Pop();
        var initial = Pop();
        _c.NoteIntrinsicInterfaces("System.Threading.WaitHandle");
        Emit("extern Dn2CppObject* dn2cpp_win_event_new(int32_t, int32_t, Dn2CppString*, uint8_t*);");
        Push(StackKind.Ref, "Dn2CppObject*",
            $"dn2cpp_win_event_new({initial.Expr}, {mode.Expr}, {name}, {created})");
        return true;
    }

    // Only the synchronous branch enters AsyncOverSync. Its cancellation
    // callback runs on a different worker and cannot interrupt a blocked
    // pipe on XP. Check before queuing it, leaving disk and IOCP paths alone.
    private void EmitDesktopSyncPipeGuard(MethodInfo callee)
    {
        if (callee.DeclaringClass.FullName != "System.Threading.AsyncOverSyncWithIoCancellation"
            || _method.DeclaringClass.FullName != "System.IO.RandomAccess"
            || _method.Name is not ("ReadAtOffsetAsync" or "WriteAtOffsetAsync")
            || !_method.IsStatic || !_module.IsTargetFramework || _module.AssemblyName != "System.Private.CoreLib"
            || _method.Signature.ParameterTypes is not
                [{ Class: { FullName: "Microsoft.Win32.SafeHandles.SafeFileHandle" } file }, _, _,
                 { Class.FullName: "System.Threading.CancellationToken" }, _])
            return;
        var handle = file.BaseClass?.BaseClass?.Fields.SingleOrDefault(f => !f.IsStatic && f.Name == "handle"
            && f.Type.Primitive == System.Reflection.Metadata.PrimitiveTypeCode.IntPtr)
            ?? throw new NotSupportedException("Expected the CoreLib SafeHandle.handle field.");
        Emit("#if defined(_WIN32) && _WIN32_WINNT < 0x0600");
        Emit("extern void dn2cpp_win_check_sync_pipe(intptr_t);");
        Emit($"if (a3.source && !dn2cpp_cts_is_cancelled(a3.source)) dn2cpp_win_check_sync_pipe(a0->{handle.CppAccess});");
        Emit("#endif");
    }
}

internal sealed partial class CppEmitter
{
    // CoreLib and System.Security.Cryptography share the same CNG hash
    // handles. Only the declarations below can use the desktop hash PAL.
    private static bool DesktopDigestImport(string name, string[] ps) => name switch
    {
        "BCryptOpenAlgorithmProvider" => ps is ["void*", "void*", "void*", "int32_t"],
        "BCryptCloseAlgorithmProvider" => ps is ["intptr_t", "int32_t"],
        "BCryptGetProperty" => ps is ["intptr_t", "void*", "void*", "int32_t", "void*", "int32_t"],
        "BCryptCreateHash" => ps is ["intptr_t", "void*", "intptr_t", "int32_t", "void*", "int32_t", "int32_t"],
        "BCryptHashData" or "BCryptFinishHash" or "BCryptGenRandom" =>
            ps is ["intptr_t", "void*", "int32_t", "int32_t"],
        "BCryptDuplicateHash" => ps is ["intptr_t", "void*", "intptr_t", "int32_t", "int32_t"],
        "BCryptDestroyHash" => ps is ["intptr_t"],
        _ => false
    };

    private static bool DesktopCipherImport(string name, string[] ps) => name switch
    {
        "BCryptSetProperty" => ps is ["intptr_t", "void*", "void*", "int32_t", "int32_t"],
        "BCryptImportKey" => ps is
            ["intptr_t", "intptr_t", "void*", "void*", "intptr_t", "int32_t", "void*", "int32_t", "int32_t"],
        "BCryptEncrypt" or "BCryptDecrypt" => ps is
            ["intptr_t", "void*", "int32_t", "intptr_t", "void*", "int32_t", "void*", "int32_t", "void*", "int32_t"],
        "BCryptDestroyKey" => ps is ["intptr_t"],
        _ => false
    };

    private static string DesktopImport(PInvokeInfo pinv, string alias, string ret, string[] ps, string floor)
    {
        string downlevel;
        if (pinv.ModuleName.Equals("bcrypt.dll", StringComparison.OrdinalIgnoreCase) &&
            !DesktopDigestImport(pinv.EntryPoint, ps) && !DesktopCipherImport(pinv.EntryPoint, ps))
        {
            // The framework also retains CNG key operations on paths that
            // never use them (for example plain HTTP). Resolve on first use.
            string signature = string.Join(", ", ps.Select((p, i) => p + " arg" + i));
            string args = string.Join(", ", ps.Select((_, i) => "arg" + i));
            downlevel = "extern \"C\" void* dn2cpp_win_require_bcrypt(const char*);\n"
                + $"inline {ret} {alias}({signature}) {{\n"
                + $"    using Fn = {ret} (__stdcall*)({string.Join(", ", ps)});\n"
                + $"    static auto call = reinterpret_cast<Fn>(dn2cpp_win_require_bcrypt(\"{pinv.EntryPoint}\"));\n"
                + $"    return call({args});\n}}";
        }
        else
        {
            var fallback = pinv with { EntryPoint = "dn2cpp_win_" + pinv.EntryPoint };
            downlevel = EmitPInvokeDecl(fallback, alias, ret, ps);
        }
        return $"#if defined(_WIN32_WINNT) && _WIN32_WINNT < {floor}\n"
            + downlevel + "\n#else\n" + EmitPInvokeDecl(pinv, alias, ret, ps) + "\n#endif";
    }

    // TeredoHelper owns exactly one SafeCancelMibChangeNotify per pending
    // notification. Track both ends together, including on Vista+ targets.
    // A user selecting a direct binding for either end opts out of the pair.
    private bool TrackAddressNotification(MethodInfo method, PInvokeInfo pinv)
    {
        if (method.Module.AssemblyName != "System.Net.NetworkInformation" ||
            !pinv.ModuleName.Equals("iphlpapi.dll", StringComparison.OrdinalIgnoreCase))
            return false;
        string? other = pinv.EntryPoint switch
        {
            "NotifyStableUnicastIpAddressTable" => "CancelMibChangeNotify2",
            "CancelMibChangeNotify2" => "NotifyStableUnicastIpAddressTable",
            _ => null
        };
        if (other == null) return false;
        foreach (var m in _c.PInvokeCalls)
        {
            if (m.Module != method.Module || m.PInvoke is not { } peer || peer.EntryPoint != other ||
                peer.ModuleName != pinv.ModuleName || !_c.IsDesktopFrameworkImport(m, peer))
                continue;
            var (ret, ps) = peer.NativeSignature(m.Signature);
            if (DesktopImportFloor(m.Module.AssemblyName, peer, ret, ps) != null)
                return true;
        }
        return false;
    }

    // Only redirect recognized framework declarations. The ABI includes
    // x86 stack cleanup as well as the result and all argument widths.
    private static string? DesktopImportFloor(string assembly, PInvokeInfo pinv, string ret, string[] ps)
    {
        if ((pinv.ImportAttributes & ImportFlags.CallingConventionMask) is not
            (ImportFlags.CallingConventionWinApi or ImportFlags.CallingConventionStdCall))
            return null;
        if (pinv.ModuleName.Equals("bcrypt.dll", StringComparison.OrdinalIgnoreCase) && ret == "uint32_t")
        {
            if (DesktopDigestImport(pinv.EntryPoint, ps)) return "0x0602";
            if (DesktopCipherImport(pinv.EntryPoint, ps))
                // Vista has CNG, but the caller owns imported key storage until BCryptDestroyKey.
                return pinv.EntryPoint is "BCryptImportKey" or "BCryptDestroyKey" ? "0x0601" : "0x0600";
            return pinv.EntryPoint switch
            {
                "BCryptKeyDerivation" => "0x0602",
                // Other overloads use CNG pseudo-handles, public keys or
                // provider-specific padding. They cannot enter the XP
                // hash or symmetric-key adapters above. Keep their real
                // signatures and require the OS provider only on use.
                "BCryptCreateHash" or "BCryptSetProperty" or "BCryptEncrypt" or "BCryptDecrypt" or
                "BCryptSecretAgreement" or "BCryptDeriveKey" or "BCryptDestroySecret"
                    when assembly == "System.Security.Cryptography" => "0x0600",
                "BCryptExportKey" or
                "BCryptFinalizeKeyPair" or "BCryptGenerateKeyPair" or "BCryptGenerateSymmetricKey" or
                "BCryptImportKeyPair" or "BCryptSignHash" or
                "BCryptVerifySignature" => "0x0600",
                _ => null
            };
        }
        if (pinv.ModuleName == "api-ms-win-core-synch-l1-2-0.dll")
            return pinv.EntryPoint switch
            {
                "WaitOnAddress" when ret == "int32_t" && ps is ["void*", "void*", "intptr_t", "int32_t"] => "0x0602",
                "WakeByAddressSingle" when ret == "void" && ps is ["void*"] => "0x0602",
                _ => null
            };
        if (pinv.ModuleName.Equals("advapi32.dll", StringComparison.OrdinalIgnoreCase) && ret == "int32_t")
            return pinv.EntryPoint switch
            {
                "AddMandatoryAce" when ps is ["intptr_t", "int32_t", "int32_t", "int32_t", "intptr_t"] => "0x0600",
                "RegDeleteKeyExW" when ps is ["intptr_t", "void*", "int32_t", "int32_t"] => "0x0600",
                "RegDeleteTreeW" when ps is ["intptr_t", "void*"] => "0x0600",
                _ => null
            };
        // The XP projection covers only the fields consumed by this framework
        // assembly. It is not an implementation of the full Vista ABI.
        if (assembly == "System.Net.NetworkInformation" &&
            pinv.ModuleName.Equals("iphlpapi.dll", StringComparison.OrdinalIgnoreCase))
        {
            bool network = pinv.EntryPoint switch
            {
                "GetAdaptersAddresses" => ret == "uint32_t" && ps is
                    ["int32_t", "uint32_t", "intptr_t", "intptr_t", "void*"],
                "GetPerAdapterInfo" => ret == "uint32_t" && ps is ["uint32_t", "intptr_t", "void*"],
                "GetIfEntry2" => ret == "uint32_t" && ps is ["void*"],
                "NotifyStableUnicastIpAddressTable" => ret == "uint32_t" && ps is
                    ["int32_t", "void*", "void*", "intptr_t", "void*"],
                "CancelMibChangeNotify2" => ret == "uint32_t" && ps is ["intptr_t"],
                "FreeMibTable" => ret == "void" && ps is ["intptr_t"],
                _ => false
            };
            if (network) return "0x0600";
        }
        if (pinv.ModuleName.Equals("iphlpapi.dll", StringComparison.OrdinalIgnoreCase) &&
            pinv.EntryPoint is "ConvertInterfaceNameToLuidW" or "ConvertInterfaceLuidToIndex" &&
            ret == "uint32_t" && ps is ["void*", "void*"])
            return "0x0600";
        if (pinv.ModuleName.Equals("ws2_32.dll", StringComparison.OrdinalIgnoreCase))
            return pinv.EntryPoint switch
            {
                "WSASocketW" when ret == "intptr_t" &&
                    ps is ["int32_t", "int32_t", "int32_t", "intptr_t", "uint32_t" or "int32_t", "int32_t"] => "0x0602",
                "WSAIoctl" when ret == "int32_t" && ps is
                    ["intptr_t", "int32_t", "void*", "int32_t", "void*", "int32_t", "void*", "intptr_t", "intptr_t"] => "0x0600",
                "WSARecv" when ret == "int32_t" && ps is
                    ["intptr_t", "void*", "int32_t", "void*", "void*", "void*", "intptr_t"] => "0x0600",
                "WSASend" when ret == "int32_t" && ps is
                    ["intptr_t", "void*", "int32_t", "void*", "int32_t", "void*", "intptr_t"] => "0x0600",
                "GetAddrInfoExCancel" when ret == "int32_t" && ps is ["void*"] => "0x0602",
                "FreeAddrInfoExW" when ret == "void" && ps is ["void*"] => "0x0600",
                "GetAddrInfoExW" when ret == "int32_t" && ps is
                    ["void*", "void*", "int32_t", "intptr_t", "void*", "void*", "intptr_t", "void*", "void*", "void*"] => "0x0602",
                _ => null
            };
        if (!pinv.ModuleName.Equals("kernel32.dll", StringComparison.OrdinalIgnoreCase)) return null;
        if (pinv.EntryPoint == "LoadLibraryExW" && ret == "intptr_t" &&
            ps is ["void*", "intptr_t", "int32_t"])
            return "0x0602";
        if (pinv.EntryPoint == "SetThreadErrorMode" && ret == "int32_t" && ps is ["uint32_t", "void*"] ||
            pinv.EntryPoint == "K32EnumProcesses" && ret == "int32_t" && ps is ["void*", "int32_t", "void*"] ||
            pinv.EntryPoint == "K32GetProcessMemoryInfo" && ret == "int32_t" && ps is ["intptr_t", "void*", "uint32_t"] ||
            pinv.EntryPoint == "K32EnumProcessModulesEx" && ret == "int32_t" &&
                ps is ["intptr_t", "void*", "int32_t", "void*", "int32_t"] ||
            (pinv.EntryPoint is "K32GetModuleBaseNameW" or "K32GetModuleFileNameExW" or "K32GetModuleInformation") &&
                ret == "int32_t" && ps is ["intptr_t", "intptr_t", "void*", "int32_t"] ||
            pinv.EntryPoint == "QueryUnbiasedInterruptTime" && ret == "int32_t" && ps is ["void*"] ||
            pinv.EntryPoint == "FindFirstFileExW" && ret == "intptr_t" &&
            ps is ["void*", "uint32_t", "void*", "uint32_t", "intptr_t", "int32_t"])
            return "0x0601";
        bool vista = pinv.EntryPoint switch
        {
            "GetDynamicTimeZoneInformation" => ret == "uint32_t" && ps is ["void*"],
            "CreateMutexExW" or "CreateEventExW" =>
                ret == "intptr_t" && ps is ["intptr_t", "void*", "uint32_t", "uint32_t"],
            "CreateSymbolicLinkW" => ret == "uint8_t" && ps is ["void*", "void*", "int32_t"],
            "CreateSemaphoreExW" => ret == "intptr_t" &&
                ps is ["intptr_t", "int32_t", "int32_t", "void*", "uint32_t", "uint32_t"],
            "SetThreadpoolWait" => ret == "void" && ps is ["intptr_t", "intptr_t", "intptr_t"],
            "WaitForThreadpoolWaitCallbacks" => ret == "void" && ps is ["intptr_t", "int32_t"],
            "CloseThreadpoolWait" => ret == "void" && ps is ["intptr_t"],
            "GetFileInformationByHandleEx" or "SetFileInformationByHandle" =>
                ret == "int32_t" && ps is ["intptr_t", "int32_t", "void*", "uint32_t"],
            "GetFinalPathNameByHandleW" => ret == "uint32_t" &&
                ps is ["intptr_t", "void*", "uint32_t", "uint32_t"],
            "CancelIoEx" => ret == "int32_t" && ps is ["intptr_t", "void*"],
            "GetOverlappedResult" => ret == "int32_t" && ps is ["intptr_t", "void*", "void*", "int32_t"],
            "ReadFile" or "WriteFile" => ret == "int32_t" &&
                ps is ["intptr_t", "void*", "int32_t", "intptr_t", "void*"],
            "ConnectNamedPipe" => ret == "int32_t" && ps is ["intptr_t", "void*"],
            "OpenProcess" => ret == "intptr_t" && ps is ["int32_t", "int32_t", "int32_t"],
            "GetProcessWorkingSetSizeEx" => ret == "int32_t" && ps is ["intptr_t", "void*", "void*", "void*"],
            "SetProcessWorkingSetSizeEx" => ret == "int32_t" && ps is ["intptr_t", "intptr_t", "intptr_t", "int32_t"],
            "QueryFullProcessImageNameW" => ret == "int32_t" && ps is ["intptr_t", "uint32_t", "void*", "void*"],
            "InitializeProcThreadAttributeList" => ret == "int32_t" && ps is ["void*", "int32_t", "int32_t", "void*"],
            "UpdateProcThreadAttribute" => ret == "int32_t" &&
                ps is ["void*", "int32_t", "intptr_t", "void*", "uintptr_t", "void*", "void*"],
            "DeleteProcThreadAttributeList" => ret == "void" && ps is ["void*"],
            "CancelSynchronousIo" => ret == "int32_t" && ps is ["intptr_t"],
            "SetFileCompletionNotificationModes" => ret == "int32_t" && ps is ["intptr_t", "uint8_t"],
            "CreateThreadpoolIo" => ret == "intptr_t" && ps is ["intptr_t", "void*", "intptr_t", "intptr_t"],
            "CancelThreadpoolIo" or "CloseThreadpoolIo" or "StartThreadpoolIo" =>
                ret == "void" && ps is ["intptr_t"],
            _ => false
        };
        return vista ? "0x0600" : null;
    }
}
