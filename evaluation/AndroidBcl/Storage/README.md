# Android BCL storage probes

Each build selects one entry so a missing API in another case cannot block export.
The default is `Mapping`. Use .NET 11 from the repository root. Set `work` to a fresh
absolute scratch directory and `pack` to the matching locked Android runtime pack
or bundle.

```sh
src=evaluation/AndroidBcl/Storage
for name in Mapping Files Temp Flush Lock; do
    out="$work/$name"
    dotnet build "$src/Storage.csproj" -c Release -p:StorageCase="$name" \
        --artifacts-path "$out/build" -o "$out/input" || exit 1
    app="$out/input/AndroidStorage$name.dll"
    dotnet "$app" || exit 1
    windaot "$app" --platform android --abi armeabi-v7a --min-os 24 \
        --runtime-pack "$pack" -o "$out/native" || exit 1
done
```

Follow each export's `BUILD.md` and use the [native launcher](../../AndroidLauncher/README.md)
in a private writable directory, or export an [Android project](../../../docs/ANDROID.md).
Apply the test link below to `Flush` before building. Require exit code zero and the
matching end marker, for example `AndroidStorage PASS Mapping android 32 small`.
Verify the loaded ABI independently. A CoreCLR run prints `host`.

| Case | What the assertions cover |
| --- | --- |
| Mapping | A Unicode file, offset three bytes past an allocation boundary, overlapping views that outlive their map, unaligned signed and unsigned integers, floating point, Boolean conversion, bounds, explicit flush and independent file readback. |
| Files | Unicode paths, normalization, length-preserving preallocation, resize, positional I/O without moving the file pointer, seek, rename, stat and enumeration. |
| Temp | `Path.GetTempPath`, `Path.GetTempFileName`, creation in that directory and UTF-8 content. A standalone native host should provide a writable absolute `TMPDIR`. The Android .NET 11.0.1 implementation falls back to `/tmp/` when it is unset or empty. |
| Flush | Android-only failure injection and retry. The host checks the success path only. |
| Lock | Nonblocking region locks beyond 2 and 4 GiB on a tiny file. The optional two-process run also checks conflicts and release. |

`Mapping` and `Files` accept one optional argument `large`. Pass it after the library
to the launcher or use `--android-argument large` on an APK export. The logical file
size exceeds 4 GiB. Use a filesystem supporting sparse files or allow that much
free space. The test writes above 4 GiB, checks that the corresponding low
offset is untouched and reopens the file by path. Reopening also exercises
`O_LARGEFILE` on 32-bit Android. Only small views and buffers are needed on a 32-bit process.
The probes remove their test files in `finally`.

## Flush test link

Use a disposable copy of the `Flush` export. Copy `wrap_msync.cpp` next to the
ABI's `CMakeLists.txt` and append these lines to that file. For an Android Studio
export this is the file in `native/<abi>/`.

```cmake
target_sources(program PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/wrap_msync.cpp")
target_link_options(program PRIVATE "-Wl,--wrap=msync")
```

The wrapper checks `MS_SYNC | MS_INVALIDATE` and the path descriptor's `FD_CLOEXEC`
through `/proc/self/fd`. Only a marked view receives `EIO`. The program requires
`IOException`, clears the marker and calls the real `msync`. Missing procfs access,
an absent wrapper or a failed invariant makes the test fail. This checks explicit
`Flush()` and the default path overload. Automatic flush during disposal and
caller-specified handle inheritance are separate behaviors.

## Region locks across processes

Run the same Lock library in two fresh processes with the same writable working
directory and a shared, fresh ID of 32 hexadecimal digits. Use the first command
in one terminal. After `AndroidStorage READY Lock` appears, run the second in
another terminal within 60 seconds.

```sh
./launcher ./libwindaot_app.so hold 3b8972c8b3ef4ad8bd2375e9c5367919
./launcher ./libwindaot_app.so check 3b8972c8b3ef4ad8bd2375e9c5367919
```

For the host control, replace `./launcher ./libwindaot_app.so` with
`dotnet "$work/Lock/input/AndroidStorageLock.dll"` and share a temp directory.
Require zero exit codes and both `hold` and `check` PASS lines. The holder
locks a byte at 4 GiB + 7. The second process can lock byte 7, must see
`IOException` on the high byte and can lock it after release. The peers use
byte zero for coordination. Reopening the file to signal readiness would
risk dropping process-owned POSIX locks. With no arguments, `Lock` tests
only single-process acquisition and release.

## Validation scope

On the official API 35 x86_64 image, the original small and sparse Files and
Mapping runs returned zero from the native launcher. The injected Flush failure
was observed and the subsequent real flush succeeded. The Temp probe also passed
as an installed app using its private cache. A successful 64-bit run does not
cover narrower `flock` fields or older Bionic open flags.

The Android ILP32 implementation uses `O_LARGEFILE` for the file and mapping
paths, and selects `flock64` together with `F_SETLK64`. Both the offset and the
length must have 64-bit fields in the compiled layout. The NDK r16b pre-Lollipop
headers must be checked separately from r27d. Record the minimum API used for
each native build as well as the API and ABI of the runtime image.
