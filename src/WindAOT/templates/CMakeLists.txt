cmake_minimum_required(VERSION 3.20)
project(WindApplication LANGUAGES C CXX)

# Ninja compares /showIncludes lines byte for byte. CMake's automatic
# decoding can misread UTF-8 output on a localized Windows host.
if(CMAKE_HOST_WIN32 AND CMAKE_CXX_COMPILER_ID STREQUAL "MSVC" AND CMAKE_GENERATOR MATCHES "^Ninja")
    function(wind_msvc_include_prefix)
        set(dir "${CMAKE_BINARY_DIR}/CMakeFiles/WindIncludes")
        file(MAKE_DIRECTORY "${dir}")
        file(WRITE "${dir}/wind_probe.h" "\n")
        file(WRITE "${dir}/wind_probe.cpp" "#include \"wind_probe.h\"\n")
        execute_process(COMMAND "${CMAKE_CXX_COMPILER}" /nologo /showIncludes /Zs wind_probe.cpp
            WORKING_DIRECTORY "${dir}" RESULT_VARIABLE status OUTPUT_VARIABLE trace
            ERROR_VARIABLE trace ENCODING NONE)
        if(status EQUAL 0 AND trace MATCHES "(^|\n)([^\r\n]+[ \t])([A-Za-z]:[/\\\\]|[/\\\\][/\\\\])[^\r\n]*wind_probe[.]h(\r?\n|$)")
            set(prefix "${CMAKE_MATCH_2}")
            # CMake expects UTF-8 here and encodes the prefix for the console
            # when writing rules.ninja. Raw localized bytes can discard that file.
            file(WRITE "${dir}/prefix.txt" "${prefix}")
            file(STRINGS "${dir}/prefix.txt" utf8_prefix NO_HEX_CONVERSION ENCODING UTF-8)
            if(NOT "${prefix}" STREQUAL "${utf8_prefix}")
                execute_process(COMMAND "${CMAKE_COMMAND}" -E cat "${dir}/prefix.txt"
                    OUTPUT_VARIABLE prefix ENCODING AUTO COMMAND_ERROR_IS_FATAL ANY)
            endif()
            if(NOT "${prefix}" STREQUAL "${CMAKE_CL_SHOWINCLUDES_PREFIX}")
                set(CMAKE_CL_SHOWINCLUDES_PREFIX "${prefix}" PARENT_SCOPE)
                # A corrected prefix alone leaves stale zero-dependency records
                # valid. An explicit /showIncludes also changes Ninja's compile
                # command once, even on generators already passing the flag.
                add_compile_options("$<$<COMPILE_LANGUAGE:C,CXX>:/showIncludes>")
            endif()
        else()
            message(WARNING "MSVC /showIncludes probe failed. Keeping the CMake prefix. Check ninja -t deps.")
        endif()
    endfunction()
    wind_msvc_include_prefix()
endif()

set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_EXPORT_COMPILE_COMMANDS ON)
set(_host "@PLATFORM@")
set(_arch "@CPU@")
if(WIN32 AND _arch STREQUAL "auto" AND WINDAOT_BUILD_ARCH)
    set(_arch "${WINDAOT_BUILD_ARCH}")
endif()
if((_host STREQUAL "windows" AND NOT WIN32) OR (_host STREQUAL "linux" AND NOT CMAKE_SYSTEM_NAME STREQUAL "Linux"))
    message(FATAL_ERROR "Use the same target OS family as the original framework.")
endif()
if((_arch MATCHES "^(x86|arm32)$" AND NOT CMAKE_SIZEOF_VOID_P EQUAL 4)
   OR (_arch MATCHES "^(x64|arm64|ppc64|ppc64le|riscv64)$" AND NOT CMAKE_SIZEOF_VOID_P EQUAL 8))
    message(FATAL_ERROR "The selected compiler does not match the project's pointer width.")
endif()
if(_arch STREQUAL "ppc64" AND NOT CMAKE_CXX_BYTE_ORDER STREQUAL "BIG_ENDIAN")
    message(FATAL_ERROR "ppc64 requires a big-endian toolchain.")
elseif(NOT _arch MATCHES "^(auto|ppc64)$" AND NOT CMAKE_CXX_BYTE_ORDER STREQUAL "LITTLE_ENDIAN")
    message(FATAL_ERROR "The selected target requires little endian.")
endif()
if(NOT _arch STREQUAL "auto")
    include(CheckCXXSourceCompiles)
    if(_arch STREQUAL "x64")
        set(_match "(defined(_M_X64) || defined(__x86_64__)) && !defined(_M_ARM64) && !defined(_M_ARM64EC)")
    elseif(_arch STREQUAL "x86")
        set(_match "defined(_M_IX86) || defined(__i386__)")
    elseif(_arch STREQUAL "arm32")
        set(_match "defined(__arm__)")
    elseif(_arch STREQUAL "arm64")
        set(_match "(defined(_M_ARM64) || defined(__aarch64__)) && !defined(_M_X64) && !defined(_M_ARM64EC)")
    elseif(_arch STREQUAL "riscv64")
        set(_match "defined(__riscv) && __riscv_xlen == 64")
    else()
        set(_match "defined(__powerpc64__)")
    endif()
    # The same build directory may have probed a different requested CPU.
    unset(_cpu_ok CACHE)
    check_cxx_source_compiles("#if !(${_match})\n#error Wrong CPU\n#endif\nint main() { return 0; }" _cpu_ok)
    if(NOT _cpu_ok)
        message(FATAL_ERROR "Use a compiler for ${_arch}.")
    endif()
endif()

set(DN2CPP_APP_DIR "${CMAKE_CURRENT_SOURCE_DIR}/generated" CACHE PATH "" FORCE)
set(DN2CPP_APP_NAME program CACHE STRING "" FORCE)
set(DN2CPP_AOT_ONLY ON CACHE BOOL "" FORCE)
# The emitted IL and the native runtime must use the same globalization policy.
set(DN2CPP_INVARIANT_GLOBALIZATION @INVARIANT_GLOBALIZATION@ CACHE BOOL "" FORCE)
set(DN2CPP_PREDEFINED_CULTURES_ONLY @PREDEFINED_CULTURES_ONLY@ CACHE BOOL "" FORCE)
set(DN2CPP_USE_GC ON CACHE BOOL "" FORCE)
add_subdirectory(native/runtime)
set_target_properties(program PROPERTIES OUTPUT_NAME "@APP_NAME@"
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin")
if(MSVC)
    target_link_options(program PRIVATE "/MAP:${CMAKE_BINARY_DIR}/program.map")
    if(@GUI@)
        set_target_properties(program PROPERTIES WIN32_EXECUTABLE ON)
        target_link_options(program PRIVATE /ENTRY:wmainCRTStartup)
    endif()
endif()
@WIN_RESOURCES@
add_custom_target(app ALL
    COMMAND "${CMAKE_COMMAND}" -E copy_directory
        "${CMAKE_CURRENT_SOURCE_DIR}/runfiles" "$<TARGET_FILE_DIR:program>"
    DEPENDS program VERBATIM)
