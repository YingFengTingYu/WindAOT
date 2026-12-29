# Quick ABI check before building the x64 Linux self-hosted compiler.
cmake_minimum_required(VERSION 3.20)
project(LinuxBootstrapProbe LANGUAGES C CXX)

set(DN2CPP_OPENSSL_PAL "" CACHE FILEPATH "Linux x64 NativeAOT OpenSSL archive matching the seed")
if(NOT CMAKE_SYSTEM_NAME STREQUAL "Linux" OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "Select a Linux x86-64 toolchain")
endif()
if(NOT IS_ABSOLUTE "${DN2CPP_OPENSSL_PAL}" OR NOT EXISTS "${DN2CPP_OPENSSL_PAL}" OR IS_DIRECTORY "${DN2CPP_OPENSSL_PAL}")
    message(FATAL_ERROR "Set DN2CPP_OPENSSL_PAL to the absolute path to libSystem.Security.Cryptography.Native.OpenSsl.a")
endif()

find_package(Threads REQUIRED)
add_executable(probe headers.c native.cpp)
set_target_properties(probe PROPERTIES C_STANDARD 11 C_STANDARD_REQUIRED ON
    CXX_STANDARD 11 CXX_STANDARD_REQUIRED ON CXX_EXTENSIONS OFF)
target_compile_options(probe PRIVATE -pedantic-errors)
target_link_options(probe PRIVATE "LINKER:-Map,probe.map")
# Pull in the full PAL to detect incompatible objects before a long bootstrap.
target_link_libraries(probe PRIVATE "-Wl,--whole-archive" "${DN2CPP_OPENSSL_PAL}" "-Wl,--no-whole-archive"
    Threads::Threads ${CMAKE_DL_LIBS})
