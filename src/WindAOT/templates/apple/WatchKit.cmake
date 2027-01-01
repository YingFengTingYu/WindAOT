# Assemble a legacy WatchKit app around its linked extension. The executable
# stub comes from the selected SDK, never from another platform or the host.
cmake_minimum_required(VERSION 3.20)
set(stub "${sdk}/Library/Application Support/WatchKit/WK")
if(NOT EXISTS "${stub}" OR NOT IS_DIRECTORY "${extension}")
    message(FATAL_ERROR "Missing WatchKit stub or extension for ${arch} in ${sdk}")
endif()
set(plugin "${bundle}/PlugIns/${name}.appex")
foreach(dir IN ITEMS "${bundle}" "${bundle}/PlugIns" "${plugin}" "${bundle}/_WatchKitStub")
    if(IS_SYMLINK "${dir}")
        message(FATAL_ERROR "Unexpected symlink at ${dir}")
    endif()
endforeach()
file(MAKE_DIRECTORY "${bundle}/PlugIns" "${bundle}/_WatchKitStub")
execute_process(COMMAND /usr/bin/xcrun lipo -archs "${stub}"
    OUTPUT_VARIABLE archs OUTPUT_STRIP_TRAILING_WHITESPACE COMMAND_ERROR_IS_FATAL ANY)
if(archs STREQUAL arch)
    configure_file("${stub}" "${bundle}/${name}" COPYONLY)
else()
    execute_process(COMMAND /usr/bin/xcrun lipo "${stub}" -thin "${arch}" -output "${bundle}/${name}"
        COMMAND_ERROR_IS_FATAL ANY)
endif()
configure_file("${bundle}/${name}" "${bundle}/_WatchKitStub/WK" COPYONLY)
configure_file("${source}/Info.plist" "${bundle}/Info.plist" COPYONLY)
execute_process(COMMAND /usr/bin/xcrun ibtool --sdk "${sdk}" --target-device watch
    --minimum-deployment-target "${minimum}" --compile "${bundle}/Interface.storyboardc"
    "${source}/Interface.storyboard" COMMAND_ERROR_IS_FATAL ANY)
# Copy a clean extension including its already-synced runfiles and signature.
if(EXISTS "${plugin}/WindResources.sha256")
    file(REMOVE_RECURSE "${plugin}")
elseif(EXISTS "${plugin}")
    message(FATAL_ERROR "Refusing to overwrite an unrelated extension at ${plugin}")
endif()
execute_process(COMMAND /usr/bin/ditto "${extension}" "${plugin}" COMMAND_ERROR_IS_FATAL ANY)
if(sign STREQUAL "-")
    execute_process(COMMAND /usr/bin/codesign --force --sign - "${bundle}" COMMAND_ERROR_IS_FATAL ANY)
endif()
message(STATUS "WatchKit app and extension: ${bundle}")
