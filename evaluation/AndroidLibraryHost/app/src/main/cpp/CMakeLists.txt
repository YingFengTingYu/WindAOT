cmake_minimum_required(VERSION 3.18)
project(LibraryHost LANGUAGES CXX)

option(NATIVE_AOT "Load an official NativeAOT shared library" OFF)
add_library(host SHARED host.cpp)
set_target_properties(host PROPERTIES CXX_STANDARD 11 CXX_STANDARD_REQUIRED YES
    CXX_EXTENSIONS NO CXX_VISIBILITY_PRESET hidden)
target_compile_definitions(host PRIVATE NATIVE_AOT=$<BOOL:${NATIVE_AOT}>)
target_link_libraries(host PRIVATE android dl log)
