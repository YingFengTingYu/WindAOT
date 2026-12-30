# Experimental Android System.Runtime.Numerics

This check builds the .NET 11.0.1 sources with the Mono configuration for
each [historical CoreLib](../CoreLib/README.md). It leaves the original
schema 1 packs untouched. To use these DLLs in WindAOT, follow the
[schema 2 assembly and verification steps](../Pack/README.md#optional-systemruntimenumerics).

## Offline inputs and commands

Use Python 3.11+, SDK 11.0.101 with Microsoft.NETCore.App and the reference
pack at 11.0.1, Microsoft.NET.ILLink.Tasks 11.0.1 tools/net and the four
11.0.1 Microsoft.NETCore.App.Runtime.Mono.android-* packs used by Pack.
Have a verified Pack output containing `<abi>/framework` for each selected
target. Use an existing checkout of dotnet/runtime
`ee358105ac01d75539f3b08a5afd8230664af4ff` or the matching pinned
`runtime-ee358105ac01d75539f3b08a5afd8230664af4ff.tar.gz`.
Choose an empty destination path that does not exist. In PowerShell from
this directory, with DOTNET_ROOT and WIND_QA_DIR pointing at local inputs:

~~~powershell
python -B ./numerics.py --dotnet-root $env:DOTNET_ROOT `
  --illink-dir "$env:USERPROFILE/.nuget/packages/microsoft.net.illink.tasks/11.0.1/tools/net" `
  --runtime-source "$env:WIND_QA_DIR/runtime" `
  --frameworks "$env:WIND_QA_DIR/packs" --out "$env:WIND_QA_DIR/numerics"
~~~

Append `--abi armeabi`, `--abi mips` or `--abi mips64` for one historical build.
The experimental [RISC-V build](../Pack/README.md#experimental-risc-v)
requires `--abi riscv64` and its own schema 1 pack. It uses the same Mono
control, audits and host semantic checks. The default remains the three
historical targets.
Use `--packs` to locate installed official Mono packs outside DOTNET_ROOT/packs.
The script invokes Roslyn and ILLink directly, with no restore. Keep the
notices with the results. Use the **outer** DLL under each ABI directory.
These are delay-signed experiments using the public assembly identity,
without a Microsoft signature. The output includes the matching CoreLib
hash and target identity in assembly metadata and `numerics.json`.

## Why the four controls differ

The original [project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Runtime.Numerics/src/System.Runtime.Numerics.csproj)
defines MONO to avoid double rounding when converting a large integer to
Single. The installed android-x86 DLL takes the corresponding source branch
in [BigInteger.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Runtime.Numerics/src/System/Numerics/BigInteger.cs).
The arm, arm64 and x64 DLLs contain the alternate ulong fast path. This
difference crosses both ISA and pointer width groupings. The four-pack
comparison finds exactly this one method difference. See `tools/*-float.il`.
The pack inspector hashes the section tail starting at the first field RVA.
Here the **actual** 52 field initializers, totaling 1,415 bytes, agree.
The two embedded resources also agree across all four inputs.

## What is checked

* The script verifies source, tool and control digests. It compiles the 24
  sources in the project plus the shared SR and SkipLocalsInit sources,
  generates resource accessors from Strings.resx and reuses the verified
  resource bytes and ILLink substitutions. Each build references only
  its own audited, little-endian CoreLib. The public numeric type identity
  remains intact. Implementation references point directly to CoreLib,
  while Microsoft's implementation uses three forwarding assemblies.
* Library trimming disables ILLink interprocedural constant propagation
  to avoid folding branches using the concrete CoreLib at this stage.
  The audit compares all 878 method signatures and their normalized IL
  against the Mono branch, including locals, branches, stack limits and
  exception handlers. It resolves candidate type and member references,
  checks the native-width limb type and rejects foreign CoreLib identities.
  It does not establish byte-for-byte metadata identity.
* On the host, IntegerProbe exercises decimal parsing, addition,
  multiplication, invariant formatting, explicit byte order, floating
  conversion and native-width overflow. The same DLL runs against the
  host implementation, the x86 control and each candidate. A private
  AssemblyLoadContext checks which Numerics assembly actually ran.
  All executions use the **host's CoreCLR and CoreLib**. On x64 the
  expected output is `8` followed by `integer-ok`.

## Native checks

The target environments are ARMv5TE soft float and MIPS O32 hard float
(32-bit), and MIPS64r6 N64 hard float NaN2008 (64-bit). The target pointer
sizes come from each CoreLib. The x64-only intrinsic guard must be false.
Vector128.IsHardwareAccelerated is a recursive intrinsic in these CoreLib
inputs and requires backend lowering. Vector256 and Vector512 guards are
false. The audit records these bodies and the referenced hardware APIs.

Use the same `IntegerProbe.dll` for both Release projects. Set up the
SDK, r16b NDK and CMake as described in the exported `BUILD.md`.

```powershell
$root = $env:WIND_QA_DIR
$opts = @("$root/numerics/IntegerProbe.dll", '--invariant-globalization', 'true',
          '--ndk-version', '16.1.4479499', '--runtime-pack', "$root/packs-v2")
windaot @opts --abi 'armeabi,mips' --min-os 16 --android-project "$root/probe16"
windaot @opts --abi mips64 --min-os 21 --android-project "$root/probe21"
gradle --offline -p "$root/probe16" assembleRelease
gradle --offline -p "$root/probe21" assembleRelease
```

Run [dynamic.py](../Gradle/DYNAMIC.md) with `--probe IntegerProbe` and the
matching managed input. No timezone data is needed for this probe. Each
run must print `4` on a 32-bit target or `8` on MIPS64, then `integer-ok`
and exit zero. Converting 4294967296 to `nuint` must throw a caught
OverflowException on 32-bit systems and preserve the value on MIPS64.

This passed under QEMU with Android 4.1.2 ARMv5 Bionic (ARM926 with and
without VFP), Android 4.2.2 MIPS32 Bionic (24Kf) and Android 5.0.2 MIPS64
Bionic (I6400). The MIPS32 binary targets API 16 and ran on API 17 Bionic.
The ARM result covers this exception path only. The r16b unwinder still
contains optional instructions for saving and restoring VFP registers.
These tests cover selected BigInteger operations. Further work includes
vector paths, rounding boundaries and physical device testing.
