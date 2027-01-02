cmake_minimum_required(VERSION 3.26)
project(WindAOTApplePAL C)

if(NOT APPLE OR NOT CMAKE_OSX_DEPLOYMENT_TARGET OR NOT WINDAOT_RUNTIME)
    message(FATAL_ERROR "Use tools/Bcl/Apple/build.py with an Apple SDK and deployment target.")
endif()

# The upstream standalone LibsNative project loads these same two files.
# configurecompiler.cmake sets Microsoft's shipping macOS minimum to 14.0.
# Restore the requested minimum before the PAL feature probes, Clang and
# Swift compilation, without editing any sources from the pinned archive.
set(_minimum "${CMAKE_OSX_DEPLOYMENT_TARGET}")
include("${WINDAOT_RUNTIME}/eng/native/configurepaths.cmake")
if(CMAKE_SYSTEM_NAME MATCHES "^(visionOS|watchOS)$")
    # These systems are not enumerated by the pinned CoreCLR compiler.
    include(mobile.cmake)
else()
    include("${CLR_ENG_NATIVE_DIR}/configurecompiler.cmake")
endif()
set(CMAKE_OSX_DEPLOYMENT_TARGET "${_minimum}")
if(CLR_CMAKE_HOST_MACCATALYST)
    # The upstream flags hardcode Microsoft's shipping deployment. Replace
    # just that triple in both probes and the eventual C / Swift build.
    get_directory_property(_links LINK_OPTIONS)
    foreach(_flags CMAKE_C_FLAGS _links)
        string(REPLACE "${CLR_CMAKE_MACCATALYST_COMPILER_TARGET}" "${WINDAOT_TRIPLE}"
            ${_flags} "${${_flags}}")
    endforeach()
    set_property(DIRECTORY PROPERTY LINK_OPTIONS "${_links}")
    set(CLR_CMAKE_MACCATALYST_COMPILER_TARGET "${WINDAOT_TRIPLE}")
endif()
add_compile_options(-Werror=unguarded-availability)

set(STATIC_LIBS_ONLY ON)
if(CLR_CMAKE_TARGET_APPLE_MOBILE)
    # Some mobile SDKs declare fork even when the kernel blocks it. Upstream
    # unset(HAVE_FORK) can expose a successful cached symbol probe again.
    set(HAVE_FORK 0 CACHE INTERNAL "Apple mobile PAL does not use fork" FORCE)
endif()
add_subdirectory("${CLR_SRC_NATIVE_DIR}/minipal" minipal)
add_subdirectory("${CLR_SRC_NATIVE_DIR}/libs" libs)

function(wind_pal_source_copy target original text)
    get_filename_component(_dir "${original}" DIRECTORY)
    get_filename_component(_name "${original}" NAME)
    set(_copy "${CMAKE_CURRENT_BINARY_DIR}/${_name}")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${original}")
    file(WRITE "${_copy}" "${text}")
    set_source_files_properties("${original}" TARGET_DIRECTORY ${target} PROPERTIES HEADER_FILE_ONLY TRUE)
    target_include_directories(${target} PRIVATE "${_dir}")
    target_sources(${target} PRIVATE "${_copy}")
endfunction()

# The 11.0.1 product BCL added a GSS name attribute query after the
# standalone runtime snapshot. Keep the desktop resolver in sync with
# direct static imports. Neither tvOS nor watchOS builds a GSS PAL.
if(TARGET System.Net.Security.Native-Static)
    set(_gss System.Net.Security.Native-Static)
    get_target_property(_dir ${_gss} SOURCE_DIR)
    target_include_directories(${_gss} PRIVATE "${_dir}" "${CMAKE_CURRENT_LIST_DIR}")
    target_sources(${_gss} PRIVATE gss_name_attribute.c)
    if(NOT CLR_CMAKE_TARGET_APPLE_MOBILE)
        set(_input "${_dir}/entrypoints.c")
        file(READ "${_input}" _src)
        set(_user "DllImportEntry(NetSecurityNative_GetUser)")
        if(NOT _src MATCHES "DllImportEntry\\(NetSecurityNative_GetUser\\)" OR _src MATCHES "GetNameAttribute")
            message(FATAL_ERROR "Recheck the GSS resolver against the pinned .NET source.")
        endif()
        string(REPLACE "${_user}"
            "DllImportEntry(NetSecurityNative_GetNameAttribute)\n    DllImportEntry(NetSecurityNative_IsGetNameAttributeSupported)\n    ${_user}"
            _src "${_src}")
        wind_pal_source_copy(${_gss} "${_input}" "#include \"gss_name_attribute.h\"\n${_src}")
    endif()
endif()

# Apple's Intel ABI packs gss_OID_desc with its pointer at offset four.
# A static descriptor in pal_gssapi.c requires an unaligned dyld rebase,
# even when Clang promotes a local initializer into constant data. Apple's
# GSS framework exports the same Kerberos principal name OID. Use that
# storage in an out-of-tree copy, leaving the pinned input untouched.
if(CMAKE_OSX_ARCHITECTURES STREQUAL "x86_64" AND TARGET System.Net.Security.Native-Static)
    set(_input "${_dir}/pal_gssapi.c")
    file(READ "${_input}" _src)
    set(_oid gss_krb5_nt_principal_name_desc)
    if(NOT _src MATCHES "static gss_OID_desc ${_oid} =" OR NOT _src MATCHES "&${_oid}, outputName")
        message(FATAL_ERROR "Recheck the Apple GSS principal OID against the pinned .NET source.")
    endif()
    string(REGEX REPLACE "static gss_OID_desc ${_oid} =[^;]+;" "" _src "${_src}")
    string(REPLACE "&${_oid}, outputName" "GSS_KRB5_NT_PRINCIPAL_NAME, outputName" _src "${_src}")
    wind_pal_source_copy(${_gss} "${_input}" "${_src}")
endif()

# The PAL contract takes an int64_t index on all targets. CFIndex is only
# 32 bits on arm64_32. Reject an out-of-range index before narrowing it.
if(CMAKE_OSX_ARCHITECTURES STREQUAL "arm64_32")
    set(_crypto System.Security.Cryptography.Native.Apple-Static)
    get_target_property(_dir ${_crypto} SOURCE_DIR)
    set(_input "${_dir}/pal_x509chain.c")
    file(READ "${_input}" _src)
    foreach(_item chain details)
        if(NOT _src MATCHES "${_item} == NULL \\|\\| index < 0" OR NOT _src MATCHES "${_item}, index\\)")
            message(FATAL_ERROR "Recheck CFIndex conversions against the pinned .NET source.")
        endif()
        string(REPLACE "${_item} == NULL || index < 0"
            "${_item} == NULL || index < 0 || index > INT32_MAX" _src "${_src}")
        string(REPLACE "${_item}, index)" "${_item}, (CFIndex)index)" _src "${_src}")
    endforeach()
    wind_pal_source_copy(${_crypto} "${_input}" "${_src}")
endif()
