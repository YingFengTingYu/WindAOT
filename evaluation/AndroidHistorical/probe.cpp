// Native Android ABI smoke test. The entry is linked both into a DSO and a static executable.
#include <android/api-level.h>
#include "dn2cpp_process_architecture.h"
#include "dn2cpp_wide_product.h"
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <pthread.h>
#include <sys/stat.h>
#include <sys/uio.h>
#include <thread>
#include <time.h>
#include <unistd.h>

#if !defined(__ANDROID__) || !defined(__BIONIC__) || __BYTE_ORDER__ != __ORDER_LITTLE_ENDIAN__
#error Expected little-endian Bionic
#elif defined(__arm__) && defined(__ARM_ARCH_5TE__) && defined(__SOFTFP__) && !defined(__ARM_PCS_VFP)
#define ABI "armeabi"
#elif defined(__mips__) && __mips == 32 && __mips_isa_rev == 1 && defined(__mips_hard_float)
#define ABI "mips"
#elif defined(__mips__) && __mips == 64 && __mips_isa_rev == 6 && defined(__mips_hard_float) && defined(__mips_nan2008)
#define ABI "mips64"
#else
#error Unexpected CPU or floating point ABI
#endif

#define CHECK(expr) do { if (!(expr)) { \
    std::fprintf(stderr, "failed at %d: %s\n", __LINE__, #expr); \
    return 1; } } while (false)

static thread_local int slot = 17;

// A foreign thread must be able to locate its stack before GC registration.
static bool stack_range() {
    pthread_attr_t attr;
    if (pthread_getattr_np(pthread_self(), &attr)) return false;
    void* base = nullptr;
    size_t size = 0;
    int error = pthread_attr_getstack(&attr, &base, &size);
    pthread_attr_destroy(&attr);
    auto sp = reinterpret_cast<uintptr_t>(&attr);
    auto lo = reinterpret_cast<uintptr_t>(base);
    return !error && base && sp >= lo && sp - lo < size;
}

#if defined(__mips__) && defined(__LP64__)
bool check_n64(int fd, const char* path);
#endif

// Keep both operands runtime values so old compilers must link checked multiplication.
static bool checked_products() {
    const volatile struct { int64_t a, b; bool overflow; } cases[] = {
        {INT64_MIN, 0, false}, {INT64_MIN, 1, false}, {INT64_MIN, -1, true}, {-1, INT64_MIN, true},
        {INT64_MAX, 1, false}, {INT64_MAX, 2, true}, {INT64_MIN / 2, 2, false}, {INT64_MIN / 2 - 1, 2, true},
        {-3037000499LL, -3037000499LL, false}, {-3037000500LL, -3037000500LL, true},
    };
    for (const auto& row : cases) {
        const int64_t a = row.a, b = row.b;
        int64_t value = a;
        int left = 0, right = 0, out = 0;
        bool overflow = dn2cpp_mul_overflow_i64((++left, value), (++right, b), (++out, &value));
        if (left != 1 || right != 1 || out != 1 || overflow != row.overflow ||
            uint64_t(value) != uint64_t(a) * uint64_t(b)) return false;
    }
    return true;
}

extern "C" __attribute__((visibility("default"))) int historical_probe(float x, double y, bool check_stat) {
    CHECK(std::strcmp(DN2CPP_PROCESS_RID("android-"), "windaot-experimental-android-" ABI) == 0);
    CHECK(checked_products());
    CHECK(x * y == -7.5);
    std::atomic<int8_t> flag{0};
    std::atomic<uint32_t> small{0};
    std::atomic<uint64_t> large{0xffffffffULL};
    std::atomic<void*> root{nullptr};
    slot = 29;
    bool separate = false;
    bool caught = false;
    auto increment = [&] {
        for (int i = 0; i != 1024; ++i) {
            small.fetch_add(1, std::memory_order_relaxed);
            large.fetch_add(1, std::memory_order_relaxed);
        }
    };
    std::thread worker([&] {
        separate = slot == 17 && stack_range();
        slot = 31;
        try { throw slot; }
        catch (int value) { caught = value == 31; }
        increment();
        int8_t expected = 0;
        if (flag.compare_exchange_strong(expected, 1) && slot == 31)
            root.store(&small, std::memory_order_release);
    });
    increment();
    worker.join();
    CHECK(separate && caught && slot == 29 && flag.load() == 1);
    CHECK(root.exchange(nullptr, std::memory_order_acquire) == &small);
    CHECK(small.load() == 2048 && large.load() == 0x1000007ffULL);

    timespec clock{};
    CHECK(clock_gettime(CLOCK_MONOTONIC, &clock) == 0 && clock.tv_nsec >= 0 && clock.tv_nsec < 1000000000);
    char name[] = "historical-XXXXXX";
    int fd = mkstemp(name);
    CHECK(fd >= 0);
    struct stat st{};
    const off64_t far = (off64_t(1) << 32) + 3;
    char bytes[2]{};
    bool file_ok = write(fd, "AB", 2) == 2 && lseek64(fd, far, SEEK_SET) == far &&
                   lseek64(fd, 0, SEEK_END) == 2 && lseek64(fd, 0, SEEK_SET) == 0 &&
                   read(fd, bytes, sizeof(bytes)) == 2 && bytes[0] == 'A' && bytes[1] == 'B';
#if defined(__mips__) && defined(__LP64__)
    if (!check_stat) file_ok = file_ok && check_n64(fd, name);
#endif
    CHECK(unlink(name) == 0);
    if (check_stat) file_ok = file_ok && fstat(fd, &st) == 0;
    CHECK(close(fd) == 0 && file_ok);

    std::printf("abi=%s api=%d ptr=%zu long=%zu pthread=%zu time=%zu timespec=%zu nsec_at=%zu "
                "off=%zu off64=%zu stat=%zu mode_at=%zu size_at=%zu size_width=%zu iovec=%zu len_at=%zu\n",
                ABI, __ANDROID_API__, sizeof(void*), sizeof(long), sizeof(pthread_t), sizeof(time_t),
                sizeof(timespec), offsetof(timespec, tv_nsec), sizeof(off_t), sizeof(off64_t),
                sizeof(st), offsetof(struct stat, st_mode), offsetof(struct stat, st_size), sizeof(st.st_size),
                sizeof(iovec), offsetof(iovec, iov_len));
    std::printf("lockfree i8=%d i32=%d i64=%d ptr=%d\n",
                flag.is_lock_free(), small.is_lock_free(), large.is_lock_free(), root.is_lock_free());
    std::puts("PASS thread stack tls exception atomics clock file seek64");
    if (!check_stat) return 0;
    // A successful fstat syscall alone does not establish the userspace layout.
    bool matched = st.st_size == 2 && S_ISREG(st.st_mode);
    std::printf("%s fstat expected=2 observed=%lld\n", matched ? "PASS" : "FAIL",
                static_cast<long long>(st.st_size));
    return matched ? 0 : 2;
}
