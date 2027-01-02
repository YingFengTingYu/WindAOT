# Inspect the linked PE itself. The compiler defines and linker options only express intent.
cmake_minimum_required(VERSION 3.20)
if(NOT WINDAOT_MIN_OS MATCHES "^(5[.][12]|6[.][0-3]|10[.]0)$")
    message(FATAL_ERROR "Expected a supported Windows major.minor version.")
endif()
get_filename_component(image "${WINDAOT_IMAGE}" ABSOLUTE)
if(NOT EXISTS "${image}" OR IS_DIRECTORY "${image}" OR NOT WINDAOT_DUMPBIN)
    message(FATAL_ERROR "Windows deployment checks need a PE image and MSVC dumpbin.")
endif()

# Offsets in the PE/COFF specification are in bytes. All numeric fields are little-endian.
function(read_uint name offset width)
    set(value 0)
    math(EXPR pos "2 * (${offset} + ${width} - 1)")
    foreach(i RANGE 1 ${width})
        string(SUBSTRING "${header}" ${pos} 2 byte)
        math(EXPR value "(${value} << 8) | 0x${byte}")
        math(EXPR pos "${pos} - 2")
    endforeach()
    set(${name} "${value}" PARENT_SCOPE)
endfunction()

file(READ "${image}" header LIMIT 64 HEX)
string(LENGTH "${header}" length)
if(length LESS 128 OR NOT header MATCHES "^4d5a")
    message(FATAL_ERROR "Invalid DOS header in ${image}.")
endif()
read_uint(pe 60 4)
file(SIZE "${image}" size)
math(EXPR end "${pe} + 248")
if(pe LESS 64 OR end GREATER size)
    message(FATAL_ERROR "Invalid PE header offset in ${image}.")
endif()
file(READ "${image}" header OFFSET ${pe} LIMIT 264 HEX)
if(NOT header MATCHES "^50450000")
    message(FATAL_ERROR "Invalid PE signature in ${image}.")
endif()
read_uint(machine 4 2)
read_uint(optional_size 20 2)
read_uint(flags 22 2)
read_uint(magic 24 2)
read_uint(os_major 64 2)
read_uint(os_minor 66 2)
read_uint(sub_major 72 2)
read_uint(sub_minor 74 2)
read_uint(subsystem 92 2)
read_uint(dll_flags 94 2)
math(EXPR container "${dll_flags} & 0x1000")
math(EXPR executable "${flags} & 0x2002")
if(WINDAOT_DESKTOP_DLL)
    if(WINDAOT_WINDOWS_MODEL OR WINDAOT_APPCONTAINER OR NOT executable EQUAL 0x2002
       OR container OR NOT subsystem MATCHES "^[23]$")
        message(FATAL_ERROR "Expected a Windows desktop DLL.")
    endif()
elseif(WINDAOT_WINDOWS_MODEL)
    if(NOT executable EQUAL 2 OR NOT subsystem EQUAL 2 OR
       (WINDAOT_WINDOWS_MODEL STREQUAL "phone80" AND container) OR
       (NOT WINDAOT_WINDOWS_MODEL STREQUAL "phone80" AND NOT container))
        message(FATAL_ERROR "Expected the Windows GUI and AppContainer flags for ${WINDAOT_WINDOWS_MODEL}.")
    endif()
elseif(WINDAOT_APPCONTAINER)
    if(NOT executable EQUAL 0x2002 OR NOT container OR NOT subsystem EQUAL 2 OR NOT WINDAOT_CPU STREQUAL "arm32")
        message(FATAL_ERROR "Expected an ARM32 AppContainer DLL for a UWP host.")
    endif()
elseif(NOT executable EQUAL 2 OR container OR NOT subsystem MATCHES "^[23]$")
    message(FATAL_ERROR "Expected a Windows console or GUI executable.")
endif()
if(machine EQUAL 0x14c AND magic EQUAL 0x10b)
    set(cpu x86)
    set(directory 120)
elseif(machine EQUAL 0x1c4 AND magic EQUAL 0x10b)
    set(cpu arm32)
    set(directory 120)
    read_uint(entry 40 4)
    math(EXPR thumb "${entry} & 1")
    math(EXPR word32 "${flags} & 0x100")
    if(NOT thumb OR NOT word32)
        message(FATAL_ERROR "Expected a PE32 ARMNT executable with a Thumb entry point.")
    endif()
elseif(machine EQUAL 0x8664 AND magic EQUAL 0x20b)
    set(cpu x64)
    set(directory 136)
elseif(machine EQUAL 0xaa64 AND magic EQUAL 0x20b)
    set(cpu arm64)
    set(directory 136)
else()
    message(FATAL_ERROR "Unsupported PE machine/optional header combination (${machine}/${magic}).")
endif()
if(NOT WINDAOT_CPU STREQUAL "auto" AND NOT cpu STREQUAL WINDAOT_CPU)
    message(FATAL_ERROR "PE architecture mismatch: requested ${WINDAOT_CPU}, got ${cpu}.")
endif()
math(EXPR end "${pe} + 24 + ${optional_size}")
math(EXPR required "${directory} + 14 * 8 - 24")
if(end GREATER size OR optional_size LESS required)
    message(FATAL_ERROR "Incomplete PE data directories.")
endif()
math(EXPR number_offset "${directory} - 4")
math(EXPR import_offset "${directory} + 8")
math(EXPR delay_offset "${directory} + 13 * 8")
read_uint(count ${number_offset} 4)
read_uint(direct_directory ${import_offset} 4)
read_uint(delay_directory ${delay_offset} 4)
if(count LESS 14)
    message(FATAL_ERROR "Cannot verify both PE import directories.")
endif()
if(cpu STREQUAL "arm32")
    # Non-leaf ARMNT functions in the runtime require 8-byte .pdata records.
    read_uint(unwind_rva 144 4)
    read_uint(unwind_size 148 4)
    math(EXPR remainder "${unwind_size} % 8")
    if(NOT unwind_rva OR NOT unwind_size OR remainder)
        message(FATAL_ERROR "Missing or malformed ARMNT exception directory.")
    endif()
endif()

set(os "${os_major}.${os_minor}")
set(sub "${sub_major}.${sub_minor}")
set(blockers "")
if(WINDAOT_DESKTOP_DLL AND WINDAOT_MIN_OS VERSION_LESS "6.0")
    # LoadLibrary on XP does not populate the TLS vector for a new DLL.
    # This also catches static TLS pulled in by native libraries and the CRT.
    math(EXPR tls_offset "${directory} + 9 * 8")
    read_uint(tls_rva ${tls_offset} 4)
    if(tls_rva)
        list(APPEND blockers "XP LoadLibrary DLL contains static TLS (requires Windows 6.0)")
    endif()
endif()
if(os VERSION_GREATER WINDAOT_MIN_OS)
    list(APPEND blockers "PE operating system version ${os}")
endif()
if(sub VERSION_GREATER WINDAOT_MIN_OS)
    list(APPEND blockers "PE subsystem version ${sub}")
endif()
if(WINDAOT_WINDOWS_MODEL)
    if(NOT os STREQUAL WINDAOT_MIN_OS OR NOT sub STREQUAL WINDAOT_MIN_OS)
        list(APPEND blockers "AppContainer version mismatch: OS ${os}, subsystem ${sub}")
    endif()
elseif((cpu STREQUAL "arm64" OR (WINDAOT_APPCONTAINER AND cpu STREQUAL "arm32")) AND WINDAOT_MIN_OS VERSION_LESS 10.0)
    list(APPEND blockers "Windows on Arm requires 10.0 or newer")
elseif(cpu STREQUAL "arm32" AND WINDAOT_MIN_OS VERSION_LESS 6.2)
    list(APPEND blockers "Windows ARM32 desktop requires 6.2 or newer")
elseif(cpu STREQUAL "x64" AND WINDAOT_MIN_OS VERSION_LESS 5.2)
    list(APPEND blockers "Windows x64 requires 5.2 or newer")
endif()

# Documented client versions, grouped at the oldest selectable target (XP) or later.
# The review ledger in evaluation/DeploymentWindows links each entry to Microsoft Learn.
# An API-set DLL is a distinct contract. Its suffix does not encode a Windows release.
function(minimum dll version)
    foreach(symbol IN LISTS ARGN)
        set("floor_${dll}_${symbol}" "${version}" PARENT_SCOPE)
    endforeach()
endfunction()
minimum(advapi32.dll 5.1 AdjustTokenPrivileges CreateProcessWithLogonW CreateWellKnownSid
    CryptAcquireContextW CryptContextAddRef CryptCreateHash CryptDecrypt CryptDestroyHash
    CryptDestroyKey CryptDuplicateKey CryptEncrypt CryptExportKey CryptGenKey CryptGenRandom
    CryptGetDefaultProviderW CryptGetHashParam CryptGetKeyParam CryptGetProvParam CryptGetUserKey
    CryptImportKey CryptReleaseContext CryptSetHashParam CryptSetKeyParam CryptSetProvParam
    CryptSignHashW DuplicateTokenEx EqualSid GetAce GetLengthSid GetNamedSecurityInfoW
    GetSecurityDescriptorLength GetSecurityInfo GetSidSubAuthority GetSidSubAuthorityCount
    GetTokenInformation GetWindowsAccountDomainSid ImpersonateLoggedOnUser InitializeAcl
    InitializeSecurityDescriptor LookupPrivilegeValueW LsaClose LsaFreeMemory LsaLookupNames2
    LsaLookupSids LsaNtStatusToWinError LsaOpenPolicy OpenProcessToken OpenThreadToken RegCloseKey
    RegCreateKeyExW RegDeleteKeyW RegDeleteValueW RegEnumKeyExW RegEnumValueW RegNotifyChangeKeyValue RegOpenKeyExW
    RegQueryInfoKeyW RegQueryValueExW RegSetValueExW RevertToSelf SetEntriesInAclW SetSecurityDescriptorDacl
    SetSecurityDescriptorGroup SetSecurityDescriptorOwner SetSecurityDescriptorSacl SetThreadToken)
minimum(advapi32.dll 5.2 RegDeleteKeyExW)
minimum(advapi32.dll 6.0 AddMandatoryAce RegDeleteTreeW)
minimum(api-ms-win-core-synch-l1-2-0.dll 6.2 WaitOnAddress WakeByAddressAll WakeByAddressSingle)
minimum(api-ms-win-core-version-l1-2-3.dll 10.0 GetSystemTimeAdjustmentPrecise)
minimum(bcrypt.dll 10.0 BCryptHash)
minimum(bcrypt.dll 6.2 BCryptKeyDerivation)
minimum(bcrypt.dll 6.0 BCryptCloseAlgorithmProvider BCryptCreateHash BCryptDecrypt
    BCryptDeriveKey BCryptDestroyHash BCryptDestroyKey BCryptDestroySecret BCryptDuplicateHash BCryptEncrypt BCryptExportKey
    BCryptFinalizeKeyPair BCryptFinishHash BCryptGenRandom BCryptGenerateKeyPair
    BCryptGenerateSymmetricKey BCryptGetProperty BCryptHashData BCryptImportKey
    BCryptImportKeyPair BCryptOpenAlgorithmProvider BCryptSecretAgreement BCryptSetProperty BCryptSignHash BCryptVerifySignature)
minimum(crypt32.dll 5.2 CryptProtectMemory CryptUnprotectMemory)
minimum(crypt32.dll 6.0 CryptImportPublicKeyInfoEx2)
minimum(dnsapi.dll 6.2 DnsCancelQuery DnsQueryEx)
minimum(httpapi.dll 6.0 HttpAddUrlToUrlGroup HttpCancelHttpRequest HttpCloseRequestQueue
    HttpCloseServerSession HttpCloseUrlGroup HttpCreateRequestQueue HttpCreateServerSession
    HttpCreateUrlGroup HttpRemoveUrlFromUrlGroup HttpSetUrlGroupProperty)
minimum(iphlpapi.dll 5.1 GetAdaptersAddresses GetAdaptersInfo GetIfEntry GetIpAddrTable GetNetworkParams GetPerAdapterInfo)
minimum(iphlpapi.dll 6.0 CancelMibChangeNotify2 ConvertInterfaceLuidToIndex ConvertInterfaceNameToLuidW
    FreeMibTable GetIfEntry2 NotifyStableUnicastIpAddressTable)
minimum(kernel32.dll 10.0 GetTempPath2W GetThreadDescription GetUserDefaultGeoName
    QueryInterruptTime QueryInterruptTimePrecise QueryUnbiasedInterruptTimePrecise
    SetThreadDescription VirtualAlloc2)
minimum(kernel32.dll 5.1 AssignProcessToJobObject BindIoCompletionCallback CancelIo
    ChangeTimerQueueTimer CloseHandle CompareStringW ConnectNamedPipe CopyFileExW CreateDirectoryW
    CreateEventW CreateFileA CreateFileMappingW CreateFileW CreateHardLinkW CreateIoCompletionPort
    CreateJobObjectW CreateMutexW CreateNamedPipeW CreatePipe CreateProcessW CreateSemaphoreW
    CreateThread CreateTimerQueue CreateTimerQueueTimer DecodePointer DeleteCriticalSection
    DeleteFileW DeleteTimerQueueTimer DeleteVolumeMountPointW DeviceIoControl DisconnectNamedPipe
    DuplicateHandle EncodePointer EnterCriticalSection EnumCalendarInfoExW EnumSystemLocalesW
    EnumTimeFormatsW ExitProcess ExitThread ExpandEnvironmentStringsW FindClose FindFirstFileExW
    FindNextFileW FlushFileBuffers FlushViewOfFile FormatMessageW FreeEnvironmentStringsW
    FreeLibrary FreeLibraryAndExitThread GetACP GetCPInfo GetCPInfoExW GetCalendarInfoW
    GetCommandLineA GetCommandLineW GetConsoleCP GetConsoleMode GetConsoleOutputCP
    GetCurrentDirectoryW GetCurrentProcess GetCurrentProcessId GetCurrentThread GetCurrentThreadId
    GetDriveTypeW GetEnvironmentStringsW GetEnvironmentVariableA GetEnvironmentVariableW GetExitCodeProcess
    GetExitCodeThread GetFileAttributesExW GetFileInformationByHandle GetFileSizeEx GetFileType GetFullPathNameW
    GetHandleInformation GetLastError GetLocaleInfoW GetLogicalDrives GetLogicalProcessorInformation
    GetLongPathNameW GetModuleFileNameA GetModuleFileNameW GetModuleHandleA GetModuleHandleExW
    GetModuleHandleW GetNativeSystemInfo GetNumaHighestNodeNumber GetOEMCP GetOverlappedResult
    GetProcAddress GetProcessAffinityMask GetProcessHeap GetProcessId GetProcessTimes GetProcessWorkingSetSize
    GetStartupInfoW GetStdHandle GetStringTypeW GetSystemDirectoryW GetSystemInfo
    GetSystemTimeAsFileTime GetThreadContext GetThreadIOPendingFlag GetThreadPriority
    GetThreadTimes GetTickCount GetTimeZoneInformation GetUserDefaultLCID GetUserDefaultUILanguage
    GetVersionExW GetVolumeInformationW GlobalAlloc GlobalMemoryStatusEx HeapAlloc HeapFree HeapQueryInformation
    HeapReAlloc HeapSize InitializeCriticalSection InitializeCriticalSectionAndSpinCount
    InitializeSListHead InterlockedFlushSList InterlockedPopEntrySList InterlockedPushEntrySList
    IsDebuggerPresent IsProcessorFeaturePresent IsValidCodePage IsValidLocale IsWow64Process
    LCMapStringW LeaveCriticalSection LoadLibraryExA LoadLibraryExW LoadLibraryW LocalAlloc
    LocalFree LocalReAlloc MapViewOfFile MoveFileExW MultiByteToWideChar OpenEventW OpenFileMappingW OpenMutexW
    OpenProcess OpenSemaphoreW OpenThread OutputDebugStringW QueryDepthSList QueryDosDeviceW
    QueryInformationJobObject QueryPerformanceCounter QueryPerformanceFrequency RaiseException
    ReadConsoleW ReadDirectoryChangesW ReadFile RegisterWaitForSingleObject ReleaseMutex
    ReleaseSemaphore RemoveDirectoryW ResetEvent ResumeThread RtlCaptureContext RtlUnwind
    SetCurrentDirectoryW SetEnvironmentVariableW SetEvent SetFilePointer SetFilePointerEx
    SetHandleInformation SetInformationJobObject SetLastError SetProcessWorkingSetSize SetStdHandle SetThreadAffinityMask
    SetThreadPriority SetUnhandledExceptionFilter SignalObjectAndWait Sleep SuspendThread
    SwitchToThread TerminateProcess TlsAlloc TlsFree TlsGetValue TlsSetValue
    TryEnterCriticalSection UnhandledExceptionFilter UnmapViewOfFile UnregisterWait
    UnregisterWaitEx VerSetConditionMask VerifyVersionInfoW VirtualAlloc VirtualFree
    VirtualProtect VirtualQuery WaitForMultipleObjects WaitForSingleObject WaitForSingleObjectEx
    WaitNamedPipeW WideCharToMultiByte WriteConsoleW WriteFile lstrcmpiW)
# Both extended calls are exported on XP Professional x64 SP2, absent on XP SP3 x86.
minimum(kernel32.dll 5.2 GetProcessWorkingSetSizeEx SetProcessWorkingSetSizeEx)
minimum(kernel32.dll 6.0 AcquireSRWLockExclusive AcquireSRWLockShared CancelIoEx CancelSynchronousIo CancelThreadpoolIo
    CloseThreadpool CloseThreadpoolIo CloseThreadpoolTimer CloseThreadpoolWait CloseThreadpoolWork
    CompareStringEx CreateEventExW CreateMutexExW CreateSemaphoreExW CreateSymbolicLinkW CreateThreadpool
    CreateThreadpoolIo CreateThreadpoolTimer CreateThreadpoolWait CreateThreadpoolWork
    DeleteProcThreadAttributeList EnumCalendarInfoExEx EnumSystemLocalesEx EnumTimeFormatsEx
    FindNLSStringEx FlsAlloc FlsFree FlsGetValue FlsSetValue FlushProcessWriteBuffers GetCalendarInfoEx
    GetCurrentProcessorNumber GetDynamicTimeZoneInformation GetFileInformationByHandleEx
    GetFinalPathNameByHandleW GetLocaleInfoEx GetProcessIdOfThread GetSystemDefaultLocaleName
    GetThreadId GetTickCount64 GetTimeZoneInformationForYear GetUserDefaultLocaleName
    GetUserPreferredUILanguages InitOnceBeginInitialize InitOnceComplete InitOnceExecuteOnce
    InitializeConditionVariable InitializeCriticalSectionEx InitializeProcThreadAttributeList
    InitializeSRWLock LCIDToLocaleName LCMapStringEx LocaleNameToLCID QueryFullProcessImageNameW
    ReleaseSRWLockExclusive ReleaseSRWLockShared SetFileCompletionNotificationModes SetFileInformationByHandle
    SetThreadpoolTimer SetThreadpoolWait SleepConditionVariableCS SleepConditionVariableSRW
    StartThreadpoolIo SubmitThreadpoolWork UpdateProcThreadAttribute WaitForThreadpoolIoCallbacks
    WaitForThreadpoolTimerCallbacks WaitForThreadpoolWaitCallbacks WaitForThreadpoolWorkCallbacks
    WakeAllConditionVariable WakeConditionVariable)
minimum(kernel32.dll 6.1 GetCurrentProcessorNumberEx GetEnabledXStateFeatures
    GetLogicalProcessorInformationEx K32EnumProcessModulesEx K32EnumProcesses K32GetModuleBaseNameW
    K32GetModuleFileNameExW K32GetModuleInformation K32GetProcessMemoryInfo QueryUnbiasedInterruptTime ResolveLocaleName
    SetThreadErrorMode TryAcquireSRWLockExclusive TryAcquireSRWLockShared)
minimum(kernel32.dll 6.2 AddDllDirectory CreateFile2 GetCurrentThreadStackLimits
    GetOverlappedResultEx GetProcessInformation GetSystemTimePreciseAsFileTime RemoveDllDirectory
    SetDefaultDllDirectories SetProcessInformation)
minimum(kernel32.dll 6.3 DiscardVirtualMemory)
minimum(ncrypt.dll 6.0 NCryptCreatePersistedKey NCryptDecrypt NCryptDeleteKey NCryptDeriveKey
    NCryptEncrypt NCryptExportKey NCryptFinalizeKey NCryptFreeObject NCryptGetProperty
    NCryptImportKey NCryptOpenKey NCryptOpenStorageProvider NCryptSecretAgreement
    NCryptSetProperty NCryptSignHash NCryptVerifySignature)
minimum(ntdll.dll 5.1 RtlInitUnicodeString RtlNtStatusToDosError)
minimum(ole32.dll 5.1 CoCreateGuid CoInitializeEx CoTaskMemAlloc CoTaskMemFree CoTaskMemRealloc CoUninitialize
    CoWaitForMultipleHandles)
minimum(ole32.dll 6.1 CoGetApartmentType)
minimum(shell32.dll 5.1 SHGetFolderPathW)
minimum(shell32.dll 6.0 SHGetKnownFolderPath)
minimum(shlwapi.dll 5.1 SHDeleteKeyW)
minimum(user32.dll 5.1 MessageBoxA)
minimum(version.dll 5.1 GetFileVersionInfoSizeW GetFileVersionInfoW)
minimum(version.dll 6.0 GetFileVersionInfoExW GetFileVersionInfoSizeExW)
# These are PE export floors. XP SP3 x86 and XP SP2 x64 have the
# synchronous W exports but no GetAddrInfoExW entry in Ws2_32.dll.
minimum(ws2_32.dll 5.1 FreeAddrInfoW GetAddrInfoW GetNameInfoW WSAConnect WSAEventSelect
    WSAGetOverlappedResult WSAIoctl WSARecv WSASend WSASocketW)
minimum(ws2_32.dll 6.0 FreeAddrInfoExW GetAddrInfoExW)
minimum(ws2_32.dll 6.2 GetAddrInfoExCancel GetAddrInfoExOverlappedResult)
# Kernel32 forwards these exact x64 exports to Ntdll on XP x64 SP2 and
# Vista x64 SP2. They are absent from the x86 XP and Vista export tables.
minimum(x64/kernel32.dll 5.2 RtlLookupFunctionEntry RtlPcToFileHeader RtlUnwindEx RtlVirtualUnwind)
set(missing_x86_unwind RtlLookupFunctionEntry RtlPcToFileHeader RtlUnwindEx RtlVirtualUnwind)

# Major.minor cannot describe service pack or build prerequisites.
set(note_DecodePointer "XP SP2")
set(note_EncodePointer "XP SP2")
set(note_GetLogicalProcessorInformation "XP SP3 on x86")
set(note_GetNumaHighestNodeNumber "XP SP2 on x86")
set(note_GetProcessId "XP SP1")
set(note_GetThreadIOPendingFlag "XP SP1")
set(note_IsWow64Process "XP SP2")
set(note_GetTimeZoneInformationForYear "Vista SP1")
set(note_GetEnabledXStateFeatures "Windows 7 SP1")
set(note_DiscardVirtualMemory "Windows 8.1 Update")
set(note_GetThreadDescription "a build exporting it in Kernel32 (1607 supports runtime lookup in KernelBase only)")
set(note_SetThreadDescription "${note_GetThreadDescription}")
set(note_GetTempPath2W "Windows 11 or Windows 10 with a supporting update")
set(note_GetUserDefaultGeoName "Windows 10 version 1709")

set(ENV{VSLANG} 1033)
execute_process(COMMAND "${WINDAOT_DUMPBIN}" /nologo /imports "${image}"
    RESULT_VARIABLE result OUTPUT_VARIABLE output ERROR_VARIABLE error ENCODING AUTO)
if(NOT result STREQUAL "0")
    message(FATAL_ERROR "Failed to inspect PE imports (${result}): ${error} ${output}")
endif()
# /IMPORTS prints one block per DLL. Its fixed metadata rows precede a blank
# separator and the actual imports. Count rows so headings can be localized.
set(direct 0)
set(delay 0)
set(unknown "")
set(advisories "")
set(state idle)
string(REPLACE "\r" "" output "${output}")
string(REPLACE "\n" ";" lines "${output}")
foreach(line IN LISTS lines)
    if(state STREQUAL "idle")
        if(line MATCHES "^    ([^ \t].*)$")
            string(STRIP "${CMAKE_MATCH_1}" dll)
            string(TOLOWER "${dll}" dll)
            set(state metadata)
            set(rows 0)
        endif()
    elseif(state STREQUAL "metadata")
        if(line MATCHES "^[ \t]*$")
            if(rows EQUAL 4)
                set(kind direct)
            elseif(rows EQUAL 7)
                set(kind delay)
            else()
                message(FATAL_ERROR "Unrecognized dumpbin import block for ${dll}.")
            endif()
            set(symbols 0)
            set(state symbols)
        else()
            math(EXPR rows "${rows} + 1")
        endif()
    elseif(line MATCHES "^[ \t]*$")
        if(NOT symbols)
            message(FATAL_ERROR "No import names or ordinals were found for ${dll}.")
        endif()
        set(state idle)
    else()
        math(EXPR symbols "${symbols} + 1")
        string(STRIP "${line}" symbol)
        if(kind STREQUAL "delay")
            string(REGEX REPLACE "^[0-9A-Fa-f]+[ \t]+" "" symbol "${symbol}")
        endif()
        string(REGEX REPLACE "^[0-9A-Fa-f]+[ \t]+" "" symbol "${symbol}")
        math(EXPR ${kind} "${${kind}} + 1")
        set(import "${kind} ${dll}!${symbol}")
        if(WINDAOT_APPCONTAINER AND NOT dll MATCHES "^((api|ext)-ms-win-[a-z0-9-]+-l[0-9]+-[0-9]+-[0-9]+|(msvcp|vcruntime|concrt)[0-9]+(_[0-9]+)?d?_app)[.]dll$")
            list(APPEND blockers "Unverified Windows app dependency ${import}")
        endif()
        # Packaged applications use the SDK and Store CRT symbol audit in
        # the package task. The desktop introduction ledger is independent.
        if(WINDAOT_WINDOWS_MODEL)
            continue()
        endif()
        if(cpu STREQUAL "x86" AND WINDAOT_MIN_OS VERSION_LESS 6.1 AND
           dll STREQUAL "kernel32.dll" AND symbol IN_LIST missing_x86_unwind)
            list(APPEND blockers "${import} is unavailable on x86 XP and Vista")
            continue()
        endif()
        set(version "${floor_${cpu}/${dll}_${symbol}}")
        if(NOT version)
            set(version "${floor_${dll}_${symbol}}")
        endif()
        if(NOT version)
            list(APPEND unknown "${import}")
        elseif(version VERSION_GREATER WINDAOT_MIN_OS)
            list(APPEND blockers "${import} requires Windows ${version}")
        elseif(version VERSION_EQUAL WINDAOT_MIN_OS AND DEFINED note_${symbol})
            list(APPEND advisories "${import} needs ${note_${symbol}}")
        endif()
    endif()
endforeach()
if(state STREQUAL "metadata" OR (state STREQUAL "symbols" AND NOT symbols))
    message(FATAL_ERROR "Incomplete dumpbin output for ${dll}.")
endif()
foreach(kind IN ITEMS direct delay)
    if((${kind}_directory AND NOT ${kind}) OR (NOT ${kind}_directory AND ${kind}))
        message(FATAL_ERROR "dumpbin output does not match the PE ${kind} import directory.")
    endif()
endforeach()

list(LENGTH unknown unresolved)
message(STATUS "WindAOT PE ${cpu}, OS ${os}, subsystem ${sub}, requested ${WINDAOT_MIN_OS}, direct ${direct}, delay ${delay}, unverified ${unresolved}")
if(unknown OR advisories)
    set(review ${unknown} ${advisories})
    list(JOIN review "\n  " review)
    message(WARNING "Unverified imports or update requirements. Check these on the target Windows installation:\n  ${review}")
endif()
if(blockers)
    list(JOIN blockers "\n  " blockers)
    message(FATAL_ERROR "PE exceeds the requested Windows ${WINDAOT_MIN_OS} target:\n  ${blockers}")
endif()
