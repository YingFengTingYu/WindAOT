# An exported .a must carry the generated objects, GC, codecs, runtime and
# matching static PAL. CMake's normal STATIC_LIBRARY target alone archives
# just the first of these. Keep system frameworks as consumer dependencies.
function(wind_apple_static target)
    set(archives "$<TARGET_FILE:${target}>")
    foreach(lib IN ITEMS dn2cpp_runtime dn2cpp_gc dn2cpp_zlib dn2cpp_brotli dn2cpp_zstd
                         libcurl_static dn2cpp_mbedtls dn2cpp_nghttp2)
        if(TARGET ${lib})
            list(APPEND archives "$<TARGET_FILE:${lib}>")
        elseif(TARGET dn2cpp::${lib})
            list(APPEND archives "$<TARGET_FILE:dn2cpp::${lib}>")
        endif()
    endforeach()
    get_target_property(links ${target} LINK_LIBRARIES)
    foreach(lib IN LISTS links)
        if(IS_ABSOLUTE "${lib}" AND lib MATCHES "[.]a$")
            list(APPEND archives "${lib}")
        endif()
    endforeach()
    list(REMOVE_DUPLICATES archives)
    get_property(multi GLOBAL PROPERTY GENERATOR_IS_MULTI_CONFIG)
    set(bin "${CMAKE_BINARY_DIR}/bin")
    if(multi)
        string(APPEND bin "/$<CONFIG>")
    endif()
    set(output "${bin}/lib${_wind_app}.a")
    # Attach to the native target so building the Xcode scheme also
    # produces the complete archive, including imported runtime targets.
    add_custom_command(TARGET ${target} POST_BUILD
        COMMAND "${CMAKE_COMMAND}" -E make_directory "${bin}"
        COMMAND "${_wind_xcrun}" libtool -static -no_warning_for_no_symbols -o "${output}" ${archives}
        COMMAND "${_wind_xcrun}" lipo -verify_arch "${_wind_nativeArchitecture}" "${output}"
        COMMAND "${CMAKE_COMMAND}" -E copy_directory "${_wind_root}/runfiles" "${bin}"
        BYPRODUCTS "${output}" VERBATIM)
endfunction()
