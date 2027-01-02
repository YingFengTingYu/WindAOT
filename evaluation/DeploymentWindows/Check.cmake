# Run from a Visual Studio x64 developer shell. No linked test image is executed.
cmake_minimum_required(VERSION 3.20)
if(NOT OUT OR EXISTS "${OUT}")
    message(FATAL_ERROR "Pass a new scratch directory with -DOUT=<path>.")
endif()
get_filename_component(OUT "${OUT}" ABSOLUTE)
file(MAKE_DIRECTORY "${OUT}")
set(here "${CMAKE_CURRENT_LIST_DIR}")
set(check "${here}/../../src/WindAOT/templates/CheckWindows.cmake")
find_program(cl NAMES cl REQUIRED)
find_program(dumpbin NAMES dumpbin REQUIRED)
find_program(lib NAMES lib REQUIRED)
find_program(link NAMES link.exe REQUIRED)

# Keep the installed standalone checker and its per-function references in sync.
file(READ "${check}" code)
string(REGEX MATCHALL "\nminimum[(][^)]*[)]" groups "${code}")
foreach(group IN LISTS groups)
    string(REGEX REPLACE "^\nminimum[(](.*)[)]$" "\\1" group "${group}")
    separate_arguments(items UNIX_COMMAND "${group}")
    list(POP_FRONT items module version)
    foreach(proc IN LISTS items)
        list(APPEND declared "${module}!${proc}=${version}")
    endforeach()
endforeach()
file(STRINGS "${here}/Sources.tsv" rows)
list(POP_FRONT rows header)
foreach(row IN LISTS rows)
    if(NOT row MATCHES "^([^\t]+)\t([^\t]+)\t([^\t]+)\thttps://learn[.]microsoft[.]com/")
        message(FATAL_ERROR "Invalid source row: ${row}")
    endif()
    list(APPEND documented "${CMAKE_MATCH_1}!${CMAKE_MATCH_2}=${CMAKE_MATCH_3}")
endforeach()
list(SORT declared)
list(SORT documented)
if(NOT declared STREQUAL documented)
    message(FATAL_ERROR "CheckWindows.cmake differs from Sources.tsv")
endif()
list(LENGTH declared count)
message(STATUS "Verified ${count} deployment table references")

function(link_probe name mode)
    set(subsystem 6.01)
    if(mode MATCHES "^(XP|VISTA)_IMPORTS$")
        set(subsystem 5.02)
    endif()
    execute_process(COMMAND "${cl}" /nologo /MT /O1 /GS- "/D${mode}" "/Fe${name}.exe" "/Fo${name}.obj"
        "${here}/probe.c" /link /nologo /SUBSYSTEM:CONSOLE,${subsystem} ${ARGN}
        WORKING_DIRECTORY "${OUT}" COMMAND_ERROR_IS_FATAL ANY)
endfunction()

function(expect image cpu version outcome)
    execute_process(COMMAND "${CMAKE_COMMAND}" "-DWINDAOT_IMAGE=${OUT}/${image}"
        "-DWINDAOT_MIN_OS=${version}" "-DWINDAOT_CPU=${cpu}" "-DWINDAOT_DUMPBIN=${dumpbin}"
        "-DWINDAOT_DESKTOP_DLL=${desktop_dll}"
        -P "${check}" RESULT_VARIABLE status OUTPUT_VARIABLE log ERROR_VARIABLE errors)
    string(REGEX REPLACE "[ \t\r\n]+" " " output "${log}${errors}")
    if((outcome STREQUAL "pass" AND NOT status STREQUAL "0") OR
       (outcome STREQUAL "fail" AND status STREQUAL "0"))
        message(FATAL_ERROR "Expected ${outcome}: ${output}")
    endif()
    foreach(text IN LISTS ARGN)
        string(FIND "${output}" "${text}" pos)
        if(pos LESS 0)
            message(FATAL_ERROR "Missing '${text}' in ${output}")
        endif()
    endforeach()
    message(STATUS "PASS (${outcome} expected): ${image} / ${cpu} / ${version}")
endfunction()

link_probe(bare BARE /NODEFAULTLIB /ENTRY:main)
expect(bare.exe x64 6.1 pass "direct 0, delay 0")
expect(bare.exe auto 6.0 fail "PE operating system version 6.1" "PE subsystem version 6.1")
expect(bare.exe arm64 10.0 fail "PE architecture mismatch")
expect(bare.obj x64 6.1 fail "Invalid DOS header")

# Desktop DLLs must undergo the same import checks, without relaxing
# the normal executable or AppContainer checks.
execute_process(COMMAND "${cl}" /nologo /LD /MT /O1 /GS- /DIMPORTS /Feprobe.dll /Foprobe.obj
    "${here}/probe.c" /link /nologo /SUBSYSTEM:WINDOWS,6.01 /NODEFAULTLIB /NOENTRY /OPT:NOREF
    kernel32.lib bcrypt.lib synchronization.lib WORKING_DIRECTORY "${OUT}" COMMAND_ERROR_IS_FATAL ANY)
execute_process(COMMAND "${cl}" /nologo /LD /MT /O1 /GS- /DBARE /Fecontainer.dll /Focontainer.obj
    "${here}/probe.c" /link /nologo /SUBSYSTEM:WINDOWS,6.02 /NODEFAULTLIB /NOENTRY /APPCONTAINER
    WORKING_DIRECTORY "${OUT}" COMMAND_ERROR_IS_FATAL ANY)
expect(probe.dll x64 10.0 fail "Expected a Windows console or GUI executable")
set(desktop_dll ON)
expect(bare.exe x64 6.1 fail "Expected a Windows desktop DLL")
expect(container.dll x64 6.2 fail "Expected a Windows desktop DLL")
expect(probe.dll x64 6.1 fail "direct bcrypt.dll!BCryptHash requires Windows 10.0")
expect(probe.dll x64 10.0 pass "direct 3, delay 0")

# An otherwise compatible DLL may load on XP and crash on first TLS access.
execute_process(COMMAND "${cl}" /nologo /LD /MT /O1 /GS- /DSTATIC_TLS /Fetls.dll /Fotls.obj
    "${here}/probe.c" /link /nologo /SUBSYSTEM:WINDOWS,5.02 /OSVERSION:5.02
    /NODEFAULTLIB /NOENTRY /INCLUDE:_tls_used libcmt.lib
    WORKING_DIRECTORY "${OUT}" COMMAND_ERROR_IS_FATAL ANY)
expect(tls.dll x64 5.2 fail "XP LoadLibrary DLL contains static TLS")
expect(tls.dll x64 6.0 pass)

# Identical imports, different PE machines. Use an import library
# so the x86 negative fixture does not need declarations from the x64 SDK.
function(import_fixture fixture dll)
    list(JOIN ARGN "\n " names)
    file(WRITE "${OUT}/${fixture}.def" "LIBRARY ${dll}\nEXPORTS\n ${names}\n")
    set(name ${fixture}-${machine})
    execute_process(COMMAND "${lib}" /NOLOGO "/DEF:${fixture}.def" "/OUT:${name}.lib" "/MACHINE:${machine}"
        WORKING_DIRECTORY "${OUT}" COMMAND_ERROR_IS_FATAL ANY)
    list(TRANSFORM ARGN PREPEND "/INCLUDE:${prefix}" OUTPUT_VARIABLE imports)
    execute_process(COMMAND "${link}" /NOLOGO /NODEFAULTLIB /DLL /NOENTRY "/MACHINE:${machine}"
        "/SUBSYSTEM:WINDOWS,${ver}" "/OSVERSION:${ver}" "/OUT:${name}.dll" "${name}.lib" ${imports}
        WORKING_DIRECTORY "${OUT}" COMMAND_ERROR_IS_FATAL ANY)
endfunction()
foreach(machine x64 x86)
    if(machine STREQUAL "x64")
        set(ver 5.02)
        set(floor 5.2)
        set(prefix __imp_)
    else()
        set(ver 5.01)
        set(floor 5.1)
        set(prefix __imp__)
    endif()
    import_fixture(unwind kernel32.dll RtlLookupFunctionEntry RtlPcToFileHeader RtlUnwindEx RtlVirtualUnwind)
    import_fixture(memory crypt32.dll CryptProtectMemory CryptUnprotectMemory)
    import_fixture(limits kernel32.dll GetProcessWorkingSetSizeEx SetProcessWorkingSetSizeEx)
    import_fixture(registry advapi32.dll RegDeleteKeyW RegDeleteKeyExW RegDeleteTreeW)
    import_fixture(links kernel32.dll CreateSymbolicLinkW CreateEventExW OpenEventW)
    # The v141 shared mutex object references both Vista and Windows 7 APIs.
    # Check the shared pair by itself so another SRW import cannot hide a gap.
    import_fixture(shared_srw kernel32.dll AcquireSRWLockShared ReleaseSRWLockShared)
    expect(shared_srw-${machine}.dll ${machine} ${floor} fail "AcquireSRWLockShared requires Windows 6.0"
        "ReleaseSRWLockShared requires Windows 6.0")
    expect(shared_srw-${machine}.dll ${machine} 6.0 pass "direct 2, delay 0, unverified 0")
    import_fixture(try_srw kernel32.dll TryAcquireSRWLockShared TryAcquireSRWLockExclusive)
    expect(try_srw-${machine}.dll ${machine} 6.0 fail "TryAcquireSRWLockShared requires Windows 6.1"
        "TryAcquireSRWLockExclusive requires Windows 6.1")
    expect(try_srw-${machine}.dll ${machine} 6.1 pass "direct 2, delay 0, unverified 0")
    expect(registry-${machine}.dll ${machine} ${floor} fail "RegDeleteTreeW requires Windows 6.0")
    expect(registry-${machine}.dll ${machine} 6.0 pass "direct 3, delay 0, unverified 0")
    expect(links-${machine}.dll ${machine} ${floor} fail "CreateSymbolicLinkW requires Windows 6.0"
        "CreateEventExW requires Windows 6.0")
    expect(links-${machine}.dll ${machine} 6.0 pass "direct 3, delay 0, unverified 0")
    import_fixture(interfaces iphlpapi.dll GetAdaptersInfo GetIfEntry GetIpAddrTable
        GetIfEntry2 FreeMibTable CancelMibChangeNotify2 NotifyStableUnicastIpAddressTable)
    expect(interfaces-${machine}.dll ${machine} ${floor} fail "GetIfEntry2 requires Windows 6.0"
        "FreeMibTable requires Windows 6.0" "CancelMibChangeNotify2 requires Windows 6.0"
        "NotifyStableUnicastIpAddressTable requires Windows 6.0")
    expect(interfaces-${machine}.dll ${machine} 6.0 pass "direct 7, delay 0, unverified 0")
    import_fixture(dns dnsapi.dll DnsQueryEx DnsCancelQuery)
    expect(dns-${machine}.dll ${machine} 6.1 fail "DnsQueryEx requires Windows 6.2"
        "DnsCancelQuery requires Windows 6.2")
    expect(dns-${machine}.dll ${machine} 6.2 pass "direct 2, delay 0, unverified 0")
    import_fixture(cng bcrypt.dll BCryptDestroySecret BCryptDeriveKey BCryptSecretAgreement)
    import_fixture(storage ncrypt.dll NCryptOpenStorageProvider NCryptSignHash)
    import_fixture(listener httpapi.dll HttpCreateServerSession HttpCancelHttpRequest)
    expect(cng-${machine}.dll ${machine} ${floor} fail "BCryptDeriveKey requires Windows 6.0")
    expect(storage-${machine}.dll ${machine} ${floor} fail "NCryptOpenStorageProvider requires Windows 6.0")
    expect(listener-${machine}.dll ${machine} ${floor} fail "HttpCreateServerSession requires Windows 6.0")
    expect(cng-${machine}.dll ${machine} 6.0 pass "direct 3, delay 0, unverified 0")
    expect(storage-${machine}.dll ${machine} 6.0 pass "direct 2, delay 0, unverified 0")
    expect(listener-${machine}.dll ${machine} 6.0 pass "direct 2, delay 0, unverified 0")
    import_fixture(shell shell32.dll SHGetFolderPathW SHGetKnownFolderPath)
    import_fixture(version version.dll GetFileVersionInfoW GetFileVersionInfoSizeW
        GetFileVersionInfoExW GetFileVersionInfoSizeExW)
    expect(shell-${machine}.dll ${machine} ${floor} fail "SHGetKnownFolderPath requires Windows 6.0")
    expect(shell-${machine}.dll ${machine} 6.0 pass "direct 2, delay 0, unverified 0")
    expect(version-${machine}.dll ${machine} ${floor} fail "GetFileVersionInfoExW requires Windows 6.0"
        "GetFileVersionInfoSizeExW requires Windows 6.0")
    expect(version-${machine}.dll ${machine} 6.0 pass "direct 4, delay 0, unverified 0")
endforeach()
expect(limits-x64.dll x64 5.2 pass "direct 2, delay 0, unverified 0")
expect(registry-x86.dll x86 5.1 fail "RegDeleteKeyExW requires Windows 5.2")
expect(limits-x86.dll x86 5.1 fail "GetProcessWorkingSetSizeEx requires Windows 5.2"
    "SetProcessWorkingSetSizeEx requires Windows 5.2")
expect(limits-x86.dll x86 6.0 pass "direct 2, delay 0, unverified 0")
expect(memory-x64.dll x64 5.2 pass "direct 2, delay 0, unverified 0")
expect(memory-x86.dll x86 5.1 fail "CryptProtectMemory requires Windows 5.2" "CryptUnprotectMemory requires Windows 5.2")
expect(memory-x86.dll x86 6.0 pass "direct 2, delay 0, unverified 0")
expect(unwind-x64.dll x64 5.2 pass "direct 4, delay 0, unverified 0")
expect(unwind-x86.dll auto 5.1 fail "RtlLookupFunctionEntry is unavailable" "RtlPcToFileHeader is unavailable"
    "RtlVirtualUnwind is unavailable" "RtlUnwindEx is unavailable")
expect(unwind-x86.dll x86 6.0 fail "RtlVirtualUnwind is unavailable")
expect(unwind-x86.dll x86 6.1 pass "direct 4, delay 0, unverified 4")
unset(desktop_dll)

link_probe(direct IMPORTS kernel32.lib bcrypt.lib synchronization.lib)
link_probe(delayed IMPORTS kernel32.lib bcrypt.lib synchronization.lib delayimp.lib /DELAYLOAD:bcrypt.dll)
expect(direct.exe auto 6.1 fail "direct kernel32.dll!GetSystemTimePreciseAsFileTime requires Windows 6.2"
    "direct api-ms-win-core-synch-l1-2-0.dll!WaitOnAddress requires Windows 6.2"
    "direct bcrypt.dll!BCryptHash requires Windows 10.0")
expect(direct.exe x64 10.0 pass "delay 0")
expect(delayed.exe x64 6.2 fail "delay bcrypt.dll!BCryptHash requires Windows 10.0")
expect(delayed.exe x64 10.0 pass "delay 1")

# Inspect imports independently of the fixture's own 6.1 header.
link_probe(legacy LEGACY_IMPORTS /NODEFAULTLIB /ENTRY:main kernel32.lib ole32.lib advapi32.lib bcrypt.lib)
expect(legacy.exe x64 5.2 fail "direct kernel32.dll!CreateMutexExW requires Windows 6.0"
    "direct kernel32.dll!CreateSemaphoreExW requires Windows 6.0"
    "direct kernel32.dll!QueryFullProcessImageNameW requires Windows 6.0"
    "direct kernel32.dll!GetFinalPathNameByHandleW requires Windows 6.0"
    "direct advapi32.dll!AddMandatoryAce requires Windows 6.0"
    "direct bcrypt.dll!BCryptDuplicateHash requires Windows 6.0"
    "direct kernel32.dll!InitializeProcThreadAttributeList requires Windows 6.0"
    "direct kernel32.dll!EnumCalendarInfoExEx requires Windows 6.0"
    "direct kernel32.dll!CreateThreadpoolWork requires Windows 6.0")
expect(legacy.exe x64 6.0 fail "direct kernel32.dll!ResolveLocaleName requires Windows 6.1"
    "direct kernel32.dll!K32GetProcessMemoryInfo requires Windows 6.1"
    "direct kernel32.dll!K32EnumProcessModulesEx requires Windows 6.1"
    "direct kernel32.dll!K32GetModuleBaseNameW requires Windows 6.1"
    "direct kernel32.dll!K32GetModuleFileNameExW requires Windows 6.1"
    "direct kernel32.dll!K32GetModuleInformation requires Windows 6.1"
    "direct ole32.dll!CoGetApartmentType requires Windows 6.1")
expect(legacy.exe x64 6.1 pass "direct 17, delay 0, unverified 0")

link_probe(xp XP_IMPORTS /NODEFAULTLIB /ENTRY:main /OSVERSION:5.2
    kernel32.lib ole32.lib advapi32.lib ws2_32.lib)
expect(xp.exe x64 5.2 pass "direct 15, delay 0, unverified 0")
link_probe(vista VISTA_IMPORTS /NODEFAULTLIB /ENTRY:main /OSVERSION:5.2
    kernel32.lib ws2_32.lib bcrypt.lib)
expect(vista.exe x64 5.2 fail "direct ws2_32.dll!GetAddrInfoExW requires Windows 6.0"
    "direct kernel32.dll!FlushProcessWriteBuffers requires Windows 6.0"
    "direct bcrypt.dll!BCryptVerifySignature requires Windows 6.0")
expect(vista.exe x64 6.0 pass "direct 3, delay 0, unverified 0")
link_probe(vista_delay VISTA_IMPORTS kernel32.lib ws2_32.lib bcrypt.lib delayimp.lib /DELAYLOAD:ws2_32.dll)
expect(vista_delay.exe x64 5.2 fail "delay ws2_32.dll!GetAddrInfoExW requires Windows 6.0")

# The DNS cancellation and key derivation entry points have a higher
# floor than the other imports from the same two modules.
link_probe(async ASYNC_IMPORTS /NODEFAULTLIB /ENTRY:main kernel32.lib bcrypt.lib ws2_32.lib iphlpapi.lib)
expect(async.exe x64 6.1 fail "direct ws2_32.dll!GetAddrInfoExCancel requires Windows 6.2"
    "direct ws2_32.dll!GetAddrInfoExOverlappedResult requires Windows 6.2"
    "direct bcrypt.dll!BCryptKeyDerivation requires Windows 6.2")
expect(async.exe x64 6.2 pass "direct 7, delay 0, unverified 0")
link_probe(async_delay ASYNC_IMPORTS kernel32.lib bcrypt.lib ws2_32.lib iphlpapi.lib
    delayimp.lib /DELAYLOAD:ws2_32.dll)
expect(async_delay.exe x64 6.1 fail "delay ws2_32.dll!GetAddrInfoExCancel requires Windows 6.2")
expect(async_delay.exe x64 6.2 pass "delay 3")

# Importing a familiar name from an unrelated DLL must not assign an OS floor.
file(WRITE "${OUT}/private.def" "LIBRARY PrivateFixture.dll\nEXPORTS\n BCryptHash\n ByOrdinal @12 NONAME\n")
execute_process(COMMAND "${lib}" /NOLOGO /DEF:private.def /OUT:private.lib /MACHINE:X64
    WORKING_DIRECTORY "${OUT}" COMMAND_ERROR_IS_FATAL ANY)
link_probe(unknown PRIVATE_IMPORTS /NODEFAULTLIB /ENTRY:main private.lib)
expect(unknown.exe x64 6.1 pass "direct 2, delay 0, unverified 2" "privatefixture.dll!BCryptHash")
