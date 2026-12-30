# Experimental managed implementations for historical Android

Use this offline experiment to assemble a separate framework directory for
`armeabi`, `mips` and `mips64`. Each contains the matching source-built
Mono CoreLib and a verified subset of the Microsoft Android Mono libraries.
These private target identifiers are outside the Microsoft RID graph. The
directories contain no native runtime, PAL, Android SDK bindings or APK.

## Reproduce

1. Build the three [CoreLib candidates](../CoreLib/README.md) together.
   Retain the outer DLLs, audits, experimental.json, notices and tools/Mono.Cecil.dll.
2. Use Python 3.11+, .NET SDK 11.0.101, the host runtime and reference pack
   11.0.1, and the four installed Microsoft.NETCore.App.Runtime.Mono.android-*
   packs at 11.0.1. The required suffixes are arm, arm64, x86 and x64.
   The scripts use the installed SDK compiler directly. There is no restore,
   workload update, network access or execution of target assemblies.
3. From this directory run the following in PowerShell with DOTNET_ROOT and
   WIND_QA_DIR set. Choose a fresh output directory outside the inputs.

```powershell
$opts = @('--dotnet-root', $env:DOTNET_ROOT,
          '--input', "$env:WIND_QA_DIR/corelib", '--out', "$env:WIND_QA_DIR/packs")
python -B ./pack.py build @opts
if ($LASTEXITCODE) { throw 'Assembly failed' }
python -B ./pack.py verify @opts
if ($LASTEXITCODE) { throw 'Recheck failed' }
python -B ./negative.py @opts
if ($LASTEXITCODE) { throw 'Rejection probes failed' }
```

For a separate offline workload tree, append `--packs <directory>` to both
pack.py commands. The directory should contain the four case-preserved pack
directories in the same layout as DOTNET_ROOT/packs. To build or verify only
one ABI append e.g. `--abi mips64` to both commands. The negative probes
use the complete three-ABI set. They change comparison records in memory
and files in a temporary fixture. They include an O32-for-ARM mix-up, a
substituted CoreLib with a recomputed hash, wrong ABI properties, wrong
version, missing and damaged DLLs, excluded libraries and a foreign PAL.

Run the compiler-side acceptance checks against the completed collection from
the repository root. The optional argument enables seven ABI lookups and
rejection tests in addition to the standard Android pack suite.

```powershell
dotnet run --project evaluation/AndroidRuntimePack -c Release -- "$env:WIND_QA_DIR/packs"
```

Pass the collection to the [Legacy exporter](../../../docs/ANDROID.md) with
`--runtime-pack` and `--ndk-version 16.1.4479499`. A single historical ABI
can also use its own `<abi>/framework` directory. Each normal Android ABI in
the same project resolves its own installed Mono implementation.

## Experimental RISC-V

The private `riscv64` pack uses the stock Mono architecture branch and
`windaot-experimental-android-riscv64`. Each command requires explicit
`--abi riscv64`. The three r16b targets remain the default. This experiment
uses the same pinned inputs and control DLLs as above.

From `evaluation/AndroidHistorical`, use a fresh directory for `$work`.
Set `$runtime` to the pinned dotnet/runtime checkout and `$linker` to the
ILLink tools/net directory. If the checkout contains only CoreLib inputs,
use the pinned [source archive](../Numerics/README.md#offline-inputs-and-commands)
for the Numerics step.

```powershell
$build = @('--abi', 'riscv64', '--dotnet-root', $env:DOTNET_ROOT, '--illink-dir', $linker)
python -B CoreLib/build.py @build --runtime-source $runtime --out "$work/corelib"
if ($LASTEXITCODE) { throw 'CoreLib build failed' }
$pack = @('--abi', 'riscv64', '--dotnet-root', $env:DOTNET_ROOT, '--input', "$work/corelib")
python -B Pack/pack.py build @pack --out "$work/packs"
if ($LASTEXITCODE) { throw 'Pack build failed' }
python -B Pack/pack.py verify @pack --out "$work/packs"
if ($LASTEXITCODE) { throw 'Pack verification failed' }
python -B Pack/negative.py @pack --out "$work/packs"
if ($LASTEXITCODE) { throw 'Rejection checks failed' }

# Optional schema 2
python -B Numerics/numerics.py @build --runtime-source $runtime --frameworks "$work/packs" --out "$work/numerics"
if ($LASTEXITCODE) { throw 'Numerics build failed' }
python -B Pack/pack.py build @pack --numerics "$work/numerics" --out "$work/packs-v2"
if ($LASTEXITCODE) { throw 'Schema 2 build failed' }
python -B Pack/pack.py verify @pack --numerics "$work/numerics" --out "$work/packs-v2"
if ($LASTEXITCODE) { throw 'Schema 2 verification failed' }
```

The managed manifest describes `RV64GC LP64D`, hard float, 64-bit
little-endian pointers and architecture code 9. The negative tests also
reject a historical patch record, a second CPU define, a legacy architecture
code and a mismatched ABI. Android API 35 and the native compiler's actual
ISA requirements are separate deployment checks. Neither schema contains
native libraries. Building and verifying the IL alone cannot establish
NDK, emulator or device compatibility.

## Optional System.Runtime.Numerics

Build the [Numerics candidates](../Numerics/README.md) against the collection
above. Keep that first collection as the build input. Use a new directory
for a schema 2 pack. Run these commands from the repository root.

```powershell
$opts = @('--dotnet-root', $env:DOTNET_ROOT,
          '--input', "$env:WIND_QA_DIR/corelib", '--out', "$env:WIND_QA_DIR/packs-v2",
          '--numerics', "$env:WIND_QA_DIR/numerics")
python -B evaluation/AndroidHistorical/Pack/pack.py build @opts
if ($LASTEXITCODE) { throw 'Assembly failed' }
python -B evaluation/AndroidHistorical/Pack/pack.py verify @opts
if ($LASTEXITCODE) { throw 'Recheck failed' }
dotnet run --project evaluation/AndroidRuntimePack -c Release -- "$env:WIND_QA_DIR/packs-v2" --numerics
```

The packer compares the candidate again with the Mono control and resolves
its references against the selected CoreLib. The compiler checks its public
identity, source and ABI annotations, delay-signing flag and embedded CoreLib
hash. It also checks the SHA-256 of every manifest entry. Use local, trusted
builds and keep the audit results. Delay signing does not authenticate a file.

## Files and contract

* `<out>/<abi>/framework` is the implementation directory. Keep the adjacent
  license and notices. It contains `windaot-pack.json` and 179 DLLs for schema 1.
  Schema 2 adds the ABI-specific Numerics DLL, for a total of 180 DLLs, and
  sets `numericsDelaySigned` to true.
* The UTF-8 JSON manifest uses integer `schemaVersion` 1 or 2, `version` 11.0.1,
  `targetOS` android and `byteOrder` little. `runtimeIdentifier` is
  `windaot-experimental-android-<abi>`. `files` maps exact DLL basenames to
  lowercase SHA-256 of unmodified file bytes, including the delay-signed
  CoreLib. `runtimeCommit` and `vmrCommit` refer to the CoreLib build.
* `controls` pins the four original sets. Each digest covers the concatenation
  of UTF-8 basename, NUL byte and raw SHA-256 for all 181 DLLs in ordinal
  basename order. Applying the same rule to the 178 common DLLs in the output
  gives `9feac219b5682523a70a97d88e26eae89e00e980805edf7706c1c11cf8721786`.
* `<out>/comparison.json` contains per-file measurements for 724 inputs,
  content differences, direct interop and unresolved AssemblyRefs.
  The verify command regenerates the measurements and manifests from the
  source inputs and checks the exact framework inventory and hashes.

| abi | pointerBits | architectureCode | isa | floatAbi |
| --- | ---: | ---: | --- | --- |
| armeabi | 32 | 100 | ARMv5TE AAPCS | soft |
| mips | 32 | 101 | MIPS32r1 O32 | hard |
| mips64 | 64 | 102 | MIPS64r6 N64 NaN2008 | hard |
| riscv64 | 64 | 9 | RV64GC LP64D | hard |

## Evidence and limits

All 181 names have different whole-file hashes across the four packs.
Inspect.cs compares CLI metadata after clearing just the module MVID slot
in memory, raw method bodies with exception sections in MethodDef order,
managed resources and the section tail starting at the first FieldRVA.
For the 178 matching names the script copies one original PE from
`commonSource` (android-arm). Its MVID and signature remain intact. No
official CoreLib, RID-specific runtime configuration or native library is
copied. The script reruns the [CoreLib audit](../CoreLib/CoreLibTools.cs)
for each source-built candidate.

System.Runtime.InteropServices.JavaScript has different metadata.
System.Runtime.Numerics differs in metadata, method bodies and the section
tail hashed above. A separate comparison of individual field initializers
found identical bytes. Neither DLL is in the common subset.
System.Data.Common, System.Formats.Asn1, System.Numerics,
System.Security.Cryptography and netstandard reference System.Runtime.Numerics.
Schema 2 supplies the source-built Numerics implementation. JavaScript remains
excluded. The comparison report describes the common subset before any
private implementations are added. Other unresolved references
include optional assemblies also absent from the original four packs.
An AssemblyRef alone does not establish a reachable call. Resolve reachable
dependencies against verified target inputs and report gaps without falling
back to host implementations.

Twenty common DLLs declare P/Invokes or internal calls. Indirect references
can also depend on runtime services. Equal IL provides no guarantee of
native availability, Bionic ABI correctness, OS API level or device support.
Check those separately for each reachable program.
