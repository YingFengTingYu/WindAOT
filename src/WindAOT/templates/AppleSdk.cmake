# The SDK host enters the generated __managed__Main after its Objective-C
# runtime has called the managed initialization export. Keep all of the SDK
# sources and libraries relative to this project, including in Xcode.
function(wind_apple_sdk target)
    set(_root "${CMAKE_CURRENT_FUNCTION_LIST_DIR}")
    _wind_sdk_embed(${target} "${_root}")
    file(GLOB _sources CONFIGURE_DEPENDS "${_root}/native/*.mm" "${_root}/native/*.m")
    target_sources(${target} PRIVATE ${_sources})
    set_source_files_properties(${_sources} PROPERTIES SKIP_PRECOMPILE_HEADERS ON COMPILE_OPTIONS -fno-objc-arc)
    target_include_directories(${target} PRIVATE "${_root}/native")
    # A static SDK or binding archive can pull in Swift compatibility objects.
    # Resolve them in the active toolchain for this SDK, including simulators.
    execute_process(COMMAND "${_wind_xcrun}" --sdk "${_wind_sdk}" --find swiftc
        OUTPUT_VARIABLE _swiftc OUTPUT_STRIP_TRAILING_WHITESPACE COMMAND_ERROR_IS_FATAL ANY)
    get_filename_component(_swift_bin "${_swiftc}" DIRECTORY)
    # Xcode appends configuration subdirectories to LIBRARY_SEARCH_PATHS.
    # These toolchain directories contain the archives directly.
    foreach(_dir IN ITEMS "${_swift_bin}/../lib/swift/${_wind_sdkName}" "${_wind_sdk_path}/usr/lib/swift")
        if(IS_DIRECTORY "${_dir}")
            target_link_options(${target} PRIVATE "-L${_dir}")
        endif()
    endforeach()
    file(STRINGS "${_root}/linker-flags.txt" _flags)
    get_target_property(_linked ${target} LINK_LIBRARIES)
    get_target_property(_runtime_links dn2cpp::dn2cpp_runtime INTERFACE_LINK_LIBRARIES)
    list(APPEND _linked ${_runtime_links})
    foreach(_flag IN LISTS _flags)
        if(_flag MATCHES "^-l(.+)$")
            set(_library "${CMAKE_MATCH_1}")
            if(NOT _library IN_LIST _linked)
                target_link_libraries(${target} PRIVATE "${_library}")
            endif()
        elseif(NOT _flag STREQUAL "-dead_strip") # Controlled by DN2CPP_DEAD_STRIP
            target_link_options(${target} PRIVATE "${_flag}")
        endif()
    endforeach()
    file(STRINGS "${_root}/weak-frameworks.txt" _weak)
    foreach(_framework IN LISTS _weak)
        target_link_options(${target} PRIVATE "LINKER:-weak_framework,${_framework}")
    endforeach()
    file(GLOB _archives CONFIGURE_DEPENDS "${_root}/libraries/*.a")
    foreach(_archive IN LISTS _archives)
        if(_archive MATCHES "/force-[0-9]+[.]a$")
            target_link_options(${target} PRIVATE "LINKER:-force_load,${_archive}")
        else()
            target_link_libraries(${target} PRIVATE "${_archive}")
        endif()
    endforeach()
endfunction()

function(_wind_sdk_embed target root)
    if(NOT EXISTS "${root}/embedded.txt")
        return()
    endif()
    if(_wind_cmakeSystem STREQUAL "Darwin")
        set(_path "Contents/Frameworks")
        set(_rpath "@executable_path/../Frameworks")
    elseif(_wind_cmakeSystem MATCHES "^(iOS|tvOS)$")
        set(_path "Frameworks")
        set(_rpath "@executable_path/Frameworks")
    else()
        message(FATAL_ERROR "No framework layout for ${_wind_cmakeSystem}.")
    endif()
    target_link_options(${target} PRIVATE "LINKER:-rpath,${_rpath}")
    set(_script "${root}/AppleSdkEmbed.cmake")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${root}/embedded.txt")
    file(STRINGS "${root}/embedded.txt" _embedded)
    foreach(_item IN LISTS _embedded)
        string(REPLACE "|" ";" _fields "${_item}")
        list(GET _fields 0 _name)
        list(GET _fields 1 _revision)
        list(GET _fields 2 _digest)
        if(NOT _name MATCHES "^[A-Za-z0-9][A-Za-z0-9_.-]*$")
            message(FATAL_ERROR "Invalid Apple framework name.")
        endif()
        set(_source "${root}/embedded/${_name}")
        file(GLOB_RECURSE _files CONFIGURE_DEPENDS LIST_DIRECTORIES false "${_source}/*")
        if(NOT CMAKE_GENERATOR STREQUAL "Xcode")
            # Deleting an input shortens LINK_DEPENDS without making any
            # remaining file newer. Record membership to rerun POST_BUILD
            # and sign the updated framework and application in that case.
            set(_manifest "${CMAKE_CURRENT_BINARY_DIR}/WindEmbedded-${_name}.list")
            file(GENERATE OUTPUT "${_manifest}" CONTENT "${_files}")
            list(APPEND _files "${_manifest}")
        endif()
        set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_script}" ${_files})
        # Objective-C class lookup can be the only reference to a framework.
        # Keep the load command even when ld sees no direct symbol references.
        target_link_options(${target} PRIVATE "SHELL:-Xlinker -needed_library -Xlinker \"${_source}/${_name}\"")
        add_custom_command(TARGET ${target} POST_BUILD
            COMMAND "${CMAKE_COMMAND}" "-Dsource=${_source}" "-Dname=${_name}" "-Drevision=${_revision}"
                "-Dapp=$<TARGET_BUNDLE_DIR:${target}>" "-Dlayout=${_path}" "-Ddigest=${_digest}"
                "-Dsign=${_wind_sign}" "-Dxcode=$<STREQUAL:${CMAKE_GENERATOR},Xcode>" -P "${_script}"
            VERBATIM)
    endforeach()
endfunction()
