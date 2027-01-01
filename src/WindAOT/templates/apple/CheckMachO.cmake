# This check also runs when someone overrides Xcode's destination or ARCHS.
if(NOT xcrun)
    set(xcrun xcrun)
endif()

function(wind_apple_check_image image allow_dependencies)
    execute_process(COMMAND "${xcrun}" lipo -archs "${image}" OUTPUT_VARIABLE cpus
        OUTPUT_STRIP_TRAILING_WHITESPACE COMMAND_ERROR_IS_FATAL ANY)
    if(NOT cpus STREQUAL arch)
        message(FATAL_ERROR "Expected one ${arch} slice, got ${cpus} in ${image}.")
    endif()
    # otool works on old Xcodes too. Process each member in order, including
    # repeated object names. Only distinct deployment records reach CMake.
    execute_process(COMMAND "${xcrun}" otool -h -l "${image}"
        COMMAND /usr/bin/awk [=[
            function emit(    key) {
                if (!objects) return
                if (versions != 1) {
                    print "Object", objects, "has", versions+0, "deployment commands"
                    return
                }
                key = kind " " target " " minimum " " sdk
                if (!seen[key]++) print objects, key
            }
            $1 == "magic" && $2 == "cputype" && $3 == "cpusubtype" {
                if ((getline) <= 0) exit 1
                cpu = $1 ":" $2 ":" $3
                if (++headers == 1) first = cpu
                if (cpu != first) print "Mixed CPUs at object", headers, first, cpu
                next
            }
            /^Load command / {
                if ($3 == 0) {
                    emit()
                    ++objects
                    versions = 0
                    target = minimum = sdk = "-"
                }
                active = 0
            }
            $1 == "cmd" && ($2 == "LC_BUILD_VERSION" || $2 ~ /^LC_VERSION_MIN_/) {
                active = 1
                ++versions
                kind = $2
            }
            active && $1 == "platform" { target = $2 }
            active && $1 == "minos" { minimum = $2 }
            active && $1 == "version" && kind != "LC_BUILD_VERSION" { minimum = $2 }
            active && $1 == "sdk" { sdk = $2 }
            END {
                emit()
                if (!objects || objects != headers) print headers+0, "headers for", objects+0, "objects"
            }
        ]=]
        OUTPUT_VARIABLE records OUTPUT_STRIP_TRAILING_WHITESPACE COMMAND_ERROR_IS_FATAL ANY)

    set(_platform_1 MACOS)
    set(_platform_2 IOS)
    set(_platform_3 TVOS)
    set(_platform_4 WATCHOS)
    set(_platform_6 MACCATALYST)
    set(_platform_7 IOSSIMULATOR)
    set(_platform_8 TVOSSIMULATOR)
    set(_platform_9 WATCHOSSIMULATOR)
    set(_platform_11 XROS)
    set(_platform_12 XROSSIMULATOR)
    string(REPLACE "\n" ";" records "${records}")
    foreach(record IN LISTS records)
        if(NOT record MATCHES "^([0-9]+) (LC_[A-Z0-9_]+) ([^ ]+) ([0-9.]+) ([^ ]+)$")
            message(FATAL_ERROR "Invalid Mach-O in ${image}: ${record}")
        endif()
        set(where "${image}, object ${CMAKE_MATCH_1}")
        set(kind "${CMAKE_MATCH_2}")
        set(actual_platform "${CMAKE_MATCH_3}")
        set(actual "${CMAKE_MATCH_4}")
        set(actual_sdk "${CMAKE_MATCH_5}")
        if(kind STREQUAL "LC_VERSION_MIN_MACOSX")
            set(actual_platform 1)
        elseif(kind MATCHES "^LC_VERSION_MIN_(IPHONEOS|TVOS|WATCHOS)$")
            set(_legacy_IPHONEOS 2)
            set(_legacy_TVOS 3)
            set(_legacy_WATCHOS 4)
            set(actual_platform "${_legacy_${CMAKE_MATCH_1}}")
            # Only Intel slices could target simulators before LC_BUILD_VERSION.
            if(arch MATCHES "^(x86_64|i386)$")
                math(EXPR actual_platform "${actual_platform} + 5")
            endif()
        endif()
        if(NOT actual_platform STREQUAL platform AND NOT actual_platform STREQUAL _platform_${platform})
            message(FATAL_ERROR "Wrong deployment command in ${where}: ${kind}. Expected ${_platform_${platform}}, found ${actual_platform}.")
        endif()
        if(actual VERSION_LESS_EQUAL 0 OR actual VERSION_GREATER minimum OR
           (NOT allow_dependencies AND NOT actual VERSION_EQUAL minimum))
            message(FATAL_ERROR "Deployment target is ${actual}, expected ${minimum} in ${where}.")
        endif()
        if(NOT allow_dependencies AND NOT actual_sdk VERSION_EQUAL sdk)
            message(FATAL_ERROR "Linked SDK does not match ${sdk} in ${where}: ${actual_sdk}")
        endif()
    endforeach()
endfunction()

if(CMAKE_SCRIPT_MODE_FILE STREQUAL CMAKE_CURRENT_LIST_FILE)
    wind_apple_check_image("${image}" FALSE)
    message(STATUS "Verified ${image} for ${arch}, minimum ${minimum}, SDK ${sdk}")
endif()
