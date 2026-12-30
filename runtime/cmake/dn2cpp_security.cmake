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
        target_link_libraries(${target} PUBLIC bcrypt ws2_32)
    else()
        find_package(Threads REQUIRED)
        target_link_libraries(${target} PUBLIC Threads::Threads)
    endif()
endfunction()
