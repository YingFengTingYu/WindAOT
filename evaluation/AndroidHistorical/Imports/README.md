# Check Android library imports against NDK stubs

The default layout is r16b. Pass `--unified` for a single installed LLVM sysroot
from NDK r22 or later. The check uses the selected ABI's target triple, requires
an exact API directory and checks the CRT note and LOAD alignment with the
corresponding modern ELF rules. The [multi-ABI probe](../../AndroidBcl/README.md)
uses the same symbol and version resolver. A successful direct import check
does not cover dynamic lookups or the permissions of an installed APK.

For the locked Android cryptography and globalization PALs, pass one
`--pal <file.so>` per directly linked PAL alongside `--unified`. Use the
actual same-ABI files packaged with the app. The resolver checks their own
API 24 ELF notes and direct NDK imports, verifies the SONAME, then accounts
for their exports only in the selected app's API directory. Missing PALs
remain unresolved. Repeated, unrelated or wrong-architecture PALs are
errors. This check does not validate the managed pack lock or the Java
classes. Verify the pack separately before export.

## Legacy layout

Inspect a single self-contained shared library from the APK's `lib/<abi>/`
directory. The check reads the image and the installed NDK stubs. It never
loads or runs native code from the APK or stubs. Use Python 3.11+, CMake
3.20+ on PATH, NDK r16b (16.1.4479499) with its original `platforms` tree
and a current `llvm-readelf` executable (tested with r27d). The reader's
NDK supplies no link inputs. Run from the repository root and choose a new
report path under an existing directory.

```powershell
$verify = 'evaluation/AndroidHistorical/Imports/verify.py'
$reader = "$env:NDK_R27D/toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-readelf.exe"
python -B $verify --image "$env:WIND_QA_DIR/unpacked/lib/armeabi/libgame.so" --abi armeabi --api 16 --ndk "$env:NDK_R16B" --llvm-readelf $reader --out "$env:WIND_QA_DIR/armeabi-imports.json"
```

Use the actual filename, ABI and exact native API used for each image.
The first step invokes the exported [ELF check](../../../src/WindAOT/templates/CheckElf.cmake)
with `LEGACY=ON`. It checks the target and r16b CRT note, Bionic dependencies,
relocation formats and segment alignment. The import check then selects
`platforms/android-<API>/arch-<arch>/usr/lib` (`lib64` for x86_64 and mips64).
Both ARM32 ABIs use `arch-arm` stubs. The ELF check distinguishes the final CPU
attributes. No API alias or other ABI's library substitutes for a missing stub.

## Reading a report

* Exit 0 means the selected platform includes every DT_NEEDED library and
  matches all direct strong undefined dynamic symbols. Exit 1 writes a report
  with missing providers or strong imports. Exit 2 indicates a failed ELF
  prerequisite, tool, input or output error. Existing reports are never replaced.
* `needed` includes libraries even if no imports name them. A missing DT_NEEDED
  entry fails independently of any weak symbol. A library absent from all
  inspected platforms might be supplied by the APK. Such a result is insufficient
  evidence for this single-library check. It cannot establish device absence.
* `strong` and `weak` record the selected matches. Only explicitly needed
  libraries count. For a versioned import, the numeric index in `.gnu.version`
  and the file in `.gnu.version_r` identify the required provider. Both libc
  and libdl can use the label `LIBC`. An unversioned import matches a plain
  or default (`@@`) export. A missing weak import alone does not fail the
  check. Its use still needs a null guard or fallback at runtime.
* `firstExact` and `firstDefault` are the earliest matches in the installed
  r16b platforms for the requested form and the default name, respectively.
  In the ARM32 probes, `__aeabi_memcpy` was visible at API 16 and its explicit
  `LIBC_N` version at API 24. A version mismatch fails this conservative link
  contract even where an older loader could resolve by name. These numbers
  describe stub evidence. They do not certify the first OS release, imply
  uninterrupted availability or lower the API recorded in the image.
* `dynamicLookupImports` flags direct references to APIs such as `dlopen`
  and `dlsym`. The loader functions themselves must resolve. Their runtime
  targets, indirect lookups, platform-private exports, transitively loaded
  libraries, Java APIs and device behavior require separate tests.

## Offline regression

Reuse the seven minimum-API [Toolchain](../Toolchain/README.md) outputs
without recompiling. The second part exercises synthetic import requests
against unchanged ARM stubs, including an API 24 symbol on API 16, weak
resolution, version and provider mismatches and a missing library.

```powershell
python -B evaluation/AndroidHistorical/Imports/exercise.py --input "$env:WIND_QA_DIR/legacy-floor" --ndk "$env:NDK_R16B" --llvm-readelf $reader --out "$env:WIND_QA_DIR/legacy-imports"
```
