# Standalone consumer of the native asset manifest. Use the same ARM32
# developer shell and runtime export as the WindowsArm32 C# probe.
cmake_minimum_required(VERSION 3.20)
foreach(arg IN ITEMS OUT EXPORT PROBE)
    if(NOT IS_ABSOLUTE "${${arg}}")
        message(FATAL_ERROR "Specify an absolute -D${arg}=... path")
    endif()
endforeach()
if(EXISTS "${OUT}" OR NOT EXISTS "${EXPORT}" OR NOT EXISTS "${PROBE}")
    message(FATAL_ERROR "Use a new OUT directory and existing EXPORT and PROBE files")
endif()
find_program(dumpbin NAMES dumpbin REQUIRED)
get_filename_component(runtime "${CMAKE_CURRENT_LIST_DIR}/../../runtime" ABSOLUTE)
set(src "${OUT}/generated")
set(build "${OUT}/build")
file(MAKE_DIRECTORY "${src}")
file(WRITE "${src}/pinvoke-libs.txt" "WindArmProbe\n")
file(WRITE "${src}/pinvoke-symbols.txt" "WindArmProbe\twa_layout\n")
file(WRITE "${src}/native-assets.txt" "${PROBE}\n")
file(WRITE "${src}/generated.cpp" [=[
struct Record;
extern "C" __declspec(dllimport) int __cdecl wa_layout(Record*, int, int, int);
int main() { return wa_layout(nullptr, 0, 0, 0) == -1 ? 0 : 1; }
]=])
execute_process(COMMAND "${CMAKE_COMMAND}" -S "${runtime}" -B "${build}" -G Ninja
    -DCMAKE_BUILD_TYPE=Release -DDN2CPP_AOT_ONLY=ON -DDN2CPP_INVARIANT_GLOBALIZATION=ON
    -DDN2CPP_PREDEFINED_CULTURES_ONLY=ON -DDN2CPP_PCH=OFF "-DDN2CPP_APP_DIR=${src}"
    "-DDN2CPP_RUNTIME_EXPORT=${EXPORT}" COMMAND_ERROR_IS_FATAL ANY)
execute_process(COMMAND "${CMAKE_COMMAND}" --build "${build}" --target app --parallel 2
    COMMAND_ERROR_IS_FATAL ANY)
execute_process(COMMAND "${CMAKE_COMMAND}" "-DWINDAOT_IMAGE=${build}/app.exe"
    "-DWINDAOT_DUMPBIN=${dumpbin}" -DWINDAOT_CPU=arm32 -DWINDAOT_MIN_OS=10.0
    -P "${runtime}/../src/WindAOT/templates/CheckWindows.cmake"
    OUTPUT_VARIABLE report ERROR_VARIABLE warnings COMMAND_ERROR_IS_FATAL ANY)
if(NOT report MATCHES "delay 1," OR NOT warnings MATCHES "delay windarmprobe.dll!wa_layout")
    message(FATAL_ERROR "Missing ARM32 delayed entry: ${report} ${warnings}")
endif()
message(STATUS "PASS ARMNT delay import WindArmProbe!wa_layout")
