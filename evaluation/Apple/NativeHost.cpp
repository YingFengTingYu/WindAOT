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
extern "C" int32_t VerifyThread();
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
    auto VerifyThread = reinterpret_cast<int32_t(*)()>(dlsym(handle, "VerifyThread"));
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
    if (VerifyThread() != 1) return 11;
    // Repeat after join so an OS thread ID reused by the next native caller
    // cannot inherit either slot from its predecessor.
    for (int i = 0; i < 4; ++i) {
        bool clean = false;
        std::thread worker([&] { clean = VerifyThread() == 1 && VerifyThread() == 2; });
        worker.join();
        if (!clean) return 12;
    }
    if (VerifyThread() != 2) return 13;
#endif
#ifdef WIND_DYNAMIC
    if (dlclose(handle)) return 8;
#endif
    std::puts("PASS Apple native library");
    return 0;
}
