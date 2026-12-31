cmake_minimum_required(VERSION 3.20)
project(WindAtomicCapabilities LANGUAGES CXX)
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
find_package(Threads REQUIRED)
include("${CMAKE_CURRENT_SOURCE_DIR}/../../runtime/cmake/dn2cpp_atomics.cmake")

# Cross files can configure compile-only feature checks. Atomic operations
# still need an executable link, isolated from unrelated checks in the caller.
set(CMAKE_TRY_COMPILE_TARGET_TYPE STATIC_LIBRARY)
set(CMAKE_REQUIRED_LIBRARIES unrelated_check)
dn2cpp_atomic_libraries(libs Threads::Threads)
if(NOT CMAKE_TRY_COMPILE_TARGET_TYPE STREQUAL "STATIC_LIBRARY" OR
   NOT CMAKE_REQUIRED_LIBRARIES STREQUAL "unrelated_check")
    message(FATAL_ERROR "The link probe modified the calling project's checks")
endif()

add_executable(atomic-capabilities probe.cpp)
target_link_libraries(atomic-capabilities PRIVATE Threads::Threads ${libs})
enable_testing()
add_test(NAME atomic-capabilities COMMAND atomic-capabilities)
