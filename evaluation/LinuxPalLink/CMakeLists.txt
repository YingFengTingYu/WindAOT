# Check SDK PAL linkage without compiling the generated application.
# cmake -S evaluation/LinuxPalLink -B build/pal -DWINDAOT_PROJECT=/path/to/export
# cmake --build build/pal && ctest --test-dir build/pal --output-on-failure
cmake_minimum_required(VERSION 3.20)
project(LinuxPalLink LANGUAGES CXX)

set(WINDAOT_PROJECT "" CACHE PATH "Linux export with SDK PAL imports")
set(DN2CPP_APP_DIR "${WINDAOT_PROJECT}/generated")
set(imports "${DN2CPP_APP_DIR}/linux-pal-imports.txt")
if(NOT CMAKE_SYSTEM_NAME STREQUAL "Linux" OR NOT EXISTS "${imports}")
    message(FATAL_ERROR "Select a Linux export with generated/linux-pal-imports.txt")
endif()
include("${WINDAOT_PROJECT}/native/runtime/cmake/dn2cpp_linux_pal.cmake")
dn2cpp_linux_pal("${imports}")
if(NOT DN2CPP_OPENSSL_PAL AND NOT _dn2cpp_system_pal)
    message(FATAL_ERROR "This export only needs the built-in PAL. Select one requiring an SDK archive.")
endif()

# Retain a relocation per requested SDK entry without ever calling it. Neither
# library discovery nor this check needs a connection, a certificate or a key.
file(STRINGS "${imports}" symbols)
foreach(symbol IN LISTS symbols)
    if(NOT symbol MATCHES "^(SystemNative|CryptoNative)_[a-zA-Z0-9_]+$")
        message(FATAL_ERROR "Unexpected PAL entry in ${imports}")
    endif()
    if(symbol MATCHES "^CryptoNative_" AND NOT DN2CPP_OPENSSL_PAL)
        continue()
    endif()
    string(APPEND declarations "extern \"C\" void ${symbol}();\n")
    string(APPEND addresses "    &${symbol},\n")
endforeach()
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/probe.cpp"
    "${declarations}static void (*volatile entries[])() = {\n${addresses}};\n"
    "int main() { for (auto p : entries) if (!p) return 1; return 0; }\n")
add_executable(probe "${CMAKE_CURRENT_BINARY_DIR}/probe.cpp")
set_target_properties(probe PROPERTIES CXX_STANDARD 11 CXX_EXTENSIONS OFF CXX_STANDARD_REQUIRED ON)
target_compile_options(probe PRIVATE -pedantic-errors)
target_link_libraries(probe PRIVATE ${_dn2cpp_system_pal} ${DN2CPP_OPENSSL_PAL} ${CMAKE_DL_LIBS})
enable_testing()
add_test(NAME LinuxPalLink COMMAND probe)
