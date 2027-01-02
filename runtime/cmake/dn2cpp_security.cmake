# Match CryptoPolicy.TlsRoute for standalone runtime builds as well as
# WindAOT exports. Exports have already pinned both cache entries to the IL.
function(dn2cpp_configure_security)
    # CMake 3.20 may clear a parent's normal variable while creating or
    # typing a cache entry. Read both selections before their cache writes.
    if(NOT DEFINED DN2CPP_CRYPTO_BACKEND)
        set(DN2CPP_CRYPTO_BACKEND AUTO)
    endif()
    string(TOUPPER "${DN2CPP_CRYPTO_BACKEND}" backend)
    set(DN2CPP_CRYPTO_BACKEND "${backend}" CACHE STRING "Linux crypto provider: AUTO, OPENSSL, PORTABLE or DISABLED")
    set_property(CACHE DN2CPP_CRYPTO_BACKEND PROPERTY STRINGS AUTO OPENSSL PORTABLE DISABLED)
    if(NOT backend MATCHES "^(AUTO|OPENSSL|PORTABLE|DISABLED)$")
        message(FATAL_ERROR "Unknown DN2CPP_CRYPTO_BACKEND: ${backend}")
    endif()
    if(NOT backend STREQUAL "AUTO")
        if(NOT CMAKE_SYSTEM_NAME STREQUAL "Linux")
            message(FATAL_ERROR "Explicit DN2CPP_CRYPTO_BACKEND is currently supported only on Linux.")
        endif()
        if(DN2CPP_OPENSSL_PAL)
            message(FATAL_ERROR "Explicit crypto backend cannot be mixed with DN2CPP_OPENSSL_PAL (static AUTO provider).")
        endif()
    endif()

    # First allowed value is the default. Portable primitives alone do not
    # opt into managed TLS. Their independent curl transport still has HTTPS.
    if(backend STREQUAL "AUTO")
        if(WINDOWS_STORE OR WIND_WINDOWS_MODEL)
            set(providers DISABLED)
        elseif(WIN32 OR ANDROID OR APPLE)
            set(providers SYSTEM MBEDTLS DISABLED)
        else()
            set(providers SYSTEM DISABLED)
        endif()
    elseif(backend STREQUAL "OPENSSL")
        set(providers OPENSSL DISABLED)
    elseif(backend STREQUAL "PORTABLE")
        set(providers UNAVAILABLE MBEDTLS DISABLED)
    else()
        set(providers DISABLED)
    endif()
    if(NOT DEFINED DN2CPP_TLS_PROVIDER)
        list(GET providers 0 DN2CPP_TLS_PROVIDER)
    endif()
    string(TOUPPER "${DN2CPP_TLS_PROVIDER}" tls)
    set(DN2CPP_TLS_PROVIDER "${tls}" CACHE STRING "Managed certificate-chain and TLS provider")
    set_property(CACHE DN2CPP_TLS_PROVIDER PROPERTY STRINGS ${providers})
    if(NOT tls IN_LIST providers)
        list(JOIN providers ", " choices)
        message(FATAL_ERROR "Unsupported DN2CPP_TLS_PROVIDER=${tls} with DN2CPP_CRYPTO_BACKEND=${backend} on ${CMAKE_SYSTEM_NAME}. Choose ${choices}.")
    endif()

    # The vendored curl transport cannot switch to the dynamic OpenSSL PAL.
    # Keep plain HTTP for that case and for explicitly disabled TLS.
    if(tls STREQUAL "DISABLED" OR backend STREQUAL "OPENSSL")
        set(_dn2cpp_curl_tls OFF PARENT_SCOPE)
    else()
        set(_dn2cpp_curl_tls ON PARENT_SCOPE)
    endif()
    set(DN2CPP_CRYPTO_BACKEND "${backend}" PARENT_SCOPE)
    set(DN2CPP_TLS_PROVIDER "${tls}" PARENT_SCOPE)
endfunction()

# Older SDKs omit clock_gettime. Later ones can declare it even when the
# deployment target cannot call it. Probe with the selected sysroot and ABI.
function(dn2cpp_apple_check_monotonic_clock)
    include(CheckCSourceCompiles)
    include(CMakePushCheckState)
    cmake_push_check_state(RESET)
    set(CMAKE_REQUIRED_FLAGS "-Werror=unguarded-availability")
    check_c_source_compiles("#include <time.h>
        int main(void) { struct timespec t; return clock_gettime(CLOCK_MONOTONIC, &t); }"
        DN2CPP_APPLE_HAS_MONOTONIC_CLOCK)
    cmake_pop_check_state()
endfunction()

# Probe with the real CPU and deployment target. The same SDK can have
# TLV support on ARM64 but not ARMv7. Standalone PAL tests need this too.
function(dn2cpp_apple_check_thread_local)
    include(CheckCXXSourceCompiles)
    check_cxx_source_compiles("static thread_local int value;
        int main() { return ++value; }" DN2CPP_HAS_APPLE_THREAD_LOCAL)
endfunction()

function(dn2cpp_apple_mbed_platform target)
    dn2cpp_apple_check_monotonic_clock()
    if(NOT DN2CPP_APPLE_HAS_MONOTONIC_CLOCK)
        target_sources(${target} PRIVATE "${DN2CPP_ROOT}/runtime/core/platform/apple/dn2cpp_apple_mbed_clock.c")
        target_compile_definitions(${target} PUBLIC MBEDTLS_PLATFORM_MS_TIME_ALT)
    endif()
    # Sandboxed applications need no device-file access for entropy. This
    # also applies when only curl uses Mbed TLS and managed TLS is system.
    target_sources(${target} PRIVATE
        "${DN2CPP_ROOT}/runtime/core/platform/apple/dn2cpp_apple_entropy.c")
    target_compile_definitions(${target} PUBLIC
        MBEDTLS_NO_PLATFORM_ENTROPY MBEDTLS_ENTROPY_HARDWARE_ALT)
    target_link_libraries(${target} PUBLIC "-framework Security")
endfunction()

# One vendored Mbed TLS configuration for the managed PAL, curl and any
# platform-specific key adapter using the same archive. The standalone test
# target calls the same function so the threading and clock ABI cannot drift.
function(dn2cpp_add_security_pal target)
    set(src "${DN2CPP_ROOT}/runtime/core/security/mbedtls")
    target_sources(${target} PRIVATE "${src}/policy.cpp" "${src}/chain.cpp" "${src}/tls.cpp")
    target_include_directories(${target} PUBLIC "${src}")
    target_compile_definitions(${target} PUBLIC MBEDTLS_USER_CONFIG_FILE="windaot_mbed_config.h")
    target_compile_features(${target} PRIVATE cxx_std_11)
    if(WIN32)
        if(WINDAOT_MIN_OS AND WINDAOT_MIN_OS VERSION_LESS "6.0" AND NOT WIND_WINDOWS_MODEL AND NOT WINDOWS_STORE)
            # Keep the vendored library intact. Its Windows entropy and X509
            # sources otherwise bind BCryptGenRandom and inet_pton on XP.
            target_sources(${target} PRIVATE
                "${DN2CPP_ROOT}/runtime/core/platform/windows/dn2cpp_xp_entropy.c")
            target_compile_definitions(${target} PUBLIC
                MBEDTLS_NO_PLATFORM_ENTROPY MBEDTLS_ENTROPY_HARDWARE_ALT)
            target_compile_definitions(${target} PRIVATE MBEDTLS_TEST_SW_INET_PTON)
            target_link_libraries(${target} PUBLIC advapi32 ws2_32)
        else()
            target_link_libraries(${target} PUBLIC bcrypt ws2_32)
        endif()
    else()
        find_package(Threads REQUIRED)
        target_link_libraries(${target} PUBLIC Threads::Threads)
        if(APPLE)
            dn2cpp_apple_mbed_platform(${target})
            dn2cpp_apple_check_thread_local()
            # The PAL is a separate archive, outside dn2cpp_runtime's usage
            # requirements. Standalone probes can also use the keyed fallback.
            if(NOT DN2CPP_HAS_APPLE_THREAD_LOCAL)
                target_compile_definitions(${target} PRIVATE DN2CPP_PTHREAD_TLS)
            endif()
        endif()
    endif()
endfunction()
