using ImportFlags = System.Reflection.MethodImportAttributes;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // Only redirect recognized framework declarations. The ABI includes
    // x86 stack cleanup as well as the result and all argument widths.
    private static string? DesktopImportFloor(PInvokeInfo pinv, string ret, string[] ps)
    {
        if ((pinv.ImportAttributes & ImportFlags.CallingConventionMask) is not
            (ImportFlags.CallingConventionWinApi or ImportFlags.CallingConventionStdCall))
            return null;
        if (pinv.ModuleName == "api-ms-win-core-synch-l1-2-0.dll")
            return pinv.EntryPoint switch
            {
                "WaitOnAddress" when ret == "int32_t" && ps is ["void*", "void*", "intptr_t", "int32_t"] => "0x0602",
                "WakeByAddressSingle" when ret == "void" && ps is ["void*"] => "0x0602",
                _ => null
            };
        if (pinv.ModuleName.Equals("advapi32.dll", StringComparison.OrdinalIgnoreCase) &&
            pinv.EntryPoint == "AddMandatoryAce" && ret == "int32_t" &&
            ps is ["intptr_t", "int32_t", "int32_t", "int32_t", "intptr_t"])
            return "0x0600";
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
            pinv.EntryPoint == "QueryUnbiasedInterruptTime" && ret == "int32_t" && ps is ["void*"] ||
            pinv.EntryPoint == "FindFirstFileExW" && ret == "intptr_t" &&
            ps is ["void*", "uint32_t", "void*", "uint32_t", "intptr_t", "int32_t"])
            return "0x0601";
        bool vista = pinv.EntryPoint switch
        {
            "GetDynamicTimeZoneInformation" => ret == "uint32_t" && ps is ["void*"],
            "CreateMutexExW" => ret == "intptr_t" && ps is ["intptr_t", "void*", "uint32_t", "uint32_t"],
            "CreateSemaphoreExW" => ret == "intptr_t" &&
                ps is ["intptr_t", "int32_t", "int32_t", "void*", "uint32_t", "uint32_t"],
            "SetThreadpoolWait" => ret == "void" && ps is ["intptr_t", "intptr_t", "intptr_t"],
            "WaitForThreadpoolWaitCallbacks" => ret == "void" && ps is ["intptr_t", "int32_t"],
            "CloseThreadpoolWait" => ret == "void" && ps is ["intptr_t"],
            "GetFileInformationByHandleEx" or "SetFileInformationByHandle" =>
                ret == "int32_t" && ps is ["intptr_t", "int32_t", "void*", "uint32_t"],
            "CancelIoEx" => ret == "int32_t" && ps is ["intptr_t", "void*"],
            "ConnectNamedPipe" => ret == "int32_t" && ps is ["intptr_t", "void*"],
            "OpenProcess" => ret == "intptr_t" && ps is ["int32_t", "int32_t", "int32_t"],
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
