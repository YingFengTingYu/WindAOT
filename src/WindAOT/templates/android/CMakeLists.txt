cmake_minimum_required(VERSION 3.22.1)
set(ANDROID_STL c++_static CACHE STRING "Use the NDK static C++ runtime")
set(ANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES ON CACHE BOOL "Use the runtime page size")
include("${CMAKE_CURRENT_SOURCE_DIR}/native/runtime/cmake/WindConfiguration.cmake")
project(WindAOTAndroid LANGUAGES C CXX)

string(REPLACE "," ";" exported_abis "@ABIS@")
if(NOT ANDROID OR NOT ANDROID_ABI IN_LIST exported_abis)
    message(FATAL_ERROR "Choose an exported Android ABI (@ABIS@) and the Android NDK toolchain.")
endif()
if(NOT ANDROID_STL STREQUAL "c++_static" OR NOT ANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES)
    message(FATAL_ERROR "This export requires c++_static and ANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON.")
endif()

# Some NDKs silently remap requests, for example API 25 to API 24.
if(DEFINED ANDROID_NATIVE_API_LEVEL AND NOT ANDROID_NATIVE_API_LEVEL STREQUAL "@MIN_SDK@")
    message(FATAL_ERROR "minSdk @MIN_SDK@ resolved to native API ${ANDROID_NATIVE_API_LEVEL}. "
        "Re-export with a minSdk that the selected NDK supports without remapping.")
endif()
include(CheckCXXSourceCompiles)
unset(windaot_api_matches CACHE)
check_cxx_source_compiles("
    #if !defined(__ANDROID_API__) || __ANDROID_API__ != @MIN_SDK@
    #error Native target must match the manifest
    #endif
    int main() { return 0; }" windaot_api_matches)
if(NOT windaot_api_matches)
    message(FATAL_ERROR "The Android compiler must target minSdk @MIN_SDK@. Check the NDK and platform.")
endif()

if(CMAKE_SIZEOF_VOID_P EQUAL 8)
    add_link_options("-Wl,-z,max-page-size=16384" "-Wl,-z,common-page-size=16384")
endif()
add_subdirectory("native/${ANDROID_ABI}")
