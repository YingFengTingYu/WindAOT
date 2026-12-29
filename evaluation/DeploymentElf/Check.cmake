# A local C compiler is required only for these fixtures, never for CheckElf.cmake.
cmake_minimum_required(VERSION 3.20)
if(NOT OUT OR EXISTS "${OUT}")
    message(FATAL_ERROR "Pass a new scratch directory with -DOUT=<path>.")
endif()
get_filename_component(OUT "${OUT}" ABSOLUTE)
file(MAKE_DIRECTORY "${OUT}")
set(here "${CMAKE_CURRENT_LIST_DIR}")
set(check "${here}/../../src/WindAOT/templates/CheckElf.cmake")

function(expect image platform cpu minimum abi outcome text)
    execute_process(COMMAND "${CMAKE_COMMAND}" "-DWINDAOT_IMAGE=${OUT}/${image}"
        "-DWINDAOT_READELF=${reader}" "-DWINDAOT_PLATFORM=${platform}"
        "-DWINDAOT_CPU=${cpu}" "-DWINDAOT_MIN_OS=${minimum}" "-DWINDAOT_ABI=${abi}"
        -P "${check}" RESULT_VARIABLE status OUTPUT_VARIABLE log ERROR_VARIABLE errors)
    string(REGEX REPLACE "[ \t\r\n]+" " " output "${log}${errors}")
    if((outcome STREQUAL "pass" AND NOT status STREQUAL "0") OR
       (outcome STREQUAL "fail" AND status STREQUAL "0") OR NOT output MATCHES "${text}")
        message(FATAL_ERROR "${image}: expected ${outcome} / ${text}, got ${status}: ${output}")
    endif()
    message(STATUS "PASS (${outcome} expected): ${image} / ${platform} ${cpu} ${minimum} ${abi} / ${text}")
endfunction()

if(NOT NDK)
    # Run with a glibc toolchain. The explicit baseline must reject static images.
    find_program(reader NAMES readelf llvm-readelf REQUIRED)
    find_program(cc NAMES cc gcc clang REQUIRED)
    execute_process(COMMAND "${cc}" "${here}/probe.c" -o "${OUT}/dynamic" COMMAND_ERROR_IS_FATAL ANY)
    execute_process(COMMAND "${cc}" -nostdlib -static -Wl,-e,main "${here}/probe.c" -o "${OUT}/static"
        COMMAND_ERROR_IS_FATAL ANY)
    execute_process(COMMAND "${cc}" -c "${here}/probe.c" -o "${OUT}/probe.o" COMMAND_ERROR_IS_FATAL ANY)
    expect(dynamic linux auto 2.99 "" pass "highest direct requirement GLIBC_")
    expect(dynamic linux auto 1.0 "" fail "requires GLIBC_")
    expect(dynamic linux auto 2.bad "" fail "Expected a glibc version")
    expect(static linux auto "" "" pass "no glibc baseline")
    expect(static linux auto 2.99 "" fail "dynamically linked glibc")
    expect(probe.o linux auto "" "" fail "linked ELF")
    if(CHECK_RELR)
        execute_process(COMMAND "${cc}" -Wl,-z,pack-relative-relocs "${here}/probe.c"
            -o "${OUT}/relr" COMMAND_ERROR_IS_FATAL ANY)
        expect(relr linux auto 2.35 "" fail "requires GLIBC_2.36")
        expect(relr linux auto 2.36 "" pass "highest direct requirement GLIBC_2.36")
    endif()
    return()
endif()

get_filename_component(NDK "${NDK}" ABSOLUTE)
file(GLOB bin "${NDK}/toolchains/llvm/prebuilt/*/bin")
find_program(clang NAMES clang PATHS ${bin} NO_DEFAULT_PATH REQUIRED)
find_program(reader NAMES llvm-readelf PATHS ${bin} NO_DEFAULT_PATH REQUIRED)
find_program(ninja NAMES ninja REQUIRED)
function(ndk_probe name target page)
    execute_process(COMMAND "${clang}" "--target=${target}" -fPIC -shared
        "-Wl,-z,max-page-size=${page}" "${here}/probe.c" ${ARGN}
        -o "${OUT}/${name}.so" COMMAND_ERROR_IS_FATAL ANY)
endfunction()

# Exercise the real NDK alias from android-25 to android-24 using CMake.
execute_process(COMMAND "${CMAKE_COMMAND}" -S "${here}" -B "${OUT}/alias" -G Ninja
    "-DCMAKE_MAKE_PROGRAM=${ninja}" "-DCMAKE_TOOLCHAIN_FILE=${NDK}/build/cmake/android.toolchain.cmake"
    -DANDROID_ABI=x86_64 -DANDROID_PLATFORM=android-25 -DANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON
    COMMAND_ERROR_IS_FATAL ANY)
execute_process(COMMAND "${CMAKE_COMMAND}" --build "${OUT}/alias" --parallel 1 COMMAND_ERROR_IS_FATAL ANY)
expect(alias/libprobe.so android x64 25 x86_64 pass "API 24,")
expect(alias/libprobe.so android x64 23 x86_64 fail "targets API 24")
expect(alias/libprobe.so android arm64 25 arm64-v8a fail "architecture mismatch")
expect(alias/libprobe.so android auto 25 x86 fail "ABI mismatch")
expect(alias/libprobe.so linux x64 2.39 "" fail "dynamically linked glibc")

ndk_probe(arm64 aarch64-linux-android24 16384)
ndk_probe(arm32 armv7a-linux-androideabi21 4096)
ndk_probe(x86 i686-linux-android24 4096)
expect(arm64.so android arm64 24 arm64-v8a pass "alignment 16384")
expect(arm32.so android arm32 21 armeabi-v7a pass "alignment 4096")
expect(x86.so android x86 24 x86 pass "alignment 4096")
expect(x86.so android x64 24 x86_64 fail "architecture mismatch")

ndk_probe(small x86_64-linux-android24 4096)
ndk_probe(no-note x86_64-linux-android24 16384 -nostartfiles)
ndk_probe(relr x86_64-linux-android24 16384 -Wl,--pack-dyn-relocs=relr,--use-android-relr-tags)
ndk_probe(standard-relr x86_64-linux-android29 16384 -Wl,--pack-dyn-relocs=relr)
ndk_probe(packed x86_64-linux-android21 16384 -Wl,--pack-dyn-relocs=android)
ndk_probe(foreign x86_64-linux-android24 16384 -Wl,-soname,libpthread.so.0)
ndk_probe(bad-dependency x86_64-linux-android24 16384 -Wl,--no-as-needed "${OUT}/foreign.so")
expect(small.so android x64 24 x86_64 fail "PT_LOAD alignment")
expect(no-note.so android x64 24 x86_64 fail "note.android.ident")
expect(relr.so android x64 24 x86_64 fail "relocation format")
expect(relr.so android x64 28 x86_64 pass "alignment 16384")
expect(standard-relr.so android x64 29 x86_64 fail "relocation format")
expect(standard-relr.so android x64 30 x86_64 pass "alignment 16384")
expect(packed.so android x64 21 x86_64 fail "relocation format")
expect(bad-dependency.so android x64 24 x86_64 fail "Unexpected Android dependency")
