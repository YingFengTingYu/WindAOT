// Android user-space checks. QEMU still uses the host Linux kernel.
#include <android/api-level.h>
#include "record.h"
#include <cerrno>
#include <cstddef>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <pthread.h>
#include <stdexcept>
#include <sys/stat.h>
#include <sys/utsname.h>
#include <time.h>
#include <unistd.h>
#ifdef CHECK_DSO
#include <dlfcn.h>
#endif

#if !defined(__ANDROID__) || !defined(__BIONIC__) || __ANDROID_API__ != 24
#error Build with Android NDK API 24
#endif

#if defined(__aarch64__)
#define GUEST_ABI "arm64-v8a"
#elif defined(__arm__) && __ARM_ARCH >= 7 && !defined(__ARM_PCS_VFP)
#define GUEST_ABI "armeabi-v7a"
#elif defined(__i386__)
#define GUEST_ABI "x86"
#elif defined(__x86_64__)
#define GUEST_ABI "x86_64"
#else
#error Unexpected Android ABI
#endif

#define CHECK(expr) do { if (!(expr)) { \
    std::fprintf(stderr, "failed at line %d: %s, errno=%d\n", __LINE__, #expr, errno); \
    return 1; } } while (false)

#ifdef CHECK_DSO
static std::uint64_t increment(std::uint64_t x) {
    return x + 1;
}

static int check_dso() {
    Dl_info info;
    void* symbol = dlsym(RTLD_DEFAULT, "pthread_barrier_wait");
    CHECK(symbol && dladdr(symbol, &info) && info.dli_fname);
    std::printf("libc=%s\n", info.dli_fname);
    void* module = dlopen("./librecord.so", RTLD_NOW | RTLD_LOCAL);
    if (!module) {
        std::fprintf(stderr, "dlopen: %s\n", dlerror());
        return 1;
    }
    auto change = reinterpret_cast<decltype(&change_record)>(dlsym(module, "change_record"));
    CHECK(change);
    Record input{9, UINT64_C(0x12345678ffffffff), module, 511};
    Record output = change(input, increment);
    CHECK(output.tag == 9 && output.value == UINT64_C(0x1234567900000000));
    CHECK(output.address == module && output.tail == 520 && input.tail == 511);
    CHECK(dlclose(module) == 0);
    std::puts("PASS dlopen dlsym callback struct-return dlclose");
    return 0;
}
#endif

static thread_local int local = 17;

struct Job {
    pthread_barrier_t gate;
    pthread_t parent;
    Record result;
    bool separate;
    int barrier;
};

static void* worker(void* arg) {
    Job* job = static_cast<Job*>(arg);
    job->separate = !pthread_equal(pthread_self(), job->parent) && local == 17;
    local = 23;
    job->barrier = pthread_barrier_wait(&job->gate);
    try {
        throw std::runtime_error("worker");
    } catch (const std::exception& error) {
        if (std::strcmp(error.what(), "worker") == 0 && local == 23) {
            job->result = Record{7, UINT64_C(0x1020304050607080), arg, 513};
        }
    }
    return arg;
}

static int check_file() {
    char name[] = "bionic-XXXXXX";
    int fd = mkstemp(name);
    CHECK(fd >= 0);
    CHECK(unlink(name) == 0);
    const char payload[] = "ABI \xe4\xb8\xad\0data";
    char bytes[sizeof(payload)] = {};
    struct stat st;
    CHECK(write(fd, payload, sizeof(payload)) == sizeof(payload));
    CHECK(fstat(fd, &st) == 0 && S_ISREG(st.st_mode) && st.st_size == sizeof(payload));
    CHECK(pread(fd, bytes, sizeof(bytes), 0) == sizeof(bytes));
    CHECK(close(fd) == 0 && std::memcmp(bytes, payload, sizeof(bytes)) == 0);
    return 0;
}

int main() {
    struct utsname kernel;
    struct timespec mono;
    CHECK(uname(&kernel) == 0 && std::strcmp(kernel.sysname, "Linux") == 0);
    CHECK(clock_gettime(CLOCK_MONOTONIC, &mono) == 0 && mono.tv_nsec >= 0 && mono.tv_nsec < 1000000000);
    const std::uint16_t endian = 1;
    CHECK(*reinterpret_cast<const unsigned char*>(&endian) == 1);
    CHECK(check_file() == 0);
#ifdef CHECK_DSO
    CHECK(check_dso() == 0);
#endif

    local = 31;
    Job* job = new Job();
    job->parent = pthread_self();
    CHECK(pthread_barrier_init(&job->gate, nullptr, 2) == 0);
    pthread_t thread;
    CHECK(pthread_create(&thread, nullptr, worker, job) == 0);
    int barrier = pthread_barrier_wait(&job->gate);
    void* returned = nullptr;
    CHECK(pthread_join(thread, &returned) == 0 && returned == job);
    CHECK((barrier == PTHREAD_BARRIER_SERIAL_THREAD && job->barrier == 0) ||
          (barrier == 0 && job->barrier == PTHREAD_BARRIER_SERIAL_THREAD));
    CHECK(pthread_barrier_destroy(&job->gate) == 0);
    CHECK(job->separate && local == 31);
    CHECK(job->result.tag == 7 && job->result.value == UINT64_C(0x1020304050607080));
    CHECK(job->result.address == job && job->result.tail == 513);
    delete job;

    std::printf("abi=%s targetApi=%d pointer=%zu long=%zu longDouble=%zu time=%zu off=%zu stat=%zu "
                "record=%zu align=%zu value=%zu address=%zu tail=%zu endian=little\n",
                GUEST_ABI, __ANDROID_API__, sizeof(void*), sizeof(long), sizeof(long double), sizeof(time_t),
                sizeof(off_t), sizeof(struct stat), sizeof(Record), alignof(Record),
                offsetof(Record, value), offsetof(Record, address), offsetof(Record, tail));
    std::printf("uname=%s machine=%s release=%s\n", kernel.sysname, kernel.machine, kernel.release);
    std::puts("PASS pthread barrier tls exception allocation file monotonic");
    return 0;
}
