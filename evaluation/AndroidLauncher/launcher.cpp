#include <dlfcn.h>
#include <stdio.h>

extern "C" {
typedef int WindAotMain(int argc, char** argv);
}

int main(int argc, char** argv) {
    if (argc < 2) {
        fprintf(stderr, "usage: launcher /path/to/libapp.so [args...]\n");
        return 64;
    }
    void* library = dlopen(argv[1], RTLD_NOW | RTLD_LOCAL);
    if (!library) {
        const char* error = dlerror();
        fprintf(stderr, "dlopen: %s\n", error ? error : argv[1]);
        return 127;
    }

    dlerror();
    auto entry = reinterpret_cast<WindAotMain*>(dlsym(library, "windaot_main"));
    const char* error = dlerror();
    if (error || !entry) {
        fprintf(stderr, "dlsym windaot_main: %s\n", error ? error : "null entry");
        return 126;
    }

    // The runtime may own threads and process-exit handlers. Keep it loaded until exit.
    return entry(argc - 1, argv + 1);
}
