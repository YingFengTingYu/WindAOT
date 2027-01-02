# Configured out of tree with the pinned LibsNative feature probes.
cmake_minimum_required(VERSION 3.23)
project(WindAppleIO C)
if(NOT APPLE OR NOT CMAKE_OSX_DEPLOYMENT_TARGET)
    message(FATAL_ERROR "Apple I/O probes require a Darwin target and a deployment version.")
endif()
set(CLR_CMAKE_TARGET_APPLE ON)
set(CMAKE_C_FLAGS "${CMAKE_C_FLAGS} -Werror=unguarded-availability")
if(NOT CMAKE_SYSTEM_NAME STREQUAL "Darwin" OR CMAKE_SYSTEM_VARIANT STREQUAL "maccatalyst")
    # Use the upstream Apple-mobile feature set (no fork or sendfile).
    # CMake still targets the selected SDK, architecture and system.
    set(CLR_CMAKE_TARGET_IOS ON)
    set(CLR_CMAKE_TARGET_APPLE_MOBILE ON)
    # The SDK can declare fork even though the iOS kernel disallows it.
    # Preseed the check so configure.cmake's unset cannot reveal a cached 1.
    set(HAVE_FORK 0)
else()
    set(CLR_CMAKE_TARGET_OSX ON)
    # Neither an i386 executable nor a higher-deployment target can be
    # assumed runnable on the build host. Avoid the two try_run probes.
    set(HAVE_SHM_OPEN_THAT_WORKS_WELL_ENOUGH_WITH_MMAP 0)
    set(HAVE_CLOCK_REALTIME 0)
    if(CMAKE_OSX_DEPLOYMENT_TARGET VERSION_GREATER_EQUAL 10.12)
        set(HAVE_CLOCK_REALTIME 1)
    endif()
    # Require the desktop spawn flags and the ability to set a working
    # directory. Otherwise use the upstream POSIX fallback with fork.
    include(CheckCSourceCompiles)
    check_c_source_compiles([=[
        #include <spawn.h>
        int main(void) {
            posix_spawn_file_actions_t actions;
            int flags = POSIX_SPAWN_SETSID | POSIX_SPAWN_START_SUSPENDED | POSIX_SPAWN_CLOEXEC_DEFAULT;
            return flags | posix_spawn_file_actions_addchdir_np(&actions, ".");
        }
    ]=] WIND_HAVE_SPAWN_FLAGS)
    file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/spawn-flags" "${WIND_HAVE_SPAWN_FLAGS}")
endif()
include("${NATIVE}/libs/configure.cmake")

# An SDK can declare these functions even when the target predates them.
# Ask the target compiler and linker together before exposing this family.
check_c_source_compiles([=[
    #include <fcntl.h>
    #include <unistd.h>
    #include <sys/stat.h>
    int main(void) {
        return openat(0, "f", O_RDONLY) + mkdirat(0, "d", 0700) +
               unlinkat(0, "d", AT_REMOVEDIR);
    }
]=] WIND_HAVE_AT)
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/at" "${WIND_HAVE_AT}")

check_c_source_compiles([=[
    __thread int thread_id;
    int main(void) { return ++thread_id; }
]=] WIND_HAVE_THREAD_STORAGE)
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/thread-storage" "${WIND_HAVE_THREAD_STORAGE}")
