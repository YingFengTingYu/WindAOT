# Native CultureData probe

WindAOT is based on [dn2cpp](https://github.com/takuma-komatsu/dn2cpp). Its sole purpose is to support older platforms.

From the repository root, run these commands with CMake, Ninja and a C++ compiler on PATH.

```sh
cmake -G Ninja -S runtime -B artifacts/culture-pal -DCMAKE_BUILD_TYPE=Release -DCMAKE_CXX_STANDARD=11 -DDN2CPP_PCH=OFF -DDN2CPP_USE_CURL=OFF -DDN2CPP_USE_GC=ON -DDN2CPP_APP_NAME=CulturePal -DDN2CPP_APP_DIR="$PWD/evaluation/CulturePal"
cmake --build artifacts/culture-pal --parallel 1
./artifacts/culture-pal/CulturePal
```

The driver supplies empty metadata tables for a native executable. It uses
the runtime allocator, collector, interlocked operations and system ICU.
The default run checks independent parent slots, cold and warm clones,
read-only copies, the invariant singleton, user overrides and invalid names.

With `--stdin`, supply one UTF-8 locale per line. The fields are the input,
ICU predefined result, raw CultureData parent name, English name and three
UseUserOverride flags for the default constructor, explicit false and cached
lookup. Compare against the same host's CoreLib. ICU data vary by release.
The raw parent of `zh-CN` is `zh`. The managed CultureInfo getter applies
its regional script selection afterward.

Pass `--pairs` to check that the private constructor keeps the formatting
name, uses the alternate text object and shares the alternate comparison
slot across clones and read-only copies. The output includes both requested
names, primary Name and ToString, English name, TextInfo culture, comparison
source, formatted number and equality with the single-name culture. Creation
of a managed CompareInfo and locking of the pair dictionary belong to the
managed application and are outside this native probe.

The relevant .NET code is in [pal_locale.c](https://github.com/dotnet/runtime/blob/main/src/native/libs/System.Globalization.Native/pal_locale.c),
[pal_localeStringData.c](https://github.com/dotnet/runtime/blob/main/src/native/libs/System.Globalization.Native/pal_localeStringData.c)
and [CultureData.cs](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Private.CoreLib/src/System/Globalization/CultureData.cs).
