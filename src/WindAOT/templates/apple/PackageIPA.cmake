# Only a device .app has this target. Package the finished bundle byte for
# byte, including the embedded profile and signature when Xcode supplied one.
if(NOT IS_DIRECTORY "${bundle}" OR NOT EXISTS "${bundle}/Info.plist")
    message(FATAL_ERROR "Missing Apple device bundle: ${bundle}")
endif()
if(sign STREQUAL "off" OR sign STREQUAL "-")
    message(WARNING "This IPA has no provisioning identity and is not a device installation or distribution build.")
else()
    if(NOT EXISTS "${bundle}/embedded.mobileprovision")
        message(FATAL_ERROR "Missing embedded device provisioning profile.")
    endif()
    execute_process(COMMAND /usr/bin/codesign --verify --strict "${bundle}" COMMAND_ERROR_IS_FATAL ANY)
endif()
# Use a private staging directory. Never remove an existing Payload folder
# or replace an earlier IPA with a partial archive.
file(MAKE_DIRECTORY "${output}")
execute_process(COMMAND /usr/bin/mktemp -d "${output}/windaot.XXXXXXXX"
    OUTPUT_VARIABLE stage OUTPUT_STRIP_TRAILING_WHITESPACE COMMAND_ERROR_IS_FATAL ANY)
set(payload "${stage}/Payload")
file(MAKE_DIRECTORY "${payload}")
execute_process(COMMAND /usr/bin/ditto "${bundle}" "${payload}/${name}.app" RESULT_VARIABLE status)
if(status EQUAL 0)
    execute_process(COMMAND /usr/bin/ditto -c -k --norsrc --keepParent "${payload}" "${stage}/bundle.ipa"
        RESULT_VARIABLE status)
endif()
if(status EQUAL 0)
    file(RENAME "${stage}/bundle.ipa" "${output}/${name}.ipa")
endif()
file(REMOVE_RECURSE "${stage}")
if(NOT status EQUAL 0)
    message(FATAL_ERROR "Could not package ${bundle} (ditto: ${status}).")
endif()
message(STATUS "IPA: ${output}/${name}.ipa")
