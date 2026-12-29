#include <stdio.h>

extern "C" __attribute__((visibility("default")))
int windaot_main(int argc, char** argv) {
    if (argc < 1 || !argv || argv[argc]) return 65;
    for (int i = 0; i < argc; ++i) {
        if (!argv[i]) return 66;
        printf("argv[%d]=%s\n", i, argv[i]);
    }
    // Exercise propagation of both zero and non-zero application exit codes.
    return argc == 1 ? 0 : 37;
}
