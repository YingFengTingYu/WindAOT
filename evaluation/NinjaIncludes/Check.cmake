# Run in a developer shell with cmake -DOUT=<new absolute path> -P evaluation/NinjaIncludes/Check.cmake
cmake_minimum_required(VERSION 3.20)
if(NOT IS_ABSOLUTE "${OUT}" OR EXISTS "${OUT}")
    message(FATAL_ERROR "Specify a new absolute test directory with -DOUT.")
endif()
find_program(ninja NAMES ninja REQUIRED)
if(CMAKE_HOST_WIN32)
    set(PLATFORM windows)
    set(suffix .exe)
else()
    set(PLATFORM linux)
endif()
set(CPU auto)
set(APP_NAME probe)
set(GUI OFF)
set(WIN_RESOURCES "")
set(source "${OUT}/probe source")
set(build "${OUT}/probe build")
set(native "${source}/native/runtime")
file(MAKE_DIRECTORY "${native}" "${source}/runfiles")
configure_file("${CMAKE_CURRENT_LIST_DIR}/../../src/WindAOT/templates/CMakeLists.txt"
               "${source}/CMakeLists.txt" @ONLY)
file(WRITE "${native}/CMakeLists.txt" [=[
project(Probe LANGUAGES C CXX)
add_executable(program main.cpp helper.c unrelated.cpp)
]=])
file(WRITE "${native}/main.cpp" [=[
#include "common.h"
extern "C" int helper(void);
int unrelated();
int main() { return VALUE + helper() + unrelated(); }
]=])
file(WRITE "${native}/helper.c" "#include \"common.h\"\nint helper(void) { return VALUE; }\n")
file(WRITE "${native}/unrelated.cpp" "int unrelated() { return 1; }\n")
file(WRITE "${native}/common.h" "#include \"shared.h\"\n")
file(WRITE "${native}/shared.h" "#define VALUE 4\n")

function(check_object name changed)
    # Ninja may compact the log. Compare the latest object records, including
    # their high-resolution timestamps, independently of console language.
    file(STRINGS "${build}/.ninja_log" entries REGEX "/${name}[.]o(bj)?\t")
    list(GET entries -1 latest)
    get_property(previous GLOBAL PROPERTY "wind_${name}")
    if("${previous}" STREQUAL "${latest}")
        if(changed)
            message(FATAL_ERROR "Missing compilation of ${name}")
        endif()
    elseif(NOT changed)
        message(FATAL_ERROR "Unexpected compilation of ${name}")
    endif()
    set_property(GLOBAL PROPERTY "wind_${name}" "${latest}")
endfunction()

function(run_probe expected consumers unrelated)
    execute_process(COMMAND "${CMAKE_COMMAND}" -G Ninja -S "${source}" -B "${build}"
        -DCMAKE_BUILD_TYPE=Release "-DCMAKE_MAKE_PROGRAM=${ninja}" COMMAND_ERROR_IS_FATAL ANY)
    execute_process(COMMAND "${CMAKE_COMMAND}" --build "${build}" --target app --parallel 1
        COMMAND_ERROR_IS_FATAL ANY)
    execute_process(COMMAND "${build}/bin/probe${suffix}" RESULT_VARIABLE result)
    if(NOT result STREQUAL expected)
        message(FATAL_ERROR "The executable returned ${result}, expected ${expected}")
    endif()
    check_object("main[.]cpp" ${consumers})
    check_object("helper[.]c" ${consumers})
    check_object("unrelated[.]cpp" ${unrelated})
    message(STATUS "Verified result ${result}, consumers changed ${consumers}, unrelated changed ${unrelated}")
endfunction()

run_probe(9 YES YES)
execute_process(COMMAND "${ninja}" -C "${build}" -t deps OUTPUT_VARIABLE deps ENCODING NONE
    COMMAND_ERROR_IS_FATAL ANY)
file(WRITE "${OUT}/deps.txt" "${deps}")
string(REGEX MATCHALL "[/\\\\]shared[.]h[\r\n]" headers "${deps}")
list(LENGTH headers count)
if(NOT count EQUAL 2)
    message(FATAL_ERROR "Expected two dependencies on shared.h. Inspect ${OUT}/deps.txt")
endif()
run_probe(9 NO NO)
file(WRITE "${native}/shared.h" "#define VALUE 6\n")
run_probe(13 YES NO)
run_probe(13 NO NO)
