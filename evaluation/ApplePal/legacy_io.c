// Link directly against a --minimal --with-io pack. These declarations mirror
// the pinned pal_time, pal_datetime, pal_threading and pal_networking headers.
#include <netinet/in.h>
#include <pthread.h>
#include <stdint.h>
#include <stdio.h>
#include <sys/socket.h>
#include <time.h>
#include <unistd.h>

extern int64_t SystemNative_GetTimestamp(void);
extern int64_t SystemNative_GetLowResolutionTimestamp(void);
extern int64_t SystemNative_GetSystemTimeAsTicks(void);
extern uint64_t SystemNative_GetUInt64OSThreadId(void);
typedef struct LowLevelMonitor LowLevelMonitor;
extern LowLevelMonitor *SystemNative_LowLevelMonitor_Create(void);
extern void SystemNative_LowLevelMonitor_Acquire(LowLevelMonitor *);
extern int32_t SystemNative_LowLevelMonitor_TimedWait(LowLevelMonitor *, int32_t);
extern void SystemNative_LowLevelMonitor_Release(LowLevelMonitor *);
extern void SystemNative_LowLevelMonitor_Destroy(LowLevelMonitor *);

#define CHECK(test) do { if (!(test)) { fprintf(stderr, "Failed line %d: %s\n", __LINE__, #test); return 1; } } while (0)

static void *get_thread_id(void *id)
{
    *(uint64_t *)id = SystemNative_GetUInt64OSThreadId();
    return NULL;
}

#ifdef CHECK_PLAIN_CONNECT
extern int32_t SystemNative_CreateSocketEventPort(intptr_t *);
extern int32_t SystemNative_CloseSocketEventPort(intptr_t);
extern int32_t SystemNative_Connectx(intptr_t, uint8_t *, int32_t, uint8_t *, int32_t, int32_t, int *);

static int check_plain_connect(void)
{
    intptr_t queue = -1;
    CHECK(SystemNative_CreateSocketEventPort(&queue) == 0 && queue >= 0);
    CHECK(SystemNative_CloseSocketEventPort(queue) == 0);
    int server = socket(AF_INET, SOCK_STREAM, 0);
    int client = socket(AF_INET, SOCK_STREAM, 0);
    CHECK(server >= 0 && client >= 0);
    struct sockaddr_in address = {0};
    address.sin_len = sizeof(address);
    address.sin_family = AF_INET;
    address.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    socklen_t size = sizeof(address);
    CHECK(bind(server, (struct sockaddr *)&address, size) == 0);
    CHECK(listen(server, 1) == 0);
    CHECK(getsockname(server, (struct sockaddr *)&address, &size) == 0);
    int sent = -1;
    uint8_t data = 0x5a;
    CHECK(SystemNative_Connectx(client, (uint8_t *)&address, size, &data, 1, 0, &sent) == 0);
    CHECK(sent == 0);
    int peer = accept(server, NULL, NULL);
    CHECK(peer >= 0);
    CHECK(write(client, &data, 1) == 1 && shutdown(client, SHUT_WR) == 0);
    uint8_t received;
    CHECK(read(peer, &received, 1) == 1 && received == data);
    CHECK(read(peer, &received, 1) == 0);
    CHECK(close(peer) == 0 && close(client) == 0 && close(server) == 0);
    puts("PASS kqueue and plain connect initial byte count");
    return 0;
}
#endif

int main(void)
{
    uint64_t main_id = SystemNative_GetUInt64OSThreadId(), other_id = 0;
    pthread_t worker;
    CHECK(pthread_create(&worker, NULL, get_thread_id, &other_id) == 0);
    CHECK(pthread_join(worker, NULL) == 0);
    CHECK(main_id && other_id && main_id != other_id && main_id == SystemNative_GetUInt64OSThreadId());
    time_t before = time(NULL);
    int64_t now = SystemNative_GetSystemTimeAsTicks() / 10000000;
    CHECK(before <= now && now <= time(NULL));
    LowLevelMonitor *monitor = SystemNative_LowLevelMonitor_Create();
    CHECK(monitor);
    SystemNative_LowLevelMonitor_Acquire(monitor);
    int64_t start = SystemNative_GetTimestamp();
    int64_t low = SystemNative_GetLowResolutionTimestamp();
    CHECK(!SystemNative_LowLevelMonitor_TimedWait(monitor, 20));
    int64_t end = SystemNative_GetTimestamp();
    CHECK(start > 0 && end - start >= 10000000);
    CHECK(start / 1000000 <= low && low <= end / 1000000 && SystemNative_GetLowResolutionTimestamp() > low);
    SystemNative_LowLevelMonitor_Release(monitor);
    SystemNative_LowLevelMonitor_Destroy(monitor);
    puts("PASS thread identities, timed wait and clocks");
#ifdef CHECK_PLAIN_CONNECT
    return check_plain_connect();
#else
    return 0;
#endif
}
