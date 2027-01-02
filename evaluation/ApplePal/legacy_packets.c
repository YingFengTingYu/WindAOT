// Link against the --minimal --with-io archives. Use -DCHECK_RFC2292
// for the iPhoneOS 4 packet-info path, otherwise check RFC 3542.
#ifdef CHECK_RFC2292
#define __APPLE_USE_RFC_2292 1
#else
#define __APPLE_USE_RFC_3542 1
#endif

#include <sys/types.h>
#include <sys/socket.h>
#include <sys/time.h>
#include <net/if.h>
#include <netinet/in.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

// .NET 11 pal_io.h and pal_networking.h. These are System.Net enum values.
// The Darwin option and control message identifiers come from the SDK.
enum { PalLevelIP = 0, PalLevelIPv6 = 41, PalPacketInformation = 19 };
typedef struct { uint8_t *Base; uintptr_t Count; } IOVector;
typedef struct {
    uint8_t *SocketAddress;
    IOVector *IOVectors;
    uint8_t *ControlBuffer;
    int32_t SocketAddressLen, IOVectorCount, ControlBufferLen, Flags;
} MessageHeader;
typedef struct {
    uint8_t Address[16];
    uint32_t IsIPv6, ScopeId;
} IPAddress;
typedef struct {
    IPAddress Address;
    int32_t InterfaceIndex, Padding;
} IPPacketInformation;

extern int32_t SystemNative_SetSockOpt(intptr_t, int32_t, int32_t, uint8_t *, int32_t);
extern int32_t SystemNative_GetControlMessageBufferSize(int32_t, int32_t);
extern int32_t SystemNative_ReceiveMessage(intptr_t, MessageHeader *, int32_t, int64_t *);
extern int32_t SystemNative_TryGetIPPacketInformation(MessageHeader *, int32_t, IPPacketInformation *);

typedef union {
    struct sockaddr addr;
    struct sockaddr_in v4;
    struct sockaddr_in6 v6;
} Endpoint;

#define CHECK(test) do { if (!(test)) { \
    fprintf(stderr, "IPv%d failed line %d: %s\n", ipv6 ? 6 : 4, __LINE__, #test); \
    goto cleanup; \
} } while (0)

static int check_packets(int ipv6)
{
    int result = 1, receiver = -1, sender = -1;
    uint8_t *control = NULL;
    int family = ipv6 ? AF_INET6 : AF_INET;
    int level = ipv6 ? IPPROTO_IPV6 : IPPROTO_IP;
#ifdef CHECK_RFC2292
    int option = ipv6 ? IPV6_PKTINFO : IP_RECVDSTADDR;
    size_t infoSize = ipv6 ? sizeof(struct in6_pktinfo) : sizeof(struct in_addr);
#else
    int option = ipv6 ? IPV6_RECVPKTINFO : IP_PKTINFO;
    size_t infoSize = ipv6 ? sizeof(struct in6_pktinfo) : sizeof(struct in_pktinfo);
#endif
    unsigned index = if_nametoindex("lo0");
    CHECK(index != 0);
    Endpoint target = {0}, source = {0}, remote = {0};
    socklen_t addressSize = ipv6 ? sizeof(target.v6) : sizeof(target.v4);
    if (ipv6) {
        target.v6.sin6_len = sizeof(target.v6);
        target.v6.sin6_family = AF_INET6;
        target.v6.sin6_addr = in6addr_loopback;
    } else {
        target.v4.sin_len = sizeof(target.v4);
        target.v4.sin_family = AF_INET;
        target.v4.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    }
    receiver = socket(family, SOCK_DGRAM, IPPROTO_UDP);
    sender = socket(family, SOCK_DGRAM, IPPROTO_UDP);
    CHECK(receiver >= 0 && sender >= 0);
    struct timeval timeout = { .tv_sec = 3 };
    CHECK(setsockopt(receiver, SOL_SOCKET, SO_RCVTIMEO, &timeout, sizeof(timeout)) == 0);
    CHECK(setsockopt(sender, SOL_SOCKET, SO_SNDTIMEO, &timeout, sizeof(timeout)) == 0);
    CHECK(bind(receiver, &target.addr, addressSize) == 0);
    CHECK(bind(sender, &target.addr, addressSize) == 0);
    socklen_t size = addressSize;
    CHECK(getsockname(receiver, &target.addr, &size) == 0 && size == addressSize);
    CHECK(getsockname(sender, &source.addr, &size) == 0 && size == addressSize);

    int32_t enable = 1;
    CHECK(SystemNative_SetSockOpt(receiver, ipv6 ? PalLevelIPv6 : PalLevelIP, PalPacketInformation,
                                  (uint8_t *)&enable, sizeof(enable)) == 0);
    int enabled = 0;
    size = sizeof(enabled);
    CHECK(getsockopt(receiver, level, option, &enabled, &size) == 0 && size == sizeof(enabled) && enabled);
    int32_t capacity = SystemNative_GetControlMessageBufferSize(!ipv6, ipv6);
    CHECK(capacity > 0 && (size_t)capacity == CMSG_SPACE(infoSize));
    control = calloc(1, (size_t)capacity);
    CHECK(control != NULL);

    const uint8_t payload[] = {0, 42, 255, 17};
    CHECK(sendto(sender, payload, sizeof(payload), 0, &target.addr, addressSize) == sizeof(payload));
    uint8_t data[16] = {0};
    IOVector vector = {data, sizeof(data)};
    MessageHeader message = {(uint8_t *)&remote, &vector, control, sizeof(remote), 1, capacity, 0};
    int64_t received = 0;
    CHECK(SystemNative_ReceiveMessage(receiver, &message, 0, &received) == 0);
    CHECK(received == sizeof(payload) && memcmp(data, payload, sizeof(payload)) == 0);
    CHECK(message.Flags == 0 && message.SocketAddressLen == (int32_t)addressSize);
    CHECK(remote.addr.sa_family == family);
    if (ipv6) {
        CHECK(remote.v6.sin6_port == source.v6.sin6_port && IN6_IS_ADDR_LOOPBACK(&remote.v6.sin6_addr));
    } else {
        CHECK(remote.v4.sin_port == source.v4.sin_port && remote.v4.sin_addr.s_addr == htonl(INADDR_LOOPBACK));
    }

    CHECK(message.ControlBufferLen >= (int32_t)CMSG_LEN(infoSize) && message.ControlBufferLen <= capacity);
    struct cmsghdr *header = (struct cmsghdr *)control;
    CHECK(header->cmsg_level == level && header->cmsg_type == (ipv6 ? IPV6_PKTINFO : option));
    CHECK(header->cmsg_len == CMSG_LEN(infoSize));
    IPPacketInformation packet = {0};
    CHECK(SystemNative_TryGetIPPacketInformation(&message, !ipv6, &packet) == 1);
    CHECK(packet.InterfaceIndex > 0 && (unsigned)packet.InterfaceIndex == index);
    CHECK(packet.Address.IsIPv6 == (uint32_t)ipv6);
    if (ipv6) {
        CHECK(memcmp(packet.Address.Address, &target.v6.sin6_addr, sizeof(target.v6.sin6_addr)) == 0);
    } else {
        CHECK(memcmp(packet.Address.Address, &target.v4.sin_addr, sizeof(target.v4.sin_addr)) == 0);
    }
    result = 0;
cleanup:
    free(control);
    if (sender >= 0) close(sender);
    if (receiver >= 0) close(receiver);
    return result;
}

int main(void)
{
    if (check_packets(0) || check_packets(1)) return 1;
    puts("PASS Darwin IPv4 and IPv6 loopback packet data, addresses and interface indices");
    return 0;
}
