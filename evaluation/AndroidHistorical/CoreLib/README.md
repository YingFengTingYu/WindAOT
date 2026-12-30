# Experimental Android Mono CoreLib

This offline experiment builds delay-signed System.Private.CoreLib IL from Microsoft sources. It does not produce a runtime pack, a PAL, an APK or an official .NET release. All four Android implementation identifiers are private to WindAOT.

## Inputs

* Use a trusted source tree for [dotnet/runtime ee358105](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff), corresponding to the [11.0.1 source snapshot](https://github.com/dotnet/dotnet/tree/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime). The script reads the checkout without applying patches to it. Its digest pins the build inputs, including the selected source paths, generators, project files and linker XML, with CRLF normalized to LF.
* Use Python 3.10 or newer and an installation of .NET SDK 11.0.101 containing the .NET 11.0.1 host runtime and Microsoft.NETCore.App.Ref pack. Use the matching [Microsoft.NET.ILLink.Tasks 11.0.1](https://www.nuget.org/packages/Microsoft.NET.ILLink.Tasks/11.0.1) tools/net directory, including its Mono.Cecil. The build makes no restore or download requests and uses no Android packages.
* Choose a new output directory outside the input trees. With PowerShell, run the following from this directory, replacing the paths with the installed locations.

```powershell
python -B ./build.py --runtime-source D:/sources/runtime --dotnet-root 'C:/Program Files/dotnet' --illink-dir D:/packages/microsoft.net.illink.tasks/11.0.1/tools/net --out D:/work/legacy-corelib
```

The default builds the three historical ABIs serially. Append `--abi armeabi` to build the first one alone. The script runs the SDK compiler directly, without a reference to any other CoreLib implementation. It uses the public assembly identity from the matching .NET runtime with delay signing. The result has no Microsoft signature.

## Opt-in RISC-V build

Pass `--abi riscv64` and use a fresh output directory. The pinned Mono project
sets `TARGET_RISCV64`. The unmodified upstream [RuntimeInformation.ProcessArchitecture](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/RuntimeInformation.cs)
returns [Architecture.RiscV64](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/Architecture.cs)
with value 9. The audit checks the getter and enum, rejects the historical
enum extensions and verifies the 64-bit little-endian LP64D contract.
The build record has a null patch hash. The RISC-V target has its own
`RiscV64AbiProbe.dll` with a `riscv64Probe` hash in experimental.json.
On a matching native target expect exit code 0 and `riscv64-abi-ok`.
The build only compiles this probe. See the [pack commands](../Pack/README.md#experimental-risc-v).

## Contracts

| Android ABI | CPU and floating-point ABI | Architecture value | Pointer bytes |
| --- | --- | --- | --- |
| armeabi | ARMv5TE, AAPCS soft float | WindArmV5TE = 100 | 4 |
| mips | MIPS32r1, O32 hard float | WindMipsO32 = 101 | 4 |
| mips64 | MIPS64r6, N64 hard float, NaN2008 | WindMipsN64 = 102 | 8 |
| riscv64 (opt-in) | RV64GC LP64D, hard float | RiscV64 = 9 | 8 |

All targets are little-endian. [The Mono project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/mono/System.Private.CoreLib/System.Private.CoreLib.csproj) supplies the file list and runtime features. Android also sets TargetsLinux and TargetsUnix in [RuntimeIdentifier.props](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/eng/RuntimeIdentifier.props#L44-L65). The [shared project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System.Private.CoreLib.Shared.projitems#L17-L73) needs explicit Is64Bit for MIPS64. Two private source overlays extend Architecture and ProcessArchitecture only for the three historical ABIs. Each target has its own preprocessor symbol. Generic Vector alignment and SpanHelpers paths remain those selected by upstream for these flags. They require separate target checks.

The runtime must supply the real private identifier through AppContext RUNTIME_IDENTIFIER, and the PAL must report the OS architecture independently. Existing runtime replacements for these properties must respect the new values. An application compiled with the stock reference pack can inspect all numeric values and use `Architecture.RiscV64` directly. The three private enum names require a matching reference surface.

## What to verify

Each ABI directory contains the candidate DLL after [library trimming](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/eng/illink.targets#L202-L271), audit.json and imports.txt. The build subdirectory holds raw IL, response files, warnings and, for the three historical ABIs, historical.patch. Use the outer DLL. experimental.json records the source revision, hashes and defines. Keep the copied upstream license and notices with local artifacts.

The audit checks process architecture, both pointer sizes, endian initialization, 64-bit volatile reads, all 28 ARM IsSupported getters, linker substitutions and the declared interop surface. The import check pins the SHA-256 of the 136 module!entry pairs observed in each of the four official Android Mono 11.0.1 CoreLib files, preserving duplicates in ordinal order and joining with LF without a trailing LF. This test does not validate the native implementations or resolve their addresses. The shared LegacyAbiProbe.dll is compiled against reference assemblies. It is not executed by the build. On a matching native target, expect exit code 0 and compare the entire output. Its first line must equal the private number in the table, followed by the pointer size twice, True, four False lines and legacy-abi-ok. A successful build or a correct ELF header does not establish device compatibility.

Before passing any further libraries to a backend, verify their source revision, implementation identity, target-independent IL and metadata, platform-dependent resources and every reachable native or runtime call. Check Bionic layouts, OS API levels, unaligned access, atomic support, hardware intrinsic lowering and the actual linked ISA on the target. Never relabel an Android ARMv7 or x64 pack as a historical target.
