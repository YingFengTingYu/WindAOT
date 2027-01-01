// Reuse the managed native-library fixture on both Darwin ABIs. A static
// host must link with only the packaged .a and the advertised system inputs.
#include <cstdint>
#include <cstdio>
#include <thread>
#ifdef WIND_DYNAMIC
#include <dlfcn.h>
#else
extern "C" int32_t Visit(char16_t*);
extern "C" int32_t VisitCount();
extern "C" char16_t Echo(uint8_t, int8_t, uint16_t, int16_t, uint8_t, char16_t);
#ifdef WIND_EXPECT_PLATFORM
extern "C" int32_t VerifyPlatform();
extern "C" int32_t VerifyThread(int32_t worker);
#endif
#endif

int main(int argc, char** argv)
{
#ifdef WIND_DYNAMIC
    if (argc != 2) return 1;
    void* handle = dlopen(argv[1], RTLD_NOW | RTLD_LOCAL);
    if (!handle) { std::puts(dlerror()); return 2; }
    if (dlsym(handle, "main") || dlsym(handle, "__managed__Main")) return 3;
    auto Visit = reinterpret_cast<int32_t(*)(char16_t*)>(dlsym(handle, "Visit"));
    auto VisitCount = reinterpret_cast<int32_t(*)()>(dlsym(handle, "VisitCount"));
    auto Echo = reinterpret_cast<char16_t(*)(uint8_t, int8_t, uint16_t, int16_t, uint8_t, char16_t)>(
        dlsym(handle, "Echo"));
    if (!Visit || !VisitCount || !Echo) return 4;
#ifdef WIND_EXPECT_PLATFORM
    auto VerifyPlatform = reinterpret_cast<int32_t(*)()>(dlsym(handle, "VerifyPlatform"));
    auto VerifyThread = reinterpret_cast<int32_t(*)(int32_t)>(dlsym(handle, "VerifyThread"));
    if (!VerifyPlatform || !VerifyThread) return 9;
#endif
#else
    (void)argc;
    (void)argv;
#endif
    int32_t a = 0, b = 0;
    char16_t x = u'雪', y = u'雪';
    std::thread first([&] { a = Visit(&x); });
    std::thread second([&] { b = Visit(&y); });
    first.join();
    second.join();
    if (x != u'雨' || y != u'雨' || !((a == 1 && b == 2) || (a == 2 && b == 1))) return 5;
    if (VisitCount() != 2) return 6;
    if (Echo(240, -9, 51000, -1800, 1, u'雪') != u'雪' ||
        Echo(240, -9, 51000, -1800, 0, u'雪') != 0) return 7;
#ifdef WIND_EXPECT_PLATFORM
    if (VerifyPlatform() != WIND_EXPECT_PLATFORM) return 10;
    if (VerifyThread(0) != 1) return 11;
    auto enterTwice = [&] {
        int32_t result = VerifyThread(1);
        return result == 1 ? VerifyThread(1) : result;
    };
    // The managed worker waits until both callers are inside timed Join.
    // Its exit must wake both, and each must be able to join it again.
    int32_t ownerResult = 0, firstResult = 0, secondResult = 0;
    std::thread owner([&] { ownerResult = enterTwice(); });
    std::thread firstJoiner([&] { firstResult = VerifyThread(2); });
    std::thread secondJoiner([&] { secondResult = VerifyThread(3); });
    owner.join();
    firstJoiner.join();
    secondJoiner.join();
    if (ownerResult != 2 || firstResult != 1 || secondResult != 1) {
        std::fprintf(stderr, "Concurrent Join returned %d, %d, %d\n",
                     static_cast<int>(ownerResult), static_cast<int>(firstResult), static_cast<int>(secondResult));
        return 14;
    }
    // Repeat after join so an OS thread ID reused by the next native caller
    // cannot inherit either slot from its predecessor.
    for (int i = 0; i < 3; ++i) {
        bool clean = false;
        std::thread worker([&] { clean = enterTwice() == 2; });
        worker.join();
        if (!clean) return 12;
    }
    const int32_t result = VerifyThread(0);
    if (result != 2) {
        std::fprintf(stderr, "VerifyThread after worker exit returned %d\n", static_cast<int>(result));
        return 13;
    }
#endif
#ifdef WIND_DYNAMIC
    if (dlclose(handle)) return 8;
#endif
    std::puts("PASS Apple native library");
    return 0;
}
