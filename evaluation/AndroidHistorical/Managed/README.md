# Managed probe for historical Android ABIs

This experiment uses the original [LegacyAbiProbe](../CoreLib/LegacyAbiProbe.cs) built by [CoreLib/build.py](../CoreLib/README.md). The same application IL is used with each of three independently compiled Mono CoreLib files. The driver verifies the target, input hashes, closure and emitted calls. It uses the managed WindAOT transpiler and its normal ILDiet path. It does not require an official historical .NET runtime pack.

## Prerequisites

Use Python 3.11+, .NET SDK 11.0.101 with .NET 11.0.1, the CoreLib experiment's output, and the complete [Android NDK r16b](https://github.com/android/ndk/wiki/Unsupported-Downloads). Build the managed WindAOT tool from the same checkout. Keep the build output, including its managed dependencies. The C# helper uses the SDK's Roslyn and references from this build. It never adds the host framework to the target assembly map.

Run these commands from the repository root. Choose fresh output paths outside the repository. Set `WIND_QA_DIR`, `DOTNET_ROOT` and `ANDROID_NDK_HOME` first. Place the previous CoreLib build in the `corelib` directory under `WIND_QA_DIR`.

```powershell
$qa = $env:WIND_QA_DIR
$probe = 'evaluation/AndroidHistorical/Managed'
dotnet build src/WindAOT/WindAOT.csproj -c Release -o "$qa/tool" --artifacts-path "$qa/obj" -m:1
if ($LASTEXITCODE) { throw 'WindAOT build failed' }
foreach ($abi in 'armeabi', 'mips', 'mips64') {
    python -B "$probe/export.py" --dotnet-root $env:DOTNET_ROOT --tool "$qa/tool" --input "$qa/corelib" --abi $abi --out "$qa/export/$abi"
    if ($LASTEXITCODE) { throw "Export failed for $abi" }
    python -B "$probe/native.py" build --ndk $env:ANDROID_NDK_HOME --input "$qa/export/$abi" --out "$qa/native/$abi"
    if ($LASTEXITCODE) { throw "Build failed for $abi" }
}
```

Use `--no-ildiet` on a separate export to compare generated source hashes in `export.json`. If the NDK was extracted selectively, `--ar` can point to its corresponding archive extractor. The NDK's target linker must be present.

On Linux with GNU readelf and QEMU user mode, point `WIND_QA_DIR` to the same files. Use `--qemu-dir` to select a directory other than `/usr/bin`.

```sh
set -eu
for abi in armeabi mips mips64
do
    python3 -B evaluation/AndroidHistorical/Managed/native.py run --out "$WIND_QA_DIR/native/$abi"
done
```

The native build uses C++11, the stock runtime units needed by the probe, the vendored collector and invariant globalization. The driver selects ARMv5TE and MIPS O32 at API 16, and MIPS64r6 N64 at API 21. The tests verify the ELF machine and flags, NDK API note, load alignment and dependencies of both images. The shared library exports `historical_probe` and `windaot_main`. Only the separate static Bionic executable runs under QEMU, three times. The runner requires exact architecture, pointer size, little-endian and ARM intrinsic results, the final atomic check message and exit code zero. Keep `build.json` and `report.json` with both images.

## Limits

* The target assembly map intentionally contains only the matching CoreLib. The converter adds its own runtime shim. This probe's nine Console.WriteLine calls lower directly to the C++ console helpers. Including System.Console changes the reachable IL. This experiment does not validate the full console implementation, a complete BCL, the Android launcher, device loading or an APK.
* The native wrapper calls the generated entry and uses the regular POSIX console. The architecture and RID macros are checked at compile time. The managed program reads ProcessArchitecture but does not query the RID.
* API 16's static libc and the NDK support archive overlap on wide-character functions. Only the static test prelinks the required nonoverlapping sections from the original libc archive member. The linker checks duplicates and unresolved symbols. The shared library uses the NDK stubs unchanged.
* ARM uses the NDK's libc++ with LLVM libunwind and libdl in the shared library. Static Bionic has no dladdr, so the ARM static test links the NDK libgcc unwinder and exercises only the nonthrowing path. Exception unwinding on that static combination is known to fail. QEMU uses the host kernel and does not establish an Android device support floor.
