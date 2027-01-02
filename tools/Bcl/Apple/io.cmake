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

# Keep the RFC 3542 path on every SDK that advertises it.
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
# In iPhoneOS 4.0, net/if.h needs sys/socket.h first. The upstream
# standalone header and if_msghdr2 checks both miss that prerequisite.
if(CMAKE_SYSTEM_NAME STREQUAL "iOS" AND CMAKE_OSX_DEPLOYMENT_TARGET VERSION_GREATER_EQUAL 4.0
   AND NOT WIND_HAVE_SOCKETS AND HAVE_KQUEUE AND HAVE_GETIFADDRS
   AND HAVE_GETHOSTNAME AND HAVE_GETNAMEINFO AND NOT HAVE_IN_PKTINFO)
    check_c_source_compiles([=[
        #define __APPLE_USE_RFC_2292
        #include <sys/types.h>
        #include <sys/socket.h>
        #include <netinet/in.h>
        #include <net/if.h>
        #include <netdb.h>
        #include <ifaddrs.h>
        #if defined(IP_PKTINFO) || defined(IPV6_RECVPKTINFO)
        #error Expect legacy IPv4 and IPv6 packet information options
        #endif
        int main(void) {
            struct addrinfo *addresses;
            if (getaddrinfo("localhost", 0, 0, &addresses)) return 1;
            freeaddrinfo(addresses);
            struct ifaddrs *list;
            if (getifaddrs(&list)) return 1;
            freeifaddrs(list);
            struct in6_pktinfo info = {0};
            struct msghdr msg = {0};
            char control[256];
            msg.msg_control = control;
            msg.msg_controllen = CMSG_SPACE(sizeof(info)) + CMSG_SPACE(sizeof(struct in_addr));
            if (msg.msg_controllen > sizeof(control)) return 1;
            int on = 1;
            return setsockopt(-1, IPPROTO_IPV6, IPV6_PKTINFO, &on, sizeof(on))
                + setsockopt(-1, IPPROTO_IP, IP_RECVDSTADDR, &on, sizeof(on))
                + (int)recvmsg(-1, &msg, 0) + (int)sendmsg(-1, &msg, 0)
                + (int)if_nametoindex("lo0") + (int)info.ipi6_ifindex + IFF_UP + IFF_LOOPBACK;
        }
    ]=] WIND_HAVE_RFC2292)
    if(WIND_HAVE_RFC2292)
        set(HAVE_NET_IF_H 1)
        set(WIND_HAVE_SOCKETS 1)
    endif()
endif()
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/rfc2292" "${WIND_HAVE_RFC2292}")
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/sockets" "${WIND_HAVE_SOCKETS}")

# Some device SDKs omit the interface type constants while still providing
# the address list, link-layer layout and routing statistics used by the PAL.
if(WIND_HAVE_SOCKETS AND HAVE_GETIFADDRS AND HAVE_RT_MSGHDR
   AND (HAVE_IF_MSGHDR2 OR WIND_HAVE_RFC2292)
   AND HAVE_SYS_SYSCTL_H AND CMAKE_SYSTEM_NAME MATCHES "^(iOS|tvOS|watchOS)$"
   AND NOT EXISTS "${CMAKE_OSX_SYSROOT}/usr/include/net/if_types.h")
    check_c_source_compiles([=[
        #include <sys/types.h>
        #include <sys/socket.h>
        #include <sys/sysctl.h>
        #include <sys/ioctl.h>
        #include <ifaddrs.h>
        #include <net/if.h>
        #include <net/if_dl.h>
        int main(void) {
            struct ifaddrs *list;
            if (getifaddrs(&list)) return 1;
            freeifaddrs(list);
            struct sockaddr_dl link = {0};
            struct if_msghdr2 header = {0};
            struct ifreq request = {0};
            char name[IF_NAMESIZE];
            unsigned index = if_nametoindex("lo0");
            if (!if_indextoname(index, name)) return 1;
            int mib[] = {CTL_NET, PF_ROUTE, 0, 0, NET_RT_IFLIST2, (int)index};
            size_t length = 0;
            return sysctl(mib, 6, 0, &length, 0, 0) + ioctl(-1, SIOCGIFMTU, &request)
                + link.sdl_type + (int)header.ifm_data.ifi_mtu;
        }
    ]=] WIND_HAVE_LEGACY_INTERFACES)
endif()
if(WIND_HAVE_RFC2292 AND WIND_HAVE_LEGACY_INTERFACES)
    set(HAVE_IF_MSGHDR2 1)
endif()
configure_file(Common/pal_config.h.in Common/pal_config.h)
file(WRITE "${CMAKE_CURRENT_BINARY_DIR}/legacy-interfaces" "${WIND_HAVE_LEGACY_INTERFACES}")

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
