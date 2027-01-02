// Link with the --minimal --with-io archives. These layouts follow .NET 11's
// pal_interfaceaddresses.h and pal_networkstatistics.h. Inspect only lo0.
#include <sys/socket.h>
#include <net/if.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#if __has_include(<net/if_types.h>)
#include <net/if_types.h>
#else
#include "../../tools/Bcl/Apple/legacy_if_types.h"
#endif

typedef struct {
    char name[16];
    int64_t speed;
    uint32_t index;
    int32_t mtu;
    uint16_t type;
    uint8_t state, length, address[12], multicast, padding[3];
} NetworkInterfaceInfo;

typedef struct {
    uint32_t index;
    uint8_t address[16], length, prefix, padding[2];
} IpAddressInfo;

typedef struct {
    uint64_t queue, mtu, speed, inPackets, inErrors, outPackets, outErrors, inBytes, outBytes;
    uint64_t inMulticast, outMulticast, inDrops, inNoProto, flags;
} NativeIPInterfaceStatistics;

extern uint16_t MapHardwareType(uint16_t);
extern int32_t SystemNative_GetNetworkInterfaces(int32_t *, NetworkInterfaceInfo **, int32_t *, IpAddressInfo **);
extern int32_t SystemNative_GetNativeIPInterfaceStatistics(char *, NativeIPInterfaceStatistics *);

#define CHECK(test) do { if (!(test)) { fprintf(stderr, "Failed line %d: %s\n", __LINE__, #test); return 1; } } while (0)

int main(void)
{
    CHECK(MapHardwareType(IFT_ETHER) == 6 && MapHardwareType(IFT_PPP) == 23);
    CHECK(MapHardwareType(IFT_LOOP) == 24 && MapHardwareType(IFT_SLIP) == 28);
    CHECK(MapHardwareType(IFT_MODEM) == 48 && MapHardwareType(UINT16_MAX) == 1);

    char name[] = "lo0";
    unsigned index = if_nametoindex(name);
    CHECK(index != 0);
    NativeIPInterfaceStatistics stats = {0};
    CHECK(SystemNative_GetNativeIPInterfaceStatistics(name, &stats) == 0 && stats.mtu > 0);
    int32_t count = 0, addresses = 0;
    NetworkInterfaceInfo *interfaces = NULL;
    IpAddressInfo *ips = NULL;
    CHECK(SystemNative_GetNetworkInterfaces(&count, &interfaces, &addresses, &ips) == 0);
    int foundLink = 0, foundAddress = 0;
    for (int32_t i = 0; i < count; ++i)
        if (interfaces[i].index == index && interfaces[i].type == 24 &&
            interfaces[i].mtu > 0 && (uint64_t)interfaces[i].mtu == stats.mtu)
            foundLink = 1;
    const uint8_t loopback[] = {127, 0, 0, 1};
    for (int32_t i = 0; i < addresses; ++i)
        if (ips[i].index == index && ips[i].length == 4 && ips[i].prefix == 8 &&
            !memcmp(ips[i].address, loopback, sizeof(loopback)))
            foundAddress = 1;
    free(interfaces); // The PAL returns both lists in one allocation.
    CHECK(foundLink && foundAddress);
    puts("PASS Darwin link types, loopback address and interface MTU");
    return 0;
}
