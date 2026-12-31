# Called in the runtime directory, which owns the generated target and its
# build phases. The same product is built by Ninja and by native Xcode schemes.
function(_wind_apple_sources target)
    if(_wind_entry STREQUAL "sdk")
        include("${_wind_root}/apple-sdk/AppleSdk.cmake")
        wind_apple_sdk(${target})
    elseif(_wind_entry STREQUAL "console")
        set(_host "${_wind_root}/apple/ConsoleMain.m")
    elseif(_wind_entry STREQUAL "managed")
        set(_host "${_wind_root}/apple/ManagedMain.m")
    endif()
    if(_host)
        target_sources(${target} PRIVATE "${_host}")
        set_source_files_properties("${_host}" PROPERTIES SKIP_PRECOMPILE_HEADERS ON)
        # ManagedMain only uses an autorelease pool. Forcing ARC there
        # also excludes macOS 10.5 and the legacy Objective-C runtime.
        if(_wind_entry STREQUAL "console" AND NOT _wind_minOS VERSION_LESS 5.0)
            set_source_files_properties("${_host}" PROPERTIES COMPILE_OPTIONS -fobjc-arc)
        endif()
    endif()
    # The PAL can already supply frameworks named by managed imports.
    # A repeated framework can make CMake replay its dependent Swift libraries.
    get_target_property(_links ${target} LINK_LIBRARIES)
    get_target_property(_runtime_links dn2cpp::dn2cpp_runtime INTERFACE_LINK_LIBRARIES)
    list(APPEND _links ${_runtime_links})
    foreach(_group IN ITEMS frameworks nativeFiles)
        string(JSON _count LENGTH "${_wind_json}" apple ${_group})
        set(_i 0)
        while(_i LESS _count)
            string(JSON _name GET "${_wind_json}" apple ${_group} ${_i})
            if(_group STREQUAL "frameworks")
                if(NOT _name MATCHES "^[A-Za-z0-9_]+$" OR
                   NOT IS_DIRECTORY "${_wind_sdk_path}/System/Library/Frameworks/${_name}.framework")
                    message(FATAL_ERROR "System framework ${_name} not found in ${_wind_sdk}.")
                endif()
                if(NOT "-framework ${_name}" IN_LIST _links)
                    target_link_libraries(${target} PRIVATE "-framework ${_name}")
                endif()
            else()
                set(_path "${_wind_root}/apple/native/${_name}")
                if(_name MATCHES "[.]a$")
                    target_link_libraries(${target} PRIVATE "${_path}")
                else()
                    target_sources(${target} PRIVATE "${_path}")
                    set_source_files_properties("${_path}" PROPERTIES SKIP_PRECOMPILE_HEADERS ON)
                endif()
            endif()
            math(EXPR _i "${_i} + 1")
        endwhile()
    endforeach()
endfunction()

function(_wind_apple_bundle target)
    set(_plist "${_wind_root}/apple/Info.plist")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_plist}")
    set_target_properties(${target} PROPERTIES MACOSX_BUNDLE ON MACOSX_BUNDLE_INFO_PLIST "${_plist}"
        MACOSX_BUNDLE_GUI_IDENTIFIER "${_wind_bundleIdentifier}"
        XCODE_ATTRIBUTE_PRODUCT_BUNDLE_IDENTIFIER "${_wind_bundleIdentifier}"
        XCODE_ATTRIBUTE_INFOPLIST_FILE "${_plist}"
        XCODE_ATTRIBUTE_INFOPLIST_EXPAND_BUILD_SETTINGS NO
        XCODE_ATTRIBUTE_GENERATE_INFOPLIST_FILE NO XCODE_ATTRIBUTE_SKIP_INSTALL NO)
    if(_wind_cmakeSystem STREQUAL "iOS")
        set_target_properties(${target} PROPERTIES XCODE_ATTRIBUTE_TARGETED_DEVICE_FAMILY "${_wind_deviceFamily}")
    endif()
    # Xcode plans Copy Bundle Resources before a scheme can regenerate its
    # project. Resolve the live file set in the always-run post-build phase,
    # before CodeSign. The workload has already compiled platform assets.
    set(_sync "${_wind_root}/apple/SyncResources.cmake")
    set(_outputs "")
    if(CMAKE_GENERATOR STREQUAL "Xcode")
        # A script with no in-bundle outputs does not invalidate Xcode's
        # CodeSign task on a resource-only change. Use the actual product
        # directory (also for Archive), not a hardcoded Release path. The
        # leading slash prevents CMake from prefixing the build directory.
        set(_outputs BYPRODUCTS "/$(TARGET_BUILD_DIR)/$(UNLOCALIZED_RESOURCES_FOLDER_PATH)/WindResources.sha256")
    else()
        # Other generators run POST_BUILD only when linking. Track contents
        # and membership so a pure deletion also reruns the signing step.
        file(GLOB_RECURSE _resources CONFIGURE_DEPENDS LIST_DIRECTORIES false "${_wind_root}/runfiles/*")
        set(_manifest "${CMAKE_CURRENT_BINARY_DIR}/WindResources.list")
        file(GENERATE OUTPUT "${_manifest}" CONTENT "${_resources}")
        set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_plist}" "${_sync}" "${_manifest}" ${_resources})
    endif()
    set(_folder "")
    if(_wind_cmakeSystem STREQUAL "Darwin")
        set(_folder "/Contents/Resources")
    endif()
    add_custom_command(TARGET ${target} POST_BUILD ${_outputs}
        COMMAND "${CMAKE_COMMAND}" "-Dbundle=$<TARGET_BUNDLE_DIR:${target}>" "-Dfolder=${_folder}"
            "-Dsource=${_wind_root}/runfiles" "-Dexecutable=$<TARGET_FILE_NAME:${target}>"
            "-Dxcode=$<STREQUAL:${CMAKE_GENERATOR},Xcode>"
            "-Dprevious=${CMAKE_CURRENT_BINARY_DIR}/WindResources-$<CONFIG>.installed"
            -P "${_sync}" VERBATIM)
endfunction()

function(_wind_apple_sign target)
    if(_wind_sign STREQUAL "off")
        return()
    endif()
    if(CMAKE_GENERATOR STREQUAL "Xcode")
        set_property(TARGET ${target} PROPERTY XCODE_ATTRIBUTE_CODE_SIGNING_ALLOWED YES)
        if(_wind_team)
            set_property(TARGET ${target} PROPERTY XCODE_ATTRIBUTE_DEVELOPMENT_TEAM "${_wind_team}")
        endif()
        if(_wind_sign STREQUAL "automatic")
            set_property(TARGET ${target} PROPERTY XCODE_ATTRIBUTE_CODE_SIGN_STYLE Automatic)
        else()
            set_target_properties(${target} PROPERTIES XCODE_ATTRIBUTE_CODE_SIGN_STYLE Manual
                XCODE_ATTRIBUTE_CODE_SIGN_IDENTITY "${_wind_sign}")
            if(_wind_provision)
                set_property(TARGET ${target} PROPERTY XCODE_ATTRIBUTE_PROVISIONING_PROFILE_SPECIFIER "${_wind_provision}")
            endif()
        endif()
        if(_wind_entitlements)
            set_property(TARGET ${target} PROPERTY XCODE_ATTRIBUTE_CODE_SIGN_ENTITLEMENTS "${_wind_root}/apple/Entitlements.plist")
        endif()
    else()
        if(_wind_sign STREQUAL "automatic" OR _wind_provision OR
           (_wind_ipa AND NOT _wind_sign STREQUAL "-"))
            message(FATAL_ERROR "Use cmake -G Xcode for Apple provisioning or automatic signing.")
        endif()
        set(_signed "$<TARGET_FILE:${target}>")
        if(_wind_product STREQUAL "app")
            set(_signed "$<TARGET_BUNDLE_DIR:${target}>")
        endif()
        set(_args "")
        if(_wind_entitlements)
            list(APPEND _args --entitlements "${_wind_root}/apple/Entitlements.plist")
            set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_wind_root}/apple/Entitlements.plist")
        endif()
        add_custom_command(TARGET ${target} POST_BUILD
            COMMAND /usr/bin/codesign --force --sign "${_wind_sign}" ${_args} "${_signed}" VERBATIM)
    endif()
endfunction()

function(wind_apple_target target)
    set_target_properties(${target} PROPERTIES XCODE_GENERATE_SCHEME TRUE
        LIBRARY_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin" ARCHIVE_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/objects")
    _wind_apple_sources(${target})
    if(_wind_product STREQUAL "app")
        _wind_apple_bundle(${target})
    elseif(_wind_product STREQUAL "dylib")
        set(_exports "${_wind_root}/generated/apple-exports.txt")
        set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_exports}")
        target_link_options(${target} PRIVATE "LINKER:-exported_symbols_list,${_exports}")
        set_target_properties(${target} PROPERTIES MACOSX_RPATH TRUE BUILD_WITH_INSTALL_NAME_DIR TRUE INSTALL_NAME_DIR "@rpath")
    endif()
    if(WINDAOT_APPLE_STATIC)
        include("${_wind_root}/apple/StaticLibrary.cmake")
        wind_apple_static(${target})
        return()
    endif()
    set(_order "${_wind_root}/generated/apple-order.txt")
    if(EXISTS "${_order}")
        set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_order}")
        target_link_options(${target} PRIVATE "LINKER:-order_file,${_order}")
    endif()
    add_custom_command(TARGET ${target} POST_BUILD
        COMMAND "${CMAKE_COMMAND}" "-Dimage=$<TARGET_FILE:${target}>" "-Darch=${_wind_nativeArchitecture}"
            "-Dplatform=${_wind_machPlatform}" "-Dminimum=${_wind_minOS}" "-Dsdk=${_wind_sdk_version}"
            -P "${_wind_root}/apple/CheckMachO.cmake" VERBATIM)
    _wind_apple_sign(${target})
endfunction()

function(wind_apple_products target)
    if(WINDAOT_APPLE_STATIC)
        add_custom_target(app ALL DEPENDS ${target})
        if(TARGET wind_apple_archive)
            add_dependencies(app wind_apple_archive)
        endif()
    elseif(_wind_product STREQUAL "app")
        add_custom_target(app ALL DEPENDS ${target})
        if(_wind_ipa)
            add_custom_target(ipa DEPENDS ${target}
                COMMAND "${CMAKE_COMMAND}" "-Dbundle=$<TARGET_BUNDLE_DIR:${target}>"
                    "-Doutput=${CMAKE_BINARY_DIR}/ipa/$<CONFIG>" "-Dname=${_wind_app}" "-Dsign=${_wind_sign}"
                    -P "${_wind_root}/apple/PackageIPA.cmake" VERBATIM)
        endif()
    else()
        add_custom_target(app ALL DEPENDS ${target}
            COMMAND "${CMAKE_COMMAND}" -E copy_directory "${_wind_root}/runfiles" "$<TARGET_FILE_DIR:${target}>" VERBATIM)
    endif()
endfunction()
