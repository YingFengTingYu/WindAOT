#include <android/log.h>
#include <cstdio>
#include <cstdint>
#include <initializer_list>
#include <dlfcn.h>
#include <pthread.h>
#include <riscv_vector.h>
#include <sys/auxv.h>

static_assert(sizeof(void*) == 8 && __ANDROID_API__ == 35, "Expected Android riscv64 API 35");

static void* worker(void* p) {
    *static_cast<int*>(p) = 42;
    return p;
}

static int probe() {
    if (!(getauxval(AT_HWCAP) & (1UL << ('V' - 'A'))) || __riscv_vsetvl_e8m1(16) != 16)
        return 1;
    auto lib = dlopen("libm.so", RTLD_NOW | RTLD_LOCAL);
    if (!lib) return 2;
    auto cosine = reinterpret_cast<double (*)(double)>(dlsym(lib, "cos"));
    if (!cosine || cosine(0.0) != 1.0) return 3;
    if (__android_log_get_minimum_priority() < ANDROID_LOG_DEFAULT) return 4;
    int value = 0;
    pthread_t thread;
    void* result = nullptr;
    if (pthread_create(&thread, nullptr, worker, &value) ||
        pthread_join(thread, &result) || result != &value || value != 42)
        return 5;
    std::puts("Bionic PASS rv64 api=35 vector=16 math=1 pthread=42");
    return 0;
}

int main(int argc, char** argv) {
    if (argc == 1) return probe();
    void* lib = dlopen(argv[1], RTLD_NOW | RTLD_LOCAL);
    if (!lib) {
        std::fprintf(stderr, "dlopen: %s\n", dlerror());
        return 127;
    }
    // Keep the library loaded until process exit, including managed exit handlers.
    if (argc == 4) {
        auto entry = reinterpret_cast<int (*)(int, char**)>(dlsym(lib, "windaot_main"));
        return entry ? entry(argc - 1, argv + 1) : 126;
    }
    if (argc != 2) return 64;
    auto init = reinterpret_cast<int32_t (*)()>(dlsym(lib, "windaot_runtime_init"));
    auto event = reinterpret_cast<int32_t (*)(int32_t)>(dlsym(lib, "game_event"));
    if (!init || !event) return 126;
    if (init() != 0 || init() != 0) return 125;
    std::printf("Game init=0,0");
    for (int kind : {1, 2, 0, 3, 4})
        std::printf(" %d", static_cast<int>(event(kind)));
    std::puts("");
    return 0;
}
