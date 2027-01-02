# Called in the runtime directory, which owns the generated target and its
# build phases. The same product is built by Ninja and by native Xcode schemes.
if(_wind_cmakeSystem STREQUAL "watchOS" AND _wind_minOS VERSION_LESS 9 AND _wind_entry STREQUAL "console")
    set(_wind_watchkit TRUE)
    set(_wind_watch_bundle "${CMAKE_BINARY_DIR}/bin")
    get_property(_wind_multi GLOBAL PROPERTY GENERATOR_IS_MULTI_CONFIG)
    if(_wind_multi)
        string(APPEND _wind_watch_bundle "/$<CONFIG>")
    endif()
    string(APPEND _wind_watch_bundle "/${_wind_app}.app")
endif()

# A static SDK or binding archive and the SwiftUI host can pull in Swift
# compatibility objects. Resolve them for this SDK, including simulators.
function(_wind_apple_swift target)
    # The selected sysroot may be a standalone SDK that xcrun cannot
    # resolve by canonical name. Use the same checked path as swiftc -sdk.
    execute_process(COMMAND "${_wind_xcrun}" --sdk "${_wind_sdk_path}" --find swiftc
        OUTPUT_VARIABLE _swiftc OUTPUT_STRIP_TRAILING_WHITESPACE COMMAND_ERROR_IS_FATAL ANY)
    get_filename_component(_swift_bin "${_swiftc}" DIRECTORY)
    # Xcode appends configuration subdirectories to LIBRARY_SEARCH_PATHS.
    # These toolchain directories contain the archives directly.
    foreach(_dir IN ITEMS "${_swift_bin}/../lib/swift/${_wind_sdkName}" "${_wind_sdk_path}/usr/lib/swift")
        if(IS_DIRECTORY "${_dir}")
            target_link_options(${target} PRIVATE "-L${_dir}")
        endif()
    endforeach()
    if(_wind_entry STREQUAL "console")
        # Compile a single Swift object. The C++ application and its PCH
        # continue to use the same flags and link driver on both generators.
        set(_triple "${_wind_nativeArchitecture}-apple-watchos${_wind_minOS}")
        if(_wind_simulator)
            string(APPEND _triple "-simulator")
        endif()
        set(_swift "${_wind_root}/apple/WatchConsole.swift")
        set(_header "${_wind_root}/apple/WatchMain.h")
        # The host is configuration-independent. Xcode also indexes the
        # source list with no configuration, before choosing a scheme.
        set(_object "${CMAKE_CURRENT_BINARY_DIR}/WatchConsole.o")
        add_custom_command(OUTPUT "${_object}"
            COMMAND "${_swiftc}" -target "${_triple}" -sdk "${_wind_sdk_path}"
                -swift-version 5 -parse-as-library -whole-module-optimization -O
                -import-objc-header "${_header}" -emit-object "${_swift}" -o "${_object}"
            DEPENDS "${_swift}" "${_header}" VERBATIM)
        set_source_files_properties("${_object}" PROPERTIES EXTERNAL_OBJECT TRUE GENERATED TRUE)
        target_sources(${target} PRIVATE "${_object}")
    endif()
endfunction()

function(_wind_apple_sources target)
    if(CMAKE_CXX_COMPILER_ID MATCHES "^(Apple)?Clang$")
        # IL branch targets and locals can outlive a folded control-flow
        # edge. Keep these diagnostics enabled for the runtime, SDK sources,
        # application native files and user-provided inline C++.
        set(_unused -Wno-unused-label -Wno-unused-variable)
        if(CMAKE_CXX_COMPILER_VERSION VERSION_GREATER_EQUAL 8)
            list(APPEND _unused -Wno-unused-const-variable)
        endif()
        if(CMAKE_CXX_COMPILER_VERSION VERSION_GREATER_EQUAL 14)
            list(APPEND _unused -Wno-unused-but-set-variable)
        endif()
        foreach(_unit IN LISTS DN2CPP_APP_SRCS)
            if(NOT _unit MATCHES "generated_inlinecpp[.]cpp$")
                set_property(SOURCE "${_unit}" APPEND PROPERTY COMPILE_OPTIONS ${_unused})
            endif()
        endforeach()
    endif()
    if(_wind_entry STREQUAL "sdk")
        include("${_wind_root}/apple-sdk/AppleSdk.cmake")
        wind_apple_sdk(${target})
    elseif(_wind_watchkit)
        set(_host "${_wind_root}/apple/ConsoleMain.m")
        target_compile_options(${target} PRIVATE -fapplication-extension)
        target_link_options(${target} PRIVATE -fapplication-extension "LINKER:-e,_NSExtensionMain")
    elseif(_wind_entry STREQUAL "console" AND _wind_cmakeSystem STREQUAL "watchOS")
        _wind_apple_swift(${target})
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
        if(_wind_entry STREQUAL "console" AND (NOT _wind_minOS VERSION_LESS 5.0 OR _wind_cmakeSystem STREQUAL "visionOS" OR _wind_watchkit))
            set_source_files_properties("${_host}" PROPERTIES COMPILE_OPTIONS -fobjc-arc)
        endif()
    endif()
    # The PAL can already supply frameworks named by managed imports.
    # A repeated framework can make CMake replay its dependent Swift libraries.
    get_target_property(_links ${target} LINK_LIBRARIES)
    get_target_property(_runtime_links dn2cpp::dn2cpp_runtime INTERFACE_LINK_LIBRARIES)
    list(APPEND _links ${_runtime_links})
    foreach(_name IN LISTS _wind_frameworks)
        if(NOT _name MATCHES "^[A-Za-z0-9_]+$" OR
           (NOT IS_DIRECTORY "${_wind_sdk_path}/System/Library/Frameworks/${_name}.framework" AND
            (NOT _wind_support OR NOT IS_DIRECTORY "${_wind_support}/System/Library/Frameworks/${_name}.framework")))
            message(FATAL_ERROR "System framework ${_name} not found in ${_wind_sdk}.")
        endif()
        if(NOT "-framework ${_name}" IN_LIST _links)
            target_link_libraries(${target} PRIVATE "-framework ${_name}")
        endif()
    endforeach()
    foreach(_name IN LISTS _wind_nativeFiles)
        set(_path "${_wind_root}/apple/native/${_name}")
        if(_name MATCHES "[.]a$")
            target_link_libraries(${target} PRIVATE "${_path}")
        else()
            target_sources(${target} PRIVATE "${_path}")
            set_source_files_properties("${_path}" PROPERTIES SKIP_PRECOMPILE_HEADERS ON)
        endif()
    endforeach()
endfunction()

function(_wind_apple_bundle target)
    set(_plist "${_wind_root}/apple/Info.plist")
    if(_wind_watchkit)
        set(_plist "${_wind_root}/apple/Extension.plist")
        string(APPEND _wind_bundleIdentifier ".watchkitextension")
        set_target_properties(${target} PROPERTIES BUNDLE_EXTENSION appex XCODE_PRODUCT_TYPE com.apple.product-type.watchkit2-extension
            XCODE_ATTRIBUTE_APPLICATION_EXTENSION_API_ONLY YES)
        set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_wind_root}/apple/Interface.storyboard"
            "${_wind_root}/apple/Info.plist" "${_wind_root}/apple/WatchKit.cmake")
    endif()
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_plist}")
    if(_wind_machPlatform EQUAL 6)
        set(WIND_MAC_MINIMUM "${_wind_deployment}")
        configure_file("${_plist}" "${CMAKE_CURRENT_BINARY_DIR}/Catalyst.plist" @ONLY)
        set(_plist "${CMAKE_CURRENT_BINARY_DIR}/Catalyst.plist")
    endif()
    set_target_properties(${target} PROPERTIES MACOSX_BUNDLE ON MACOSX_BUNDLE_INFO_PLIST "${_plist}"
        MACOSX_BUNDLE_GUI_IDENTIFIER "${_wind_bundleIdentifier}"
        XCODE_ATTRIBUTE_PRODUCT_BUNDLE_IDENTIFIER "${_wind_bundleIdentifier}"
        XCODE_ATTRIBUTE_INFOPLIST_FILE "${_plist}"
        XCODE_ATTRIBUTE_INFOPLIST_EXPAND_BUILD_SETTINGS NO
        XCODE_ATTRIBUTE_GENERATE_INFOPLIST_FILE NO XCODE_ATTRIBUTE_SKIP_INSTALL NO)
    if(_wind_deviceFamily)
        if(NOT _wind_deviceFamily MATCHES "^([123467]|1,2|2,1|2,6|6,2)$")
            message(FATAL_ERROR "Invalid Apple target device family: ${_wind_deviceFamily}")
        endif()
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
            "-Dxcode=$<STREQUAL:${CMAKE_GENERATOR},Xcode>" "-DdeviceFamily=${_wind_deviceFamily}"
            "-Dprevious=${CMAKE_CURRENT_BINARY_DIR}/WindResources-$<CONFIG>.installed"
            -P "${_sync}" VERBATIM)
endfunction()

function(_wind_simulated_entitlements target plist)
    # Like macios LinkNativeCode, pass both representations to the simulator
    # loader. These are not macOS permissions for the host process signature.
    set(_xml "${CMAKE_CURRENT_BINARY_DIR}/Simulated.xcent")
    set(_der "${_xml}.der")
    set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${plist}")
    execute_process(COMMAND /usr/bin/plutil -convert xml1 -o - "${plist}"
        OUTPUT_VARIABLE _contents COMMAND_ERROR_IS_FATAL ANY)
    foreach(_prefix IN ITEMS AppIdentifierPrefix TeamIdentifierPrefix)
        string(REPLACE "$(${_prefix})" "" _contents "${_contents}")
        string(REPLACE "\${${_prefix}}" "" _contents "${_contents}")
    endforeach()
    foreach(_id IN ITEMS CFBundleIdentifier PRODUCT_BUNDLE_IDENTIFIER)
        string(REPLACE "$(${_id})" "${_wind_bundleIdentifier}" _contents "${_contents}")
        string(REPLACE "\${${_id}}" "${_wind_bundleIdentifier}" _contents "${_contents}")
    endforeach()
    if(EXISTS "${_xml}")
        file(READ "${_xml}" _previous)
    endif()
    if(NOT "${_previous}" STREQUAL "${_contents}")
        file(WRITE "${_xml}" "${_contents}")
    endif()
    add_custom_command(OUTPUT "${_der}" DEPENDS "${_xml}"
        COMMAND "${_wind_xcrun}" derq query -f xml -i "${_xml}" -o "${_der}" --raw VERBATIM)
    target_sources(${target} PRIVATE "${_der}")
    set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_xml}" "${_der}")
    target_link_options(${target} PRIVATE
        "SHELL:-Xlinker -sectcreate -Xlinker __TEXT -Xlinker __entitlements -Xlinker \"${_xml}\""
        "SHELL:-Xlinker -sectcreate -Xlinker __TEXT -Xlinker __ents_der -Xlinker \"${_der}\"")
endfunction()

function(_wind_apple_sign target)
    set(_plist "${_wind_root}/apple/Entitlements.plist")
    if(_wind_entitlements)
        if(_wind_simulator AND (NOT CMAKE_GENERATOR STREQUAL "Xcode" OR _wind_sign STREQUAL "off"))
            _wind_simulated_entitlements(${target} "${_plist}")
        elseif(CMAKE_GENERATOR STREQUAL "Xcode")
            # Keep an unsigned device project's template available for later signing.
            set_property(TARGET ${target} PROPERTY XCODE_ATTRIBUTE_CODE_SIGN_ENTITLEMENTS "${_plist}")
        endif()
    endif()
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
        if(_wind_entitlements AND NOT _wind_simulator)
            # AMFI's XML reader rejects some legal plist spellings, including
            # <true />. Convert both SDK and user templates without rewriting
            # the input that Xcode and later incremental builds consume.
            set(_xcent "${CMAKE_CURRENT_BINARY_DIR}/${target}-$<CONFIG>.xcent")
            add_custom_command(TARGET ${target} POST_BUILD
                COMMAND /usr/bin/plutil -convert xml1 -o "${_xcent}" "${_plist}"
                BYPRODUCTS "${_xcent}" VERBATIM)
            list(APPEND _args --entitlements "${_xcent}")
            set_property(TARGET ${target} APPEND PROPERTY LINK_DEPENDS "${_plist}")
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
    if(_wind_machPlatform EQUAL 2 AND _wind_nativeArchitecture STREQUAL "armv7")
        # Exercise the selected C++ link driver and build configuration. The
        # probe is a dependency only, never linked into or signed with the app.
        set(_probe "${_wind_root}/apple/Armv7Init.cpp")
        if(_wind_shared)
            add_library(wind_armv7_probe SHARED EXCLUDE_FROM_ALL "${_probe}")
        else()
            add_executable(wind_armv7_probe EXCLUDE_FROM_ALL "${_probe}")
        endif()
        # Global toolchain flags are inherited. Forward any app-specific
        # linker selection too, without copying its entry point or exports.
        foreach(_flag IN LISTS DN2CPP_APP_LINK_FLAGS_LIST)
            if(_flag MATCHES "^(-fuse-ld=|--ld-path=|-mlinker-version=|(-Wl,)?-ld_(classic|new)$)")
                target_link_options(wind_armv7_probe PRIVATE "${_flag}")
            endif()
        endforeach()
        set_target_properties(wind_armv7_probe PROPERTIES
            RUNTIME_OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/armv7-check"
            LIBRARY_OUTPUT_DIRECTORY "${CMAKE_CURRENT_BINARY_DIR}/armv7-check"
            XCODE_GENERATE_SCHEME OFF XCODE_ATTRIBUTE_SKIP_INSTALL YES XCODE_ATTRIBUTE_CODE_SIGNING_ALLOWED NO)
        add_custom_target(wind_armv7_check
            COMMAND "${CMAKE_COMMAND}" "-Dxcrun=${_wind_xcrun}" "-Dimage=$<TARGET_FILE:wind_armv7_probe>"
                -P "${_wind_root}/apple/CheckArmv7.cmake"
            DEPENDS wind_armv7_probe VERBATIM)
        add_dependencies(${target} wind_armv7_check)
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
    if(_wind_watchkit)
        add_custom_command(TARGET ${target} POST_BUILD
            COMMAND "${CMAKE_COMMAND}" "-Dbundle=${_wind_watch_bundle}" "-Dextension=$<TARGET_BUNDLE_DIR:${target}>"
                "-Dsource=${_wind_root}/apple" "-Dname=${_wind_app}" "-Dsdk=${_wind_sdk_path}"
                "-Dminimum=${_wind_minOS}" "-Darch=${_wind_nativeArchitecture}" "-Dsign=${_wind_sign}"
                -P "${_wind_root}/apple/WatchKit.cmake" VERBATIM)
    endif()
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
            set(_bundle "$<TARGET_BUNDLE_DIR:${target}>")
            if(_wind_watchkit)
                set(_bundle "${_wind_watch_bundle}")
            endif()
            add_custom_target(ipa DEPENDS ${target}
                COMMAND "${CMAKE_COMMAND}" "-Dbundle=${_bundle}"
                    "-Doutput=${CMAKE_BINARY_DIR}/ipa/$<CONFIG>" "-Dname=${_wind_app}" "-Dsign=${_wind_sign}"
                    -P "${_wind_root}/apple/PackageIPA.cmake" VERBATIM)
        endif()
    else()
        add_custom_target(app ALL DEPENDS ${target}
            COMMAND "${CMAKE_COMMAND}" -E copy_directory "${_wind_root}/runfiles" "$<TARGET_FILE_DIR:${target}>" VERBATIM)
    endif()
endfunction()
