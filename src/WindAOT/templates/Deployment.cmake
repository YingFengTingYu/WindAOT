# The export may pin a baseline. A native build may also select one for
# desktop projects that left it open. Never silently lower a pinned target.
if(DEFINED WINDAOT_MIN_OS AND NOT "${WINDAOT_MIN_OS}" STREQUAL "")
    if(NOT "${_requested_minimum}" STREQUAL "" AND NOT WINDAOT_MIN_OS STREQUAL _requested_minimum)
        message(FATAL_ERROR "The export targets ${_requested_minimum}, conflicting with WINDAOT_MIN_OS=${WINDAOT_MIN_OS}.")
    endif()
else()
    set(WINDAOT_MIN_OS "${_requested_minimum}")
endif()

if(_platform STREQUAL "android")
    # Read the caller's original cache entry as well as the effective API.
    # The NDK can silently raise e.g. riscv64 android-34 to android-35.
    if("$CACHE{ANDROID_PLATFORM}" MATCHES "^(android-)?([0-9]+)$")
        if(NOT "${CMAKE_MATCH_2}" STREQUAL "${WINDAOT_MIN_OS}")
            message(FATAL_ERROR "ANDROID_PLATFORM=$CACHE{ANDROID_PLATFORM} conflicts with the exported Android API ${WINDAOT_MIN_OS}.")
        endif()
    endif()
    if(NOT ANDROID_ABI STREQUAL _abi OR NOT CMAKE_CXX_COMPILER_ID STREQUAL "Clang"
       OR NOT ANDROID_STL STREQUAL "c++_static")
        message(FATAL_ERROR "Use Android NDK Clang with ANDROID_ABI=${_abi} and ANDROID_STL=c++_static.")
    endif()
    if(_legacy_android)
        include("${CMAKE_CURRENT_SOURCE_DIR}/AndroidLegacy.cmake")
    else()
        set(_ndk "${CMAKE_ANDROID_NDK}")
        if(NOT _ndk)
            set(_ndk "${ANDROID_NDK}")
        endif()
        file(STRINGS "${_ndk}/source.properties" _revision REGEX "^Pkg[.]Revision *= *[0-9]+")
        if(NOT _revision MATCHES "=[ ]*([0-9]+)" OR CMAKE_MATCH_1 LESS 27)
            message(FATAL_ERROR "Use an Android NDK r27 or newer for this project.")
        endif()
        file(READ "${_ndk}/meta/platforms.json" _platforms)
        string(JSON _min GET "${_platforms}" min)
        string(JSON _max GET "${_platforms}" max)
        if(WINDAOT_MIN_OS LESS _min OR WINDAOT_MIN_OS GREATER _max
           OR (DEFINED ANDROID_NATIVE_API_LEVEL AND NOT "${ANDROID_NATIVE_API_LEVEL}" STREQUAL "${WINDAOT_MIN_OS}"))
            message(FATAL_ERROR "API ${WINDAOT_MIN_OS} was requested. ${_revision} covers ${_min}..${_max} and selected ${ANDROID_NATIVE_API_LEVEL}. Set ANDROID_PLATFORM=android-${WINDAOT_MIN_OS} and avoid API aliases.")
        endif()
        if(_arch STREQUAL "arm32")
            set(_isa "defined(__arm__) && __ARM_ARCH == 7 && defined(__ARM_NEON) && !defined(__ARM_PCS_VFP)")
        elseif(_arch STREQUAL "arm64")
            set(_isa "defined(__aarch64__) && __ARM_ARCH == 8")
        elseif(_arch STREQUAL "x86")
            set(_isa "defined(__i386__) && defined(__SSSE3__) && !defined(__AVX__)")
        elseif(_arch STREQUAL "x64")
            set(_isa "defined(__x86_64__) && defined(__SSE4_2__) && defined(__POPCNT__) && !defined(__AVX__)")
        elseif(_arch STREQUAL "riscv64")
            # The NDK-wide API range includes levels that have no riscv64 CRT.
            # Avoid Clang's silent API promotion and a mismatched manifest.
            file(READ "${_ndk}/meta/abis.json" _abis)
            string(JSON _rv_min ERROR_VARIABLE _error GET "${_abis}" riscv64 min_os_version)
            if(_error OR WINDAOT_MIN_OS LESS 35 OR WINDAOT_MIN_OS LESS _rv_min)
                message(FATAL_ERROR "Use an NDK with the experimental riscv64 sysroot at API 35 or later (e.g. r27d).")
            endif()
            if(NOT EXISTS "${CMAKE_SYSROOT}/usr/lib/riscv64-linux-android/${WINDAOT_MIN_OS}/crtbegin_so.o")
                message(FATAL_ERROR "Missing riscv64 Android CRT for API ${WINDAOT_MIN_OS} in ${CMAKE_SYSROOT}.")
            endif()
            string(CONCAT _isa "defined(__riscv) && __riscv_xlen == 64 && defined(__riscv_float_abi_double)"
                " && defined(__riscv_m) && defined(__riscv_a) && defined(__riscv_f) && defined(__riscv_d)"
                " && defined(__riscv_c) && __riscv_v >= 1000000 && __riscv_v_min_vlen >= 128"
                " && __riscv_zba >= 1000000 && __riscv_zbb >= 1000000 && __riscv_zbs >= 1000000")
        else()
            message(FATAL_ERROR "Unknown Android architecture: ${_arch}")
        endif()
        include(CheckCXXSourceCompiles)
        unset(_android_ok CACHE)
        check_cxx_source_compiles("
            #include <sys/cdefs.h>
            #if !defined(__BIONIC__) || !defined(__ANDROID__) || __ANDROID_API__ != ${WINDAOT_MIN_OS} || !(${_isa})
            #error Wrong Bionic, API or instruction set target
            #endif
            int main() { return 0; }" _android_ok)
        if(NOT _android_ok)
            message(FATAL_ERROR "Expected Bionic targeting ${_abi} API ${WINDAOT_MIN_OS}. Check the NDK, ABI, API level and CPU flags.")
        endif()
        if(CMAKE_SIZEOF_VOID_P EQUAL 8)
            if(NOT ANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES)
                message(FATAL_ERROR "Enable ANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES for 64-bit Android.")
            endif()
            add_link_options("-Wl,-z,max-page-size=16384" "-Wl,-z,common-page-size=16384")
        endif()
        if(DN2CPP_RUNTIME_EXPORT)
            message(FATAL_ERROR "Build Android runtime sources with this ABI and API level.")
        endif()
        set(DN2CPP_SHARED ON CACHE BOOL "" FORCE)
        if("${_android_library}" STREQUAL "")
            add_compile_definitions(DN2CPP_ANDROID_JNI)
        endif()
    endif()
elseif(_platform STREQUAL "linux")
    if(NOT "${WINDAOT_MIN_OS}" STREQUAL "" AND NOT WINDAOT_MIN_OS MATCHES "^2[.](0|[1-9][0-9]*)$")
        message(FATAL_ERROR "Expected a glibc ABI version such as 2.17 for WINDAOT_MIN_OS.")
    endif()
elseif(_platform STREQUAL "windows" AND NOT "${WINDAOT_MIN_OS}" STREQUAL "")
    set(_nt_5.1 0x0501)
    set(_nt_5.2 0x0502)
    set(_nt_6.0 0x0600)
    set(_nt_6.1 0x0601)
    set(_nt_6.2 0x0602)
    set(_nt_6.3 0x0603)
    set(_nt_10.0 0x0A00)
    set(_pe_minimum "${WINDAOT_MIN_OS}")
    if(WIND_WINDOWS_MODEL)
        set(_pe_minimum "${WIND_WINDOWS_PE}")
    endif()
    set(_nt "${_nt_${_pe_minimum}}")
    if(NOT MSVC OR NOT _nt OR (NOT WIND_WINDOWS_MODEL AND _arch MATCHES "^arm(32|64)$" AND WINDAOT_MIN_OS VERSION_LESS 10.0)
       OR (_arch STREQUAL "x64" AND WINDAOT_MIN_OS VERSION_LESS 5.2))
        message(FATAL_ERROR "Unsupported Windows target ${_arch}, ${WINDAOT_MIN_OS}. Select a matching MSVC toolchain and OS version.")
    endif()
    add_compile_definitions(WINVER=${_nt} _WIN32_WINNT=${_nt})
    find_program(WINDAOT_DUMPBIN NAMES dumpbin REQUIRED)
endif()

# Called by the runtime subdirectory after declaring the native app target.
function(windaot_check_deployment target)
    set(_image_checks "")
    if(_platform STREQUAL "windows")
        if("${WINDAOT_MIN_OS}" STREQUAL "")
            return()
        endif()
        if(WIND_WINDOWS_MODEL)
            set(WINDAOT_MIN_OS "${WIND_WINDOWS_PE}")
            set(_image_checks "-DWINDAOT_WINDOWS_MODEL=${WIND_WINDOWS_MODEL}")
            set(_subsystem WINDOWS)
        elseif(WINDOWS_STORE)
            set(_image_checks "-DWINDAOT_APPCONTAINER=ON")
            set(_subsystem WINDOWS)
        elseif(_windows_gui)
            set(_subsystem WINDOWS)
        else()
            set(_subsystem CONSOLE)
        endif()
        target_link_options(${target} PRIVATE "/SUBSYSTEM:${_subsystem},${WINDAOT_MIN_OS}")
        if(_arch STREQUAL "arm32")
            target_link_options(${target} PRIVATE /MACHINE:ARM)
        endif()
        set(_script CheckWindows.cmake)
    else()
        if(_platform STREQUAL "linux" AND CMAKE_CXX_COMPILER_ID MATCHES "^(GNU|Clang)$")
            # WindAOT emits no stack trampolines. Some GNU sysroots (MIPS O32)
            # still default to an executable stack through their startup objects.
            target_link_options(${target} PRIVATE "LINKER:-z,noexecstack")
        elseif(_platform STREQUAL "android" AND WINDAOT_MIN_OS GREATER_EQUAL 23)
            # ART can dlclose a JNI library after Main returns. Finalizers,
            # workers and GC callbacks can still run in the process. Bionic
            # honors DF_1_NODELETE from Android M. Pin only the runtime DSO.
            get_target_property(_kind ${target} TYPE)
            if(_kind STREQUAL "SHARED_LIBRARY" OR _kind STREQUAL "MODULE_LIBRARY")
                target_link_options(${target} PRIVATE "LINKER:-z,nodelete")
                set(_image_checks "-DWINDAOT_REQUIRE_NODELETE=ON")
            endif()
        endif()
        set(_script CheckElf.cmake)
    endif()
    # A failed POST_BUILD can leave the linked image on disk. Ninja may
    # otherwise reuse it when link options revert to the last successful ones.
    set(_checked "${CMAKE_BINARY_DIR}/CMakeFiles/windaot-${target}-$<CONFIG>.verified")
    add_custom_command(TARGET ${target} PRE_LINK
        COMMAND "${CMAKE_COMMAND}" -E rm -f "${_checked}"
        VERBATIM)
    add_custom_command(TARGET ${target} POST_BUILD
        BYPRODUCTS "${_checked}"
        COMMAND "${CMAKE_COMMAND}" "-DWINDAOT_IMAGE=$<TARGET_FILE:${target}>"
            "-DWINDAOT_READELF=${CMAKE_READELF}" "-DWINDAOT_DUMPBIN=${WINDAOT_DUMPBIN}"
            "-DWINDAOT_PLATFORM=${_platform}" "-DWINDAOT_CPU=${_arch}" "-DWINDAOT_ABI=${_abi}"
            "-DLEGACY=${_legacy_android}" "-DWINDAOT_MIN_OS=${WINDAOT_MIN_OS}" ${_image_checks}
            -P "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/${_script}"
        COMMAND "${CMAKE_COMMAND}" -E touch "${_checked}"
        VERBATIM)
endfunction()
