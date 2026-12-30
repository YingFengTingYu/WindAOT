# Android RVV vector masks

This single translation unit reuses [VectorMasks](../../VectorMasks/native.cpp)
with the production Highway headers. The Android build requires scalable RVV.
The host control requires native fixed-width SIMD. Both check the actual
Highway vector width against the argument before running the shared suite.

The scalar oracle checks the MSB bitmap, match count and first and last
matching lanes across 64/128/256/512-bit buffers and 1/2/4/8-byte lanes.
Cases include one bit per position, irregular masks, signed zero and NaNs.
The suite also runs its narrowing checks.

## Build

In an empty output directory, set `$repo` to the checkout and `$bin` to
NDK r27d's `toolchains/llvm/prebuilt/windows-x86_64/bin`. Run the host
control in an x64 Visual Studio developer PowerShell with the Windows SDK.

```powershell
$src = "$repo/evaluation/AndroidRiscv64/Vectors/native.cpp"
& "$bin/clang++.exe" --target=riscv64-none-linux-android35 -std=c++11 -O2 -static-libstdc++ -DDN2CPP_USE_HIGHWAY "-I$repo/runtime/core" "-I$repo/third_party/highway" $src -o vectors
& "$bin/llvm-objdump.exe" -d --mattr=+v vectors | Select-String '\bvsm\.v\b' | Select-Object -First 3
cl.exe /nologo /utf-8 /O2 /EHsc /DNDEBUG /DDN2CPP_USE_HIGHWAY "/I$repo/runtime/core" "/I$repo/third_party/highway" $src /Fe:control.exe
./control.exe 128
```

## Run the same ELF at three vector lengths

In the output directory under Linux or WSL, use the absolute paths to
`qemu-riscv64` and the verified [Bionic sysroot](../Probe/README.md) for
`QEMU` and `ROOT`. The sysroot contains API 37 user-space libraries. The
executable targets API 35. Testing here covers the user-mode code path
only, with the host kernel.

```sh
set -eu
for n in 128 256 512; do
    cpu="rv64,v=true,vlen=$n,elen=64,vext_spec=v1.0,zba=true,zbb=true,zbs=true"
    env -i LANG=C TZ=UTC PATH=/usr/bin:/bin HOME="$PWD" TMPDIR="$PWD" \
        ANDROID_ROOT=/system ANDROID_DATA=/data \
        unshare --user --map-current-user --net -- "$QEMU" -cpu "$cpu" \
        -L "$ROOT" -E LD_LIBRARY_PATH=/system/lib64 "$PWD/vectors" "$n"
done
```

On QEMU 8.2.2 all three runs reported `Highway=RVV`, the requested width
and `scalable=1`. The Windows x64 control reported `Highway=SSE2 bits=128
scalable=0`. All four runs reported `vector checks=2127 failures=0`.
Passing 256 to the VLEN 128 run returned 2 as expected.
