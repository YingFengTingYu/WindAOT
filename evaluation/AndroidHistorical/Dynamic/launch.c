#include <dlfcn.h>
#include <stdio.h>
#include <string.h>

int main(int argc, char** argv)
{
    if (argc > 2 || (argc == 2 && strcmp(argv[1], "--missing") != 0))
        return 97;

    void* library = dlopen(argc == 2 ? "/absent-historical.so" : "/libhistorical.so", RTLD_NOW);
    if (!library) {
        fprintf(stderr, "dlopen failed: %s\n", dlerror());
        return 98;
    }

    void* probe = dlsym(library, "historical_probe");
    void* entry = dlsym(library, "windaot_main");
    Dl_info location = {0};
    Dl_info target = {0};
    if (!probe || !entry || !dladdr(probe, &location) || !dladdr(entry, &target) ||
        !location.dli_fname || !location.dli_fbase || location.dli_fbase != target.dli_fbase) {
        fputs("Could not locate both exported entries in one image\n", stderr);
        return 99;
    }

    // Older Bionic reports only the basename. Keep the runtime loaded for process lifetime.
    fprintf(stderr, "resolved: %s\n", location.dli_fname);
    int result = ((int (*)(void))probe)();
    fprintf(stderr, "historical_probe returned %d\n", result);
    return result;
}
