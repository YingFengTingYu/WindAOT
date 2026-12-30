# Android runtime check

Build once with .NET 11. Keep the DLL and its runtimeconfig together so
CoreCLR and WindAOT both use invariant globalization. Run each test in a
writable working directory. The application creates and removes one private
file using a random name.

```sh
dotnet build evaluation/AndroidRuntime -c Release -o "$work/input"
app="$work/input/AndroidRuntime.dll"
dotnet "$app" host '中文🌱'

for abi in arm64-v8a armeabi-v7a x86_64 x86; do
    windaot "$app" --platform android --abi "$abi" --min-os 24 \
        --check --report "$work/report-$abi" --closure
done
```

Set `work` to an absolute scratch path and use a fresh report directory for
each check. The host run checks the shared application logic. Static analysis
checks each target pack. To verify the native result, run the exported
library using the [Android launcher](../AndroidLauncher/README.md) or pass
the same arguments through the Android host. The first argument is the ABI.
For a multi-ABI APK use `auto`, then check the printed process, RID and pointer
width independently against the loaded library. The second argument is a
single string ending in U+1F331. The historical builds also check the private
architecture numbers and RIDs for armeabi, mips and mips64.

```sh
./launcher ./libapp.so arm64-v8a '中文🌱'
```

Use the actual library path. A successful run returns zero and ends with
`AndroidRuntime PASS arm64-v8a 中文🌱` for this example. A failure prints the
stage and returns one. The Android run checks the OS, process ABI, RID and
layout independently of the host. Both runs check big-endian serialization,
generic virtual dispatch, a 2040 local time round trip, thread coordination
across an explicit collection, and UTF-8 file contents. Neither requires the
Android property service.

For the r16b configuration, see [APK installation and lifecycle tests](../AndroidHistorical/Gradle/APK.md)
and [direct Bionic execution from a packaged build](../AndroidHistorical/Gradle/DYNAMIC.md).
