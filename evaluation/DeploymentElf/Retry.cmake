# Linux, GNU-compatible linker and Ninja. The fixture is linked but never run.
cmake_minimum_required(VERSION 3.20)
if(NOT OUT OR EXISTS "${OUT}")
    message(FATAL_ERROR "Pass a new scratch directory with -DOUT=<path>.")
endif()
if(NOT GENERATOR)
    set(GENERATOR Ninja)
endif()
get_filename_component(OUT "${OUT}" ABSOLUTE)
get_filename_component(templates "${CMAKE_CURRENT_LIST_DIR}/../../src/WindAOT/templates" ABSOLUTE)
file(COPY "${CMAKE_CURRENT_LIST_DIR}/probe.c" DESTINATION "${OUT}")
file(WRITE "${OUT}/CMakeLists.txt" [=[
cmake_minimum_required(VERSION 3.20)
project(DeploymentRetry LANGUAGES C)
set(_platform linux)
set(_arch auto)
set(_requested_minimum 2.99)
include("${templates}/Deployment.cmake")
add_executable(probe probe.c)
windaot_check_deployment(probe)
]=])

# Use the same object for each link. Without linker depfiles Ninja can reuse
# the last successful command after a failed link's flags have been reverted.
function(build stage flags)
    execute_process(COMMAND "${CMAKE_COMMAND}" -S "${OUT}" -B "${OUT}/build" -G "${GENERATOR}"
        "-Dtemplates=${templates}" -DCMAKE_BUILD_TYPE=Release -DCMAKE_LINK_DEPENDS_USE_LINKER=OFF
        "-DCMAKE_EXE_LINKER_FLAGS=${flags}" COMMAND_ERROR_IS_FATAL ANY)
    execute_process(COMMAND "${CMAKE_COMMAND}" --build "${OUT}/build" --config Release --parallel 1
        RESULT_VARIABLE rc OUTPUT_VARIABLE log ERROR_VARIABLE log)
    file(WRITE "${OUT}/${stage}.log" "${log}")
    if(flags)
        if(rc STREQUAL "0" OR NOT log MATCHES "dynamically linked glibc")
            message(FATAL_ERROR "Expected the static fixture to fail deployment checks. ${log}")
        endif()
    elseif(NOT rc STREQUAL "0" OR NOT log MATCHES "highest direct requirement GLIBC_")
        message(FATAL_ERROR "Expected a successful checked dynamic link. ${log}")
    endif()
endfunction()

build(first "")
build(rejected "-nostdlib -static -Wl,-e,main")
build(retry "-nostdlib -static -Wl,-e,main")
build(restored "")
message(STATUS "PASS deployment rejection, retry and corrected relink")
