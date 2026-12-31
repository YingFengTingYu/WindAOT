# The SDK host enters the generated __managed__Main after its Objective-C
# runtime has called the managed initialization export. Keep all of the SDK
# sources and libraries relative to this project, including in Xcode.
function(wind_apple_sdk target)
    set(_root "${CMAKE_CURRENT_FUNCTION_LIST_DIR}")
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
