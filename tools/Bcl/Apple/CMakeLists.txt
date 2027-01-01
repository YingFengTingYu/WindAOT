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
include("${CLR_ENG_NATIVE_DIR}/configurecompiler.cmake")
set(CMAKE_OSX_DEPLOYMENT_TARGET "${_minimum}")
add_compile_options(-Werror=unguarded-availability)

set(STATIC_LIBS_ONLY ON)
add_subdirectory("${CLR_SRC_NATIVE_DIR}/minipal" minipal)
add_subdirectory("${CLR_SRC_NATIVE_DIR}/libs" libs)

# Apple's Intel ABI packs gss_OID_desc with its pointer at offset four.
# A static descriptor in pal_gssapi.c requires an unaligned dyld rebase,
# even when Clang promotes a local initializer into constant data. Apple's
# GSS framework exports the same Kerberos principal name OID. Use that
# storage in an out-of-tree copy, leaving the pinned input untouched.
if(CMAKE_OSX_ARCHITECTURES STREQUAL "x86_64")
    set(_gss System.Net.Security.Native-Static)
    get_target_property(_dir ${_gss} SOURCE_DIR)
    set(_input "${_dir}/pal_gssapi.c")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_input}")
    file(READ "${_input}" _src)
    set(_oid gss_krb5_nt_principal_name_desc)
    if(NOT _src MATCHES "static gss_OID_desc ${_oid} =" OR NOT _src MATCHES "&${_oid}, outputName")
        message(FATAL_ERROR "Recheck the Apple GSS principal OID against the pinned .NET source.")
    endif()
    string(REGEX REPLACE "static gss_OID_desc ${_oid} =[^;]+;" "" _src "${_src}")
    string(REPLACE "&${_oid}, outputName" "GSS_KRB5_NT_PRINCIPAL_NAME, outputName" _src "${_src}")
    set(_apple_gss "${CMAKE_CURRENT_BINARY_DIR}/pal_gssapi_apple.c")
    file(WRITE "${_apple_gss}" "${_src}")
    set_source_files_properties("${_input}" TARGET_DIRECTORY ${_gss} PROPERTIES HEADER_FILE_ONLY TRUE)
    target_include_directories(${_gss} PRIVATE "${_dir}")
    target_sources(${_gss} PRIVATE "${_apple_gss}")
endif()
