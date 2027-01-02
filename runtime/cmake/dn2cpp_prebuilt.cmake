# dn2cpp_prebuilt.cmake — the toolchain bundle's prebuilt runtime.
#
# A bundle may carry <root>/prebuilt/<axis>/: the runtime archives plus the
# dn2cpp-targets.cmake that names them, so an export imports the runtime instead
# of configuring and compiling it (mostly saving the vendored curl's configure —
# see docs/EDITOR-EXPORT-DESIGN.md §4).
#
# One directory per AXIS — the host's, the three iOS slots an iOS export
# configures on a macOS host, and Android and Web on a packaging host carrying
# their cross toolchain. The axis directory's NAME is documentation only: the
# selection below reads every key.txt and takes the one describing this
# configure, because a name is a second expression for the axis and drifts.
#
# The key is defined ONCE and both sides read it here: dist/package-toolchain.sh
# asks for it with DN2CPP_EMIT_PREBUILT_KEY, the discovery below compares against
# what it wrote. A second expression would drift, and the drift is fail-open — an
# archive from another toolchain accepted, failing at link with no cause attached.

# _dn2cpp_key_path OUT VALUE — a path INSIDE the bundle is recorded relative to
# its root, because an absolute one pins the key to the machine that packaged it
# and every consumer elsewhere refuses the archives. Both sides are resolved
# first: a configure reached through a symlink (a macOS .app's
# Contents/MacOS/GodotSharp) spells the root differently and an unresolved
# comparison silently finds nothing under it. A path outside stays absolute —
# it identifies a toolchain the bundle does not carry.
function(_dn2cpp_key_path out value)
    set(${out} "${value}" PARENT_SCOPE)
    if(NOT DN2CPP_ROOT OR NOT EXISTS "${value}")
        return()
    endif()
    file(REAL_PATH "${value}" real)
    file(REAL_PATH "${DN2CPP_ROOT}" root)
    cmake_path(IS_PREFIX root "${real}" NORMALIZE under)
    if(under)
        cmake_path(RELATIVE_PATH real BASE_DIRECTORY "${root}" OUTPUT_VARIABLE rel)
        set(${out} "\${DN2CPP_ROOT}/${rel}" PARENT_SCOPE)
    endif()
endfunction()

# dn2cpp_prebuilt_key OUT — everything that changes the archives' bytes: the
# toolchain that compiled them and every option that reaches a runtime target.
# The make program is NOT one of those, and keying on it would make every bundle
# refuse its own byte-identical archives the moment the cmake pin moved; what the
# cmake-derived terms below need is that both sides run ONE cmake, which
# dist/package-toolchain.sh §3c arranges by building through the staged pair.
function(dn2cpp_prebuilt_key out)
    set(k "")
    foreach(v IN ITEMS
            CMAKE_SYSTEM_NAME CMAKE_SYSTEM_PROCESSOR CMAKE_SIZEOF_VOID_P
            CMAKE_CXX_COMPILER_ID CMAKE_CXX_COMPILER_VERSION
            CMAKE_C_COMPILER_ID CMAKE_C_COMPILER_VERSION
            CMAKE_OSX_SYSROOT CMAKE_OSX_ARCHITECTURES CMAKE_OSX_DEPLOYMENT_TARGET
            CMAKE_ANDROID_ARCH_ABI CMAKE_ANDROID_API CMAKE_ANDROID_NDK
            # CMAKE_ANDROID_API is EMPTY under the NDK's own toolchain file (it is
            # CMake's built-in Android support that fills it), so the API level
            # reaches the key only through ANDROID_PLATFORM. EMSCRIPTEN_VERSION is
            # what identifies a Web axis's emsdk: relativizing the toolchain path
            # of a bundled one leaves the LLVM major as the only other trace of it.
            ANDROID_PLATFORM CMAKE_TOOLCHAIN_FILE
            EMSCRIPTEN EMSCRIPTEN_VERSION
            DN2CPP_USE_GC DN2CPP_GC_BACKEND DN2CPP_USE_ZLIB DN2CPP_USE_BROTLI DN2CPP_USE_ZSTD DN2CPP_USE_CURL
            DN2CPP_USE_HIGHWAY DN2CPP_HIGHWAY_ARCH
            DN2CPP_GODOT DN2CPP_DOTNET_MODULE
            DN2CPP_HIDDEN_VISIBILITY DN2CPP_PAL_REFERENCE DN2CPP_MAX_STACK_FRAME
            DN2CPP_NULL_CHECKS DN2CPP_ARITH_CHECKS)
        set(val "${${v}}")
        if(v STREQUAL "CMAKE_TOOLCHAIN_FILE" OR v STREQUAL "CMAKE_ANDROID_NDK")
            _dn2cpp_key_path(val "${val}")
        endif()
        string(APPEND k "${v}=${val}\n")
    endforeach()
    if(MSVC AND NOT WINDOWS_STORE AND NOT WIND_WINDOWS_MODEL)
        string(APPEND k "WINDAOT_MIN_OS=${WINDAOT_MIN_OS}\nCMAKE_MSVC_RUNTIME_LIBRARY=${CMAKE_MSVC_RUNTIME_LIBRARY}\n")
        if(_dn2cpp_win32_dll_tls)
            string(APPEND k "DN2CPP_WIN32_DLL_TLS=1\n")
        endif()
    endif()
    # Preserve existing glibc cache keys; non-glibc exports must never reuse them.
    if(DN2CPP_LINUX_LIBC MATCHES "^(musl|bionic)$")
        string(APPEND k "DN2CPP_LINUX_LIBC=${DN2CPP_LINUX_LIBC}\n")
    endif()
    if(EMSCRIPTEN)
        # The archive also exports the SIMD flags inherited by generated game code.
        if(DN2CPP_WASM_SIMD)
            string(APPEND k "DN2CPP_WASM_SIMD=ON\n")
        else()
            string(APPEND k "DN2CPP_WASM_SIMD=OFF\n")
        endif()
    endif()
    set(${out} "${k}" PARENT_SCOPE)
endfunction()

if(DN2CPP_EMIT_PREBUILT_KEY)
    dn2cpp_prebuilt_key(_dn2cpp_key)
    file(WRITE "${DN2CPP_EMIT_PREBUILT_KEY}" "${_dn2cpp_key}")
endif()

# Explicit imports bypass the bundle key. AUTO inherits the imported
# libraries, but an explicit choice must agree with what was built.
function(dn2cpp_check_imported_libraries)
    foreach(library IN ITEMS CURL ZLIB BROTLI ZSTD)
        set(name DN2CPP_USE_${library})
        if(_requested_${library} STREQUAL "AUTO")
            continue()
        endif()
        if(DEFINED CACHE{${name}})
            # Old runtime option() defaults and the Apple framework HTTP
            # default were cached as booleans without an explicit request.
            # A new -D replaces the old cache help and is authoritative.
            get_property(help CACHE ${name} PROPERTY HELPSTRING)
            if((${name} AND help MATCHES "^Compile and link the vendored ")
               OR (library STREQUAL "CURL" AND NOT ${name} AND help STREQUAL "Optional portable HTTP transport"))
                continue()
            endif()
        endif()
        if(library STREQUAL "CURL")
            set(target dn2cpp::libcurl_static)
        else()
            string(TOLOWER "dn2cpp::dn2cpp_${library}" target)
        endif()
        if((${name} AND NOT TARGET ${target}) OR (NOT ${name} AND TARGET ${target}))
            message(FATAL_ERROR "Imported runtime conflicts with ${name}=${${name}}. Build a matching runtime or use ${name}=AUTO.")
        endif()
    endforeach()
endfunction()

# An explicit runtime export bypasses the bundle key and source stamp. The app
# includes its own copy of these public layouts before the imported headers.
# Capture what the producer saw, not a path back to its mutable source tree.
function(_dn2cpp_runtime_headers out core)
    set(key "")
    # The CPU feature mask is shared by generated ISA checks and the detector.
    # Generated fields and the runtime must also agree on the TLS slot layout.
    foreach(header IN ITEMS dn2cpp_core.h dn2cpp_metadata.h dn2cpp_cpu_features.h dn2cpp_thread_local.h)
        set(path "${core}/${header}")
        if(ARGV2 STREQUAL "LEGACY" AND NOT EXISTS "${path}")
            continue()
        endif()
        set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${path}")
        file(READ "${path}" text) # Text mode normalizes CRLF to LF.
        string(SHA256 digest "${text}")
        list(APPEND key "${header}=${digest}")
    endforeach()
    set(${out} "${key}" PARENT_SCOPE)
endfunction()

# Cross toolchains may put the host in CMAKE_SYSTEM_PROCESSOR. Prefer an
# explicit target (notably ARM64 cl.exe with Ninja), and accept individual
# slices of a universal Apple archive.
function(_dn2cpp_runtime_targets out)
    if(APPLE AND CMAKE_OSX_ARCHITECTURES)
        set(cpus ${CMAKE_OSX_ARCHITECTURES})
    elseif(CMAKE_CXX_COMPILER_ARCHITECTURE_ID)
        set(cpus "${CMAKE_CXX_COMPILER_ARCHITECTURE_ID}")
    elseif(CMAKE_CXX_COMPILER_TARGET)
        string(REGEX REPLACE "-.*" "" cpus "${CMAKE_CXX_COMPILER_TARGET}")
    else()
        set(cpus "${CMAKE_SYSTEM_PROCESSOR}")
    endif()
    if(NOT cpus)
        set(cpus unknown)
    endif()
    set(abis "")
    foreach(cpu IN LISTS cpus)
        string(TOLOWER "${cpu}" cpu)
        if(cpu MATCHES "^(amd64|x86_64|x64|x86|i[3-6]86|win32)$")
            set(cpu x86)
            if(CMAKE_SIZEOF_VOID_P EQUAL 8)
                set(cpu x64)
            endif()
        elseif(cpu STREQUAL "aarch64")
            set(cpu arm64)
        elseif(cpu MATCHES "^powerpc64")
            string(REPLACE powerpc ppc cpu "${cpu}")
        endif()
        set(slice "${CMAKE_SYSTEM_NAME}/${cpu}/${CMAKE_SIZEOF_VOID_P}/${CMAKE_CXX_BYTE_ORDER}")
        if(APPLE AND WINDAOT_LOCKED_APPLE_PAL)
            # CMAKE_SYSTEM_NAME is iOS for both device and simulator ARM64.
            # A different SDK or deployment target can also change which
            # availability-guarded imports the compiler emits.
            string(APPEND slice "/${_wind_sdkName}${_wind_sdk_version}/${CMAKE_OSX_DEPLOYMENT_TARGET}")
        endif()
        list(APPEND abis "${slice}")
    endforeach()
    set(${out} "${abis}" PARENT_SCOPE)
endfunction()

function(dn2cpp_runtime_abi target)
    _dn2cpp_runtime_headers(headers "${DN2CPP_ROOT}/runtime/core")
    _dn2cpp_runtime_targets(abi)
    get_target_property(imported ${target} IMPORTED)
    if(CMAKE_SYSTEM_NAME STREQUAL "Linux" AND DN2CPP_LINUX_LIBC)
        # CPU/layout metadata alone cannot distinguish Linux C libraries.
        # Older explicit exports were supported only on glibc.
        if(imported)
            get_property(_libc TARGET ${target} PROPERTY DN2CPP_RUNTIME_LIBC)
            if((NOT _libc AND DN2CPP_LINUX_LIBC MATCHES "^(musl|bionic)$") OR
               (_libc AND NOT _libc STREQUAL DN2CPP_LINUX_LIBC))
                message(FATAL_ERROR "Imported runtime libc '${_libc}' does not match ${DN2CPP_LINUX_LIBC}.")
            endif()
        else()
            set_property(TARGET ${target} PROPERTY DN2CPP_RUNTIME_LIBC "${DN2CPP_LINUX_LIBC}")
            set_property(TARGET ${target} APPEND PROPERTY EXPORT_PROPERTIES DN2CPP_RUNTIME_LIBC)
        endif()
    endif()
    if(NOT imported)
        set_target_properties(${target} PROPERTIES
            DN2CPP_RUNTIME_ABI "${abi}" DN2CPP_RUNTIME_HEADERS "${headers}")
        set_property(TARGET ${target} APPEND PROPERTY EXPORT_PROPERTIES
            DN2CPP_RUNTIME_ABI DN2CPP_RUNTIME_HEADERS)
        return()
    endif()

    set(hint "Build a matching runtime or omit DN2CPP_RUNTIME_EXPORT.")
    get_property(recorded TARGET ${target} PROPERTY DN2CPP_RUNTIME_ABI)
    if(APPLE AND WINDAOT_LOCKED_APPLE_PAL AND NOT recorded)
        message(FATAL_ERROR "Imported runtime lacks Apple SDK and deployment metadata. ${hint}")
    endif()
    foreach(slice IN LISTS abi)
        if(recorded AND NOT slice IN_LIST recorded)
            message(FATAL_ERROR "Imported runtime target ABI ${recorded} does not support ${slice}. ${hint}")
        endif()
    endforeach()

    get_property(manifest TARGET ${target} PROPERTY DN2CPP_RUNTIME_HEADERS)
    if(manifest)
        set(required "${headers}")
        set(available "${manifest}")
    else()
        set(required "")
        set(available "${headers}")
        # Old exports carry an include directory. Compare all available headers
        # but don't claim that the archive was built from their current contents.
        get_target_property(includes ${target} INTERFACE_INCLUDE_DIRECTORIES)
        foreach(dir IN LISTS includes)
            if(EXISTS "${dir}/dn2cpp_core.h")
                _dn2cpp_runtime_headers(required "${dir}" LEGACY)
                break()
            endif()
        endforeach()
    endif()
    foreach(item IN LISTS required)
        if(NOT item IN_LIST available)
            string(REGEX REPLACE "=.*" "" header "${item}")
            message(FATAL_ERROR "Imported runtime header ${header} differs from this application. ${hint}")
        endif()
    endforeach()
    if(NOT recorded OR NOT manifest)
        message(WARNING "Legacy DN2CPP_RUNTIME_EXPORT lacks a build-time ABI record. Rebuild the runtime to verify compatibility.")
    endif()
endfunction()

# dn2cpp_use_prebuilt_runtime — point DN2CPP_RUNTIME_EXPORT at the bundle's
# prebuilt when it describes this configure, and say which way it went either
# way: a silent fallback reads as "the bundle shipped no prebuilt".
#
# Refusing is always safe — it is what every build did before there was one — so
# every uncertainty resolves that way. The stamp pairs the archives with the
# sources beside them: `--install-into` overwrites a bundle without deleting what
# the new one dropped, so a stale prebuilt/ can outlive the runtime/ it was cut
# from, and that is the one mismatch the toolchain key cannot see.
function(dn2cpp_use_prebuilt_runtime out_export)
    set(${out_export} "" PARENT_SCOPE)
    if(DN2CPP_NO_PREBUILT)
        return()
    endif()
    file(GLOB axes LIST_DIRECTORIES true "${DN2CPP_ROOT}/prebuilt/*")
    if(NOT axes)
        return()
    endif()
    if(NOT EXISTS "${DN2CPP_ROOT}/runtime/dn2cpp-source-stamp.txt")
        message(STATUS "dn2cpp: prebuilt runtime ignored (incomplete: no source stamp)")
        return()
    endif()
    file(READ "${DN2CPP_ROOT}/runtime/dn2cpp-source-stamp.txt" stamp)
    string(STRIP "${stamp}" stamp)
    dn2cpp_prebuilt_key(want)
    string(APPEND want "SOURCE_STAMP=${stamp}\n")
    set(carried "")
    foreach(dir IN LISTS axes)
        if(NOT IS_DIRECTORY "${dir}")
            continue()
        endif()
        get_filename_component(axis "${dir}" NAME)
        if(NOT EXISTS "${dir}/key.txt" OR NOT EXISTS "${dir}/dn2cpp-targets.cmake")
            message(STATUS "dn2cpp: prebuilt runtime '${axis}' ignored (incomplete: no key.txt or no dn2cpp-targets.cmake)")
            continue()
        endif()
        list(APPEND carried "${axis}")
        file(READ "${dir}/key.txt" recorded)
        if(recorded STREQUAL want)
            message(STATUS "dn2cpp: using the prebuilt runtime at ${dir}")
            set(${out_export} "${dir}/dn2cpp-targets.cmake" PARENT_SCOPE)
            return()
        endif()
    endforeach()
    if(carried)
        list(JOIN carried ", " carried)
        message(STATUS "dn2cpp: prebuilt runtime ignored (none of ${carried} was built for this toolchain or this source tree); building from source")
    endif()
endfunction()
