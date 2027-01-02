// Link separately against the macOS --minimal --with-io archives. Only this
// test executable supplies sysctl. legacy_interfaces.c exercises live lo0.
#include <sys/types.h>
#include <sys/socket.h>
#include <sys/sysctl.h>
#include <net/if.h>
#include <net/route.h>
#include <stdint.h>
#include <stdio.h>
#include <string.h>

typedef struct {
    uint64_t queue, mtu, speed, inPackets, inErrors, outPackets, outErrors, inBytes, outBytes;
    uint64_t inMulticast, outMulticast, inDrops, inNoProto, flags;
} NativeIPInterfaceStatistics;

extern int32_t SystemNative_GetNativeIPInterfaceStatistics(char *, NativeIPInterfaceStatistics *);

static struct if_msghdr2 records[3];
static size_t estimate = sizeof(records), returned;
static unsigned indexOfLoopback;

int sysctl(int *mib, u_int count, void *data, size_t *length, void *value, size_t size)
{
    if (count != 6 || mib[0] != CTL_NET || mib[1] != PF_ROUTE || mib[4] != NET_RT_IFLIST2 ||
        mib[5] != (int)indexOfLoopback || value || size)
        return -1;
    if (!data) {
        *length = estimate;
        return 0;
    }
    if (*length != sizeof(records)) return -1;
    // Leave a complete matching record past the reported end for the
    // no-match cases. The PAL must ignore even a valid-looking tail.
    memcpy(data, records, sizeof(records));
    *length = returned;
    return 0;
}

static int noMatch(size_t length)
{
    NativeIPInterfaceStatistics stats, empty = {0};
    memset(&stats, 0xff, sizeof(stats));
    returned = length;
    return SystemNative_GetNativeIPInterfaceStatistics("lo0", &stats) == -1 &&
           memcmp(&stats, &empty, sizeof(stats)) == 0;
}

#define CHECK(test) do { if (!(test)) { fprintf(stderr, "Failed line %d: %s\n", __LINE__, #test); return 1; } } while (0)

int main(void)
{
    indexOfLoopback = if_nametoindex("lo0");
    CHECK(indexOfLoopback > 0 && indexOfLoopback < UINT16_MAX);
    const struct if_msghdr2 match = {
        .ifm_msglen = sizeof(match), .ifm_type = RTM_IFINFO2,
        .ifm_index = (uint16_t)indexOfLoopback, .ifm_data.ifi_mtu = 1234
    };
    records[0] = records[1] = records[2] = match;
    estimate = 0;
    CHECK(noMatch(0));
    estimate = sizeof(records);
    CHECK(noMatch(0));
    CHECK(noMatch(1));
    CHECK(noMatch(sizeof(match) - 1));
    ++records[0].ifm_index;
    CHECK(noMatch(sizeof(match)));
    records[1].ifm_type = RTM_NEWADDR;
    CHECK(noMatch(2 * sizeof(match)));

    NativeIPInterfaceStatistics stats = {0};
    returned = sizeof(records);
    CHECK(SystemNative_GetNativeIPInterfaceStatistics("lo0", &stats) == 0 && stats.mtu == 1234);
    struct ifa_msghdr address = { .ifam_msglen = sizeof(address), .ifam_type = RTM_NEWADDR };
    memcpy(records, &address, sizeof(address));
    memcpy((unsigned char *)records + sizeof(address), &match, sizeof(match));
    returned = sizeof(address) + sizeof(match);
    stats.mtu = 0;
    CHECK(SystemNative_GetNativeIPInterfaceStatistics("lo0", &stats) == 0 && stats.mtu == 1234);
    records[0].ifm_msglen = 0;
    CHECK(noMatch(sizeof(records)));
    puts("PASS Darwin interface record bounds and selection");
    return 0;
}
