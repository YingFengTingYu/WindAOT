# Configured out of tree with the pinned LibsNative feature probes.
cmake_minimum_required(VERSION 3.23)
project(WindAppleIO C)
if(NOT APPLE OR NOT CMAKE_OSX_DEPLOYMENT_TARGET)
    message(FATAL_ERROR "Apple I/O probes require a Darwin target and a deployment version.")
endif()
set(CLR_CMAKE_TARGET_APPLE ON)
set(CMAKE_C_FLAGS "${CMAKE_C_FLAGS} -Werror=unguarded-availability")
include(CheckCSourceCompiles)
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
    # Require the desktop spawn flags and the ability to set a working
    # directory. Otherwise use the upstream POSIX fallback with fork.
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

# Older SDKs declared connectx and disconnectx without availability
# annotations. Leave the upstream link checks in place above these floors.
if((CLR_CMAKE_TARGET_OSX AND CMAKE_OSX_DEPLOYMENT_TARGET VERSION_LESS 10.11) OR
   (CMAKE_SYSTEM_NAME STREQUAL "iOS" AND CMAKE_OSX_DEPLOYMENT_TARGET VERSION_LESS 9.0))
    set(HAVE_CONNECTX 0)
    set(HAVE_DISCONNECTX 0)
endif()

# Check calls, not just symbol addresses. Taking the address of a weakly
# imported function can succeed when an unguarded call would be invalid.
check_c_source_compiles([=[
    #include <sys/stat.h>
    #include <fcntl.h>
    int main(void) { return utimensat(AT_FDCWD, ".", 0, AT_SYMLINK_NOFOLLOW); }
]=] HAVE_UTIMENSAT)
check_c_source_compiles([=[
    #include <sys/stat.h>
    int main(void) { return futimens(0, 0); }
]=] HAVE_FUTIMENS)
check_c_source_compiles([=[
    #include <time.h>
    int main(void) { return clock_gettime_nsec_np(CLOCK_MONOTONIC) == 0; }
]=] HAVE_CLOCK_GETTIME_NSEC_NP)
include("${NATIVE}/libs/configure.cmake")

# The upstream mobile configuration assumes clock_gettime. The older
# targets of this standalone build use pal_datetime.c's gettimeofday path.
check_c_source_compiles([=[
    #include <time.h>
    int main(void) {
        struct timespec t;
        return clock_gettime(CLOCK_REALTIME, &t);
    }
]=] WIND_HAVE_CLOCK_REALTIME)
set(HAVE_CLOCK_REALTIME "${WIND_HAVE_CLOCK_REALTIME}")
configure_file(Common/pal_config.h.in Common/pal_config.h)

# The first iPhone SDKs only support the older RFC 2292 packet-info
# options. Do not advertise the pinned socket PAL on those SDKs.
if(HAVE_NET_IF_H AND HAVE_KQUEUE)
    check_c_source_compiles([=[
        #define __APPLE_USE_RFC_3542
        #include <sys/socket.h>
        #include <netinet/in.h>
        #include <net/if.h>
        int main(void) {
            return (IFF_UP | IFF_LOOPBACK | IPV6_RECVPKTINFO) == if_nametoindex("lo0");
        }
    ]=] WIND_HAVE_SOCKETS)
endif()
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/sockets" "${WIND_HAVE_SOCKETS}")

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
check_c_source_compiles([=[
    #include <stdint.h>
    #include <pthread.h>
    int main(void) {
        uint64_t id;
        return pthread_threadid_np(pthread_self(), &id);
    }
]=] WIND_HAVE_PTHREAD_THREADID)
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/thread-id" "${WIND_HAVE_PTHREAD_THREADID}")
