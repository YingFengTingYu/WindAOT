# An exported .a must carry the generated objects, GC, codecs, runtime and
# matching static PAL. CMake's normal STATIC_LIBRARY target alone archives
# just the first of these. Keep system frameworks as consumer dependencies.
if(CMAKE_SCRIPT_MODE_FILE)
    include("${CMAKE_CURRENT_LIST_DIR}/CheckMachO.cmake")
    # Some Xcode libtool versions only warn when an input cannot be
    # opened, producing a valid archive with the runtime silently missing.
    file(STRINGS "${inputs}" archives ENCODING UTF-8)
    list(GET archives 0 generated)
    foreach(archive IN LISTS archives)
        if(NOT EXISTS "${archive}")
            message(FATAL_ERROR "Missing Apple static library input: ${archive}")
        endif()
        if(archive STREQUAL generated)
            # WindAOT's own objects must use the exact exported SDK and minimum.
            wind_apple_check_image("${archive}" FALSE)
        else()
            # libtool -arch_only silently skips incompatible inputs. Accept
            # universal dependencies only if they contain the selected CPU.
            execute_process(COMMAND "${xcrun}" lipo "${archive}" -verify_arch "${arch}" RESULT_VARIABLE status)
            if(NOT status EQUAL 0)
                message(FATAL_ERROR "Missing ${arch} slice in ${archive}.")
            endif()
        endif()
    endforeach()
    # Prebuilt dependencies may use another SDK and an earlier deployment
    # target. Check the merged members before replacing the delivered archive.
    execute_process(COMMAND "${xcrun}" libtool -static -arch_only "${arch}"
        -no_warning_for_no_symbols -o "${inputs}.a" -filelist "${inputs}" COMMAND_ERROR_IS_FATAL ANY)
    wind_apple_check_image("${inputs}.a" TRUE)
    file(RENAME "${inputs}.a" "${output}")
    return()
endif()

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
    get_target_property(runtime_links dn2cpp::dn2cpp_runtime INTERFACE_LINK_LIBRARIES)
    # Carry the actual selected system libraries (including optional crypto
    # and globalization dependencies) in a relocatable clang response file.
    # Use SDK-relative Swift library lookup, not the build host's SDK path.
    set(system_flags "")
    get_target_property(directories ${target} LINK_DIRECTORIES)
    if("${_wind_sdk_path}/usr/lib/swift" IN_LIST directories)
        list(APPEND system_flags "-L/usr/lib/swift")
    endif()
    list(APPEND links ${runtime_links})
    foreach(lib IN LISTS links)
        if(IS_ABSOLUTE "${lib}" AND lib MATCHES "[.]a$")
            list(APPEND archives "${lib}")
        elseif(TARGET "${lib}")
            continue()
        elseif(lib MATCHES "^(-framework |-l)[A-Za-z0-9_]+$")
            list(APPEND system_flags "${lib}")
        elseif(lib MATCHES "^[A-Za-z0-9_]+$")
            list(APPEND system_flags "-l${lib}")
        endif()
    endforeach()
    list(REMOVE_DUPLICATES system_flags)
    list(REMOVE_DUPLICATES archives)
    get_property(multi GLOBAL PROPERTY GENERATOR_IS_MULTI_CONFIG)
    set(bin "${CMAKE_BINARY_DIR}/bin")
    if(multi)
        string(APPEND bin "/$<CONFIG>")
    endif()
    set(output "${bin}/lib${_wind_app}.a")
    set(inputs "${CMAKE_CURRENT_BINARY_DIR}/apple-inputs-$<CONFIG>.txt")
    set(flags "${CMAKE_CURRENT_BINARY_DIR}/apple-links-$<CONFIG>.rsp")
    set(response "${bin}/lib${_wind_app}.rsp")
    string(JOIN "\n" files ${archives})
    string(JOIN "\n" options ${system_flags})
    file(GENERATE OUTPUT "${inputs}" CONTENT "${files}\n")
    file(GENERATE OUTPUT "${flags}" CONTENT "${options}\n")
    if(CMAKE_GENERATOR STREQUAL "Xcode")
        # The scheme builds the native target directly. Xcode runs this
        # phase even if only a dependent archive has changed.
        set(rule TARGET ${target} POST_BUILD BYPRODUCTS "${output}" "${response}")
    else()
        # A STATIC target only has order-only dependencies on its linked
        # archives. Repackage changed PAL, runtime and user inputs even if
        # no generated C++ object needs to be compiled again.
        file(GLOB_RECURSE runfiles CONFIGURE_DEPENDS LIST_DIRECTORIES false "${_wind_root}/runfiles/*")
        set(rule OUTPUT "${output}" "${response}"
            DEPENDS ${target} ${archives} ${runfiles} "${inputs}" "${flags}" "${CMAKE_CURRENT_FUNCTION_LIST_FILE}"
                "${CMAKE_CURRENT_FUNCTION_LIST_DIR}/CheckMachO.cmake")
    endif()
    add_custom_command(${rule}
        COMMAND "${CMAKE_COMMAND}" -E make_directory "${bin}"
        COMMAND "${CMAKE_COMMAND}" "-Dxcrun=${_wind_xcrun}" "-Darch=${_wind_nativeArchitecture}"
            "-Dplatform=${_wind_machPlatform}" "-Dminimum=${_wind_minOS}" "-Dsdk=${_wind_sdk_version}"
            "-Dinputs=${inputs}" "-Doutput=${output}" -P "${CMAKE_CURRENT_FUNCTION_LIST_FILE}"
        COMMAND "${CMAKE_COMMAND}" -E copy "${flags}" "${response}"
        COMMAND "${CMAKE_COMMAND}" -E copy_directory "${_wind_root}/runfiles" "${bin}" VERBATIM)
    if(NOT CMAKE_GENERATOR STREQUAL "Xcode")
        add_custom_target(wind_apple_archive DEPENDS "${output}" "${response}")
    endif()
endfunction()
