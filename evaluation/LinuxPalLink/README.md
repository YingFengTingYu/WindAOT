# Linux globalization loader

The [PAL link probe](CMakeLists.txt) checks the symbols requested by an
export. The separate loader test exercises the runtime's direct ICU probes.
Use a Linux C++11 compiler, a linker with GNU `--wrap`, and a normal pair
of ICU libraries with versioned symbols. Replace 78 with their installed
major version. Run each case in a fresh process because ICU is cached.

```sh
mkdir -p artifacts/icu
c++ -std=c++11 -Iruntime/core evaluation/LinuxPalLink/icu_loader.cpp \
    runtime/core/intrinsics/dn2cpp_icu_locale.cpp \
    -Wl,--wrap=dlopen,--wrap=dlsym -ldl -pthread -o artifacts/icu/loader
for mode in renamed plain missing; do
    artifacts/icu/loader 78 "$mode" || exit 1
done
```

All modes hide the unversioned development symlinks. `renamed` uses the
installed ICU exports. `plain` simulates `U_DISABLE_RENAMING` by translating
plain symbol lookups to the installed names. Both must compare two strings
using the matching version of `libicui18n`. In `missing` the collation
library is unavailable and the core locale query must still work.
