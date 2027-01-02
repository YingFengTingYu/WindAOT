# A WindAOT export carries a single Apple slice. System.Native has dependencies
# on the target's minipal even for random bytes, timers and thread IDs. Avoid
# resolving any of these against a host SDK pack or a second System.Native.
function(dn2cpp_apple_pal target)
    if(NOT APPLE OR NOT CMAKE_SYSTEM_NAME MATCHES "^(Darwin|iOS|tvOS|visionOS|watchOS)$")
        message(FATAL_ERROR "An Apple PAL export requires a supported Darwin target.")
    endif()
    if(DN2CPP_NATIVEAOT_PAL_DIR OR DN2CPP_APP_LINK_LIBS MATCHES "lib(System[.]|aotminipal)")
        message(FATAL_ERROR "Use the Apple PAL archives selected by the exported runtime pack.")
    endif()

    get_filename_component(_root "${DN2CPP_APP_DIR}/.." ABSOLUTE)
    set(_manifest "${_root}/windaot.json")
    set(_imports "${DN2CPP_APP_DIR}/apple-pal-imports.txt")
    set(_adapters "${DN2CPP_APP_DIR}/apple-pal-adapters.txt")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_manifest}" "${_imports}")
    file(READ "${_manifest}" _json)
    string(JSON _rid GET "${_json}" runtimePack rid)
    string(JSON _hashes GET "${_json}" runtimePack palSha256)
    # wind_apple_validate checked this platform against TargetConditionals.h.
    # A standalone SDK's directory name need not identify its ABI.
    string(JSON _mach_platform GET "${_json}" targetProfile machPlatform)
    set(_rid_1 osx)
    set(_rid_2 ios)
    set(_rid_3 tvos)
    set(_rid_4 watchos)
    set(_rid_6 maccatalyst)
    set(_rid_7 iossimulator)
    set(_rid_8 tvossimulator)
    set(_rid_9 watchossimulator)
    set(_rid_11 visionos)
    set(_rid_12 visionossimulator)
    set(_platform "${_rid_${_mach_platform}}")
    if(NOT _platform OR NOT _mach_platform EQUAL _wind_machPlatform OR
       NOT CMAKE_SYSTEM_NAME STREQUAL _wind_cmakeSystem)
        message(FATAL_ERROR "Apple PAL platform ${_mach_platform} conflicts with ${CMAKE_SYSTEM_NAME}.")
    endif()
    set(_arch "${CMAKE_OSX_ARCHITECTURES}")
    if(_arch STREQUAL "x86_64")
        set(_arch x64)
    elseif(_arch STREQUAL "i386")
        set(_arch x86)
    elseif(_arch STREQUAL "armv7")
        set(_arch arm)
    endif()
    if(NOT _rid STREQUAL "${_platform}-${_arch}")
        message(FATAL_ERROR "Apple PAL ${_rid} does not match ${_platform}-${_arch}.")
    endif()

    set(_modules libSystem.Native libSystem.Globalization.Native
        libSystem.Security.Cryptography.Native.Apple libSystem.Net.Security.Native)
    set(_needed libSystem.Native)
    set(_security_random OFF)
    set(_commoncrypto_only OFF)
    set(_symbols_libSystem.Native SystemNative_GetCryptographicallySecureRandomBytes
        SystemNative_CreateAutoreleasePool SystemNative_DrainAutoreleasePool)
    file(STRINGS "${_imports}" _lines ENCODING UTF-8)
    foreach(_line IN LISTS _lines)
        if(NOT _line MATCHES "^([A-Za-z0-9.]+)\t([A-Za-z0-9_]+)$" OR NOT CMAKE_MATCH_1 IN_LIST _modules)
            message(FATAL_ERROR "Invalid Apple PAL import '${_line}'.")
        endif()
        list(APPEND _needed "${CMAKE_MATCH_1}")
        list(APPEND _symbols_${CMAKE_MATCH_1} "${CMAKE_MATCH_2}")
    endforeach()
    if(_mach_platform EQUAL 1)
        # A weak import still needs a provider at static link time on Darwin.
        # Keep this choice out of the reusable runtime archive.
        set(_shutdown "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/../core/platform/apple/dn2cpp_apple_terminal.cpp")
        target_sources(${target} PRIVATE "${_shutdown}")
        if("SystemNative_InitializeTerminalAndSignalHandling" IN_LIST _symbols_libSystem.Native OR
           "SystemNative_UninitializeTerminal" IN_LIST _symbols_libSystem.Native)
            list(APPEND _symbols_libSystem.Native SystemNative_UninitializeTerminal)
            set_source_files_properties("${_shutdown}" PROPERTIES COMPILE_DEFINITIONS DN2CPP_APPLE_TERMINAL=1)
        endif()
    endif()
    # Link one implementation per module. Check each archive's own symbols
    # instead of accepting a symbol that happens to exist in a different PAL.
    foreach(_module IN ITEMS ${_modules} libaotminipal)
        set(_name "${_module}.a")
        string(JSON _expected ERROR_VARIABLE _missing GET "${_hashes}" "${_name}")
        if(_missing)
            # Minimal PALs supply only the System.Native CSPRNG checked above.
            # Add the existing ABI bridge to this app, never to a shared runtime
            # or alongside an actual Apple crypto archive.
            if(_module STREQUAL "libSystem.Security.Cryptography.Native.Apple" AND EXISTS "${_adapters}" AND
               "${_symbols_libSystem.Security.Cryptography.Native.Apple}" STREQUAL "AppleCryptoNative_GetRandomBytes")
                set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_adapters}")
                file(STRINGS "${_adapters}" _allowed ENCODING UTF-8)
                if(_allowed STREQUAL "AppleCryptoNative_GetRandomBytes")
                    target_sources(${target} PRIVATE
                        "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/../core/platform/posix/dn2cpp_apple_crypto_random.cpp")
                    list(REMOVE_ITEM _needed "${_module}")
                endif()
            endif()
            if(_module IN_LIST _needed)
                message(FATAL_ERROR "Missing ${_name} in the ${_rid} Apple PAL contract.")
            endif()
            continue()
        endif()
        set(_archive "${_root}/pal/${_name}")
        set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_archive}")
        file(SHA256 "${_archive}" _actual)
        if(NOT _actual STREQUAL _expected)
            message(FATAL_ERROR "Apple PAL digest mismatch for ${_name} (${_rid}).")
        endif()
        if(NOT _module IN_LIST _needed AND NOT _module STREQUAL "libaotminipal")
            continue()
        endif()
        if(_module IN_LIST _needed)
            execute_process(COMMAND "${CMAKE_NM}" -gjU "${_archive}"
                OUTPUT_VARIABLE _exports COMMAND_ERROR_IS_FATAL ANY)
            string(REPLACE "\n" ";" _exports "${_exports}")
            foreach(_entry IN LISTS _symbols_${_module})
                if(NOT "_${_entry}" IN_LIST _exports)
                    message(FATAL_ERROR "${_name} does not export ${_entry} for ${_rid}.")
                endif()
            endforeach()
            # An optional minimal PAL uses the same module name and Swift
            # calling convention, but calls only CommonCrypto and Security.
            # Do not raise its deployment floor by linking modern frameworks.
            if(_module STREQUAL "libSystem.Security.Cryptography.Native.Apple" AND
               "_AppleCryptoNative_DigestOneShot" IN_LIST _exports AND
               NOT "_AppleCryptoNative_X509ImportCertificate" IN_LIST _exports)
                execute_process(COMMAND "${CMAKE_NM}" -uj "${_archive}"
                    OUTPUT_VARIABLE _references COMMAND_ERROR_IS_FATAL ANY)
                if(NOT _references MATCHES "(^|\n)_+(swift|[$]s|nw_|OBJC_CLASS_[$]_NW)")
                    set(_commoncrypto_only ON)
                endif()
            endif()
        endif()
        # A PAL for an older SDK can use SecRandomCopyBytes instead of
        # CommonRandom even when managed crypto is unreachable. Carry its
        # dependency through to static-library consumers as well.
        if(_module STREQUAL "libSystem.Native" OR _module STREQUAL "libaotminipal")
            execute_process(COMMAND "${CMAKE_NM}" -uj "${_archive}"
                OUTPUT_VARIABLE _undefined COMMAND_ERROR_IS_FATAL ANY)
            if(_undefined MATCHES "(^|\n)_SecRandomCopyBytes(\n|$)")
                set(_security_random ON)
            endif()
        endif()
        target_link_libraries(${target} PRIVATE "${_archive}")
    endforeach()
    if("libSystem.Globalization.Native" IN_LIST _needed)
        target_compile_definitions(${target} PRIVATE DN2CPP_HAS_GLOBALIZATION_PAL=1)
        target_link_libraries(${target} PRIVATE icucore)
    endif()
    if("libSystem.Net.Security.Native" IN_LIST _needed)
        target_link_libraries(${target} PRIVATE "-framework GSS")
    endif()
    # Include the managed TLS entropy provider in static consumers' .rsp too.
    if(_security_random OR DN2CPP_TLS_PROVIDER STREQUAL "MBEDTLS" OR
       "libSystem.Security.Cryptography.Native.Apple" IN_LIST _needed)
        target_link_libraries(${target} PRIVATE "-framework Security")
    endif()
    # StaticLibrary.cmake merges these archives but reads only direct system
    # flags. Keep curl's SDK-specific frameworks and Mbed TLS's entropy provider
    # in the consumer response file, including when managed TLS uses the system.
    get_target_property(_type ${target} TYPE)
    if(_type STREQUAL "STATIC_LIBRARY")
        foreach(_lib IN ITEMS libcurl_static dn2cpp::libcurl_static dn2cpp_mbedtls dn2cpp::dn2cpp_mbedtls)
            if(TARGET ${_lib})
                get_target_property(_frameworks ${_lib} INTERFACE_LINK_LIBRARIES)
                list(FILTER _frameworks INCLUDE REGEX "^-framework [A-Za-z0-9_]+$")
                if(_frameworks)
                    target_link_libraries(${target} PRIVATE ${_frameworks})
                endif()
            endif()
        endforeach()
    endif()
    if("libSystem.Security.Cryptography.Native.Apple" IN_LIST _needed AND NOT _commoncrypto_only)
        # The .NET Apple PAL uses Security, Network.framework and Swift
        # CryptoKit bindings. clang++ does not add the SDK Swift library path.
        set(_sdk "${CMAKE_OSX_SYSROOT}")
        if(NOT IS_ABSOLUTE "${_sdk}")
            execute_process(COMMAND xcrun --sdk "${_sdk}" --show-sdk-path
                OUTPUT_VARIABLE _sdk OUTPUT_STRIP_TRAILING_WHITESPACE COMMAND_ERROR_IS_FATAL ANY)
        endif()
        if(EXISTS "${_sdk}/System/Library/Frameworks/Network.framework")
            target_link_libraries(${target} PRIVATE "-framework Network")
        endif()
        if(EXISTS "${_sdk}/System/Library/Frameworks/CryptoKit.framework")
            target_link_directories(${target} PRIVATE "${_sdk}/usr/lib/swift")
            target_link_libraries(${target} PRIVATE "-framework CryptoKit" swiftCore swiftFoundation)
        endif()
    endif()
endfunction()
