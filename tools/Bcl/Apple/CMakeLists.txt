cmake_minimum_required(VERSION 3.26)
project(WindAOTApplePAL C)

if(NOT APPLE OR NOT CMAKE_OSX_DEPLOYMENT_TARGET OR NOT WINDAOT_RUNTIME)
    message(FATAL_ERROR "Use tools/Bcl/Apple/build.py with an Apple SDK and deployment target.")
endif()

# The upstream standalone LibsNative project loads these same two files.
# configurecompiler.cmake sets Microsoft's shipping macOS minimum to 14.0.
# Restore the requested minimum before the PAL feature probes, Clang and
# Swift compilation, without editing any sources from the pinned archive.
set(_minimum "${CMAKE_OSX_DEPLOYMENT_TARGET}")
include("${WINDAOT_RUNTIME}/eng/native/configurepaths.cmake")
include("${CLR_ENG_NATIVE_DIR}/configurecompiler.cmake")
set(CMAKE_OSX_DEPLOYMENT_TARGET "${_minimum}")
add_compile_options(-Werror=unguarded-availability)

set(STATIC_LIBS_ONLY ON)
add_subdirectory("${CLR_SRC_NATIVE_DIR}/minipal" minipal)
add_subdirectory("${CLR_SRC_NATIVE_DIR}/libs" libs)
