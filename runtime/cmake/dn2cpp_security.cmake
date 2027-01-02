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
    endif()
endfunction()
