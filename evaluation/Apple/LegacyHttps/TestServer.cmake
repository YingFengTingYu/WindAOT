# Only for the self-contained test process. curl and the loopback server
# share PSA state across threads and must agree on the Mbed TLS ABI.
function(wind_link_test_server)
    if(NOT APPLE OR NOT TARGET dn2cpp_mbedtls OR NOT TARGET libcurl_static)
        message(FATAL_ERROR "LegacyHttps requires an Apple source export with --portable-http")
    endif()
    target_compile_definitions(dn2cpp_mbedtls PUBLIC MBEDTLS_THREADING_C MBEDTLS_THREADING_PTHREAD)
    target_link_libraries(program PRIVATE dn2cpp_mbedtls)
endfunction()
cmake_language(DEFER CALL wind_link_test_server)
