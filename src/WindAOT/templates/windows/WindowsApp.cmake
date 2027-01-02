# This module is included only by exports with a native package entry point.
if(NOT MSVC OR NOT CMAKE_GENERATOR STREQUAL "Ninja" OR NOT CMAKE_BUILD_TYPE STREQUAL "Release")
    message(FATAL_ERROR "Use windows/build.py with Ninja and a release Store CRT.")
endif()
if(DN2CPP_RUNTIME_EXPORT)
    message(FATAL_ERROR "Build runtime sources with the selected Windows app model, SDK, Store CRT and minimum OS.")
endif()
if(WIND_WINDOWS_MODEL MATCHES "^phone")
    if(NOT WINDOWS_PHONE)
        message(FATAL_ERROR "Phone exports require the WindowsPhone toolchain.")
    endif()
elseif(NOT WINDOWS_STORE)
    message(FATAL_ERROR "Use CMAKE_SYSTEM_NAME=WindowsStore for this export.")
endif()
if(NOT "${WIND_SDK_VERSION}" STREQUAL "${WIND_WINDOWS_SDK}" OR
   (WIND_WINDOWS_TOOLSET AND NOT "${WIND_WINDOWS_TOOLSET}" STREQUAL "${WIND_TOOLSET}") OR
   NOT "${WIND_TARGET_ARCH}" STREQUAL "${_arch}" OR NOT IS_DIRECTORY "${WIND_WINDOWS_CRT}")
    message(FATAL_ERROR "Mismatched SDK, MSVC tools, Store CRT or CPU. Run windows/build.py.")
endif()
# Do not inherit CMake's desktop library list (or WindowsApp.lib on 8.x).
# The runtime links only the libraries belonging to the chosen API partition.
set(CMAKE_C_STANDARD_LIBRARIES "")
set(CMAKE_CXX_STANDARD_LIBRARIES "")
set(DN2CPP_USE_CURL OFF CACHE BOOL "" )
set(_windows_gui ON)
if(NOT WIND_WINDOWS_MODEL STREQUAL "uwp")
    if(WIND_TARGET_ARCH STREQUAL "arm32")
        if(NOT CMAKE_CXX_COMPILER_ID STREQUAL "MSVC" OR NOT CMAKE_CXX_COMPILER_ARCHITECTURE_ID MATCHES "^ARM(V7|32)?$")
            message(FATAL_ERROR "Windows ARM32 C++ exception handling requires a Microsoft ARM compiler.")
        endif()
        # 8.x wtypes.h uses the traditional MS preprocessor's /##/ idiom.
        add_compile_options("$<$<COMPILE_LANGUAGE:C>:/Zc:preprocessor->")
        # Statically linked image (no late-loaded TLS), VC11/12 unsized delete.
        add_compile_options("$<$<COMPILE_LANGUAGE:CXX>:/Zc:tlsGuards-;/Zc:sizedDealloc->")
    elseif(NOT CMAKE_CXX_COMPILER_ID STREQUAL "Clang")
        message(FATAL_ERROR "The historical x86 and x64 SDK configuration uses clang-cl.")
    endif()
    add_compile_definitions(DN2CPP_LEGACY_WINDOWS)
    # No compiler-rt runtime is linked into a historical AppX or XAP.
    set(DN2CPP_PORTABLE_WIDE ON CACHE BOOL "" FORCE)
    add_compile_options("/FI${CMAKE_CURRENT_LIST_DIR}/Legacy.h")
    # Preserve the actual CRT and SDK version macros. Select clang's native
    # char16_t language mode for the u"..." literals emitted by dn2cpp.
    if(WIND_WINDOWS_SDK STREQUAL "8.0")
        set(msc 1700)
        set(DN2CPP_USE_HIGHWAY OFF CACHE BOOL "" FORCE)
    else()
        set(msc 1800)
    endif()
    add_compile_definitions(WIND_CRT_VERSION=${msc} _HAS_CHAR16_T_LANGUAGE_SUPPORT=1)
    if(CMAKE_CXX_COMPILER_ID STREQUAL "Clang")
        add_compile_options("$<$<COMPILE_LANGUAGE:CXX>:-fms-compatibility-version=19.00;-U_MSC_VER;-D_MSC_VER=${msc}>")
    endif()
endif()
option(WIND_DIAGNOSTICS "Write Main result and stdout/stderr under LocalState" OFF)
option(WIND_DIRECT3D "Create a CoreWindow Direct3D 11 swap chain" OFF)
if(WIND_WINDOWS_MODEL STREQUAL "phone80")
    set(WIND_DIRECT3D ON)
    add_compile_definitions(WIND_PHONE80)
endif()

function(wind_windows_host target)
    set(host "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/WindowsHost.cpp"
             "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/WindowsRuntime.cpp"
             "${CMAKE_BINARY_DIR}/WindowsImports.cpp"
             "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/../WindowsBindings.cpp")
    # Keep file imports and the directory registry out of binaries
    # whose CoreLib closure does not need them.
    target_sources(dn2cpp_runtime PRIVATE
        "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/WindowsFiles.cpp"
        "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/WindowsDirectories.cpp")
    if(NOT WIND_WINDOWS_MODEL STREQUAL "uwp")
        list(APPEND host "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/LegacyCrt.cpp")
        target_sources(dn2cpp_runtime PRIVATE
            "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/LegacyFiles.cpp"
            "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/LegacyHash.cpp"
            "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/StoreHttp.cpp")
        target_sources(dn2cpp_runtime PRIVATE "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/LegacyDns.cpp")
        if(WIND_WINDOWS_MODEL STREQUAL "store" OR WIND_PHONE_STREAM_SOCKET)
            target_sources(dn2cpp_runtime PRIVATE "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/StoreTcp.cpp")
        endif()
        if(DN2CPP_CRYPTO_BACKEND STREQUAL "PORTABLE")
            target_compile_definitions(dn2cpp_runtime PRIVATE WIND_APP_PORTABLE_CRYPTO)
        endif()
        # Both the framework RNG and the Mbed TLS entropy callback use the
        # same OS provider. Keep the archive dependency one-way.
        set(random_target dn2cpp_runtime)
        if(TARGET dn2cpp_mbedtls)
            set(random_target dn2cpp_mbedtls)
        endif()
        set(random_source "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/LegacyRandom.cpp")
        target_sources(${random_target} PRIVATE "${random_source}")
        if(WIND_WINDOWS_MODEL STREQUAL "phone80")
            set_source_files_properties("${random_source}" TARGET_DIRECTORY ${random_target}
                PROPERTIES COMPILE_DEFINITIONS _CRT_RAND_S SKIP_PRECOMPILE_HEADERS ON)
        endif()
        if(WIND_WINDOWS_MODEL STREQUAL "store")
            set_property(SOURCE "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/WindowsHost.cpp" TARGET_DIRECTORY ${target}
                         APPEND PROPERTY COMPILE_DEFINITIONS WIND_STORE_VIEW)
        endif()
    else()
        # The app partition only acquired the full WinHTTP import surface
        # in SDK 20348. A newer build SDK cannot raise the minimum OS.
        if(WIND_WINDOWS_SDK VERSION_LESS "10.0.20348.0" OR _requested_minimum VERSION_LESS "10.0.20348.0")
            set(http WindowsWebHttp.cpp)
        else()
            set(http WindowsHttp.cpp)
        endif()
        # Keep HTTP in a separate archive member. Unused requests should
        # not add imports to small windows or DLL-only packages.
        target_sources(dn2cpp_runtime PRIVATE "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/${http}")
    endif()
    if(WIND_DIRECT3D)
        if(NOT EXISTS "${WIND_FXC}")
            message(FATAL_ERROR "Select the SDK shader compiler with windows/build.py.")
        endif()
        set(shader "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/Frame.hlsl")
        set(headers "${CMAKE_CURRENT_BINARY_DIR}/shaders")
        set(vs "${headers}/WindVertex.h")
        set(ps "${headers}/WindPixel.h")
        add_custom_command(OUTPUT "${vs}" "${ps}"
            COMMAND "${CMAKE_COMMAND}" -E make_directory "${headers}"
            COMMAND "${WIND_FXC}" /nologo /T vs_4_0_level_9_3 /E vertexMain /Vn wind_vs /Fh "${vs}" "${shader}"
            COMMAND "${WIND_FXC}" /nologo /T ps_4_0_level_9_3 /E pixelMain /Vn wind_ps /Fh "${ps}" "${shader}"
            DEPENDS "${shader}" "${WIND_FXC}" VERBATIM)
        add_custom_target(wind_frame_shaders DEPENDS "${vs}" "${ps}")
        add_dependencies(${target} wind_frame_shaders)
        target_include_directories(${target} PRIVATE "${headers}")
        list(APPEND host "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/Direct3D.cpp")
        target_compile_definitions(${target} PRIVATE WIND_DIRECT3D)
        if(NOT WIND_WINDOWS_MODEL STREQUAL "uwp")
            target_link_libraries(${target} PRIVATE d3d11 dxgi)
        endif()
    endif()
    if(WIND_DIAGNOSTICS)
        target_compile_definitions(${target} PRIVATE WIND_DIAGNOSTICS)
    endif()
    if(WIND_MANAGED_VIEW)
        target_compile_definitions(${target} PRIVATE WIND_MANAGED_VIEW)
    endif()
    target_sources(${target} PRIVATE ${host})
    set_source_files_properties(${host} TARGET_DIRECTORY ${target} PROPERTIES SKIP_PRECOMPILE_HEADERS ON)
endfunction()
