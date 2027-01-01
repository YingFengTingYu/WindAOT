# CoreCLR CoreLib IL for WindAOT

`build.py` produces target-specific, delay-signed `System.Private.CoreLib.dll` files for WindAOT. The DLLs carry the CoreLib public identity and a WindAOT informational version. They have no Microsoft signature. Use them as compiler inputs only.

## Offline build

Run from the repository root with Python 3.9 or newer. Supply a trusted Windows x64, Linux x64 or macOS ARM64 installation of SDK 11.0.101 with runtime and reference pack 11.0.1. Supply the `tools/net` directory of Microsoft.NET.ILLink.Tasks 11.0.1. The tool never restores packages or invokes the native runtime build.

Use the [dotnet/runtime source archive](https://codeload.github.com/dotnet/runtime/tar.gz/ee358105ac01d75539f3b08a5afd8230664af4ff) corresponding to the [11.0.1 product revision](https://github.com/dotnet/dotnet/tree/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime). The archive hash in [toolchain.json](toolchain.json) covers its exact gzip bytes. A repack or a checkout needs separate review. The lock also pins the Roslyn and MSBuild entry points, compiler assemblies, reference DLL inventory, interop generators, ILLink files and public key. Use the specific OS distribution in the lock. Host packages can differ even at the same SDK version.

```powershell
$dotnet = "C:/Program Files/dotnet"
$linker = "$HOME/.nuget/packages/microsoft.net.illink.tasks/11.0.1/tools/net"
$archive = "D:/sources/runtime-ee358105ac01d75539f3b08a5afd8230664af4ff.tar.gz"
$out = "artifacts/bcl-corelib/results"
python -B tools/Bcl/CoreLib/build.py --runtime-source $archive --dotnet-root $dotnet --illink-dir $linker --out $out --targets android-arm64 android-x86 linux-s390x win-x64
```

Use a new output directory for each build. Replace `--targets ...` with `--all` for the 75-target matrix. Targets run sequentially. Use a local filesystem for best performance. An interrupted run preserves every target already audited.

On an ARM64 Mac with the SDK installed at `/usr/local/share/dotnet`, use the following commands to build and verify just the Apple CoreLibs. The managed build itself does not require an Apple SDK.

```sh
archive=artifacts/runtime-ee358105ac01d75539f3b08a5afd8230664af4ff.tar.gz
targets=(osx-arm64 osx-x64 ios-arm64 iossimulator-arm64 iossimulator-x64 osx-x86 ios-arm ios-armv6
         maccatalyst-arm64 maccatalyst-x64 tvos-arm64 tvossimulator-arm64 tvossimulator-x64
         visionos-arm64 visionossimulator-arm64 watchos-armv7k watchos-arm64_32 watchos-arm64
         watchossimulator-x86 watchossimulator-x64 watchossimulator-arm64)
for folder in apple-a apple-b; do
  python3 -B tools/Bcl/CoreLib/build.py --runtime-source "$archive" \
    --dotnet-root /usr/local/share/dotnet \
    --illink-dir "$HOME/.nuget/packages/microsoft.net.illink.tasks/11.0.1/tools/net" \
    --out "artifacts/$folder" --targets "${targets[@]}"
done
python3 -B tools/Bcl/CoreLib/verify.py --out artifacts/apple-a --repeat artifacts/apple-b \
  --targets "${targets[@]}" --official artifacts/bcl/official --dotnet-root /usr/local/share/dotnet
```

The `--official` argument above uses a bundle assembled with [pack.py](../README.md). Ten Apple targets have official controls for macOS, iOS, Mac Catalyst and tvOS. Each uses its own CoreLib and its own native archives. macOS enables `TargetsOSX`. iOS enables `TargetsiOS` and disables `FeatureDynamicCodeCompiled`, matching the platform's CoreCLR trimming and cached interface dispatch. Simulator builds additionally set `TargetsiOSSimulator`. Mac Catalyst sets `TargetsMacCatalyst`. tvOS sets `TargetstvOS` and selects `TargetstvOSSimulator` on the simulator. All Apple targets enable Unix and Apple conditions. The audit checks the resulting OS predicates.

For visionOS and watchOS, the upstream mobile project selects Apple sources. The build substitutes a distinct target define and records the source overlay in `apple.patch` and its digest in the receipt. This keeps the shared Foundation and ICU paths and enables the correct OS guards. The [IL layer selection](../pack.py) follows system API availability. watchOS shares tvOS's managed implementation without GSS.framework. Each platform still needs its own [native PAL](../Apple/README.md) and per-RID CoreLib.

The experimental `osx-x86`, `ios-arm` (Armv7) and `ios-armv6` targets provide IL only. They require a matching external PAL, historical SDK and native toolchain for executable output. The control and simulator archives cannot stand in for these missing 32-bit assets.

The script evaluates the pinned [CoreCLR project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/System.Private.CoreLib/System.Private.CoreLib.csproj) and its shared project items. Android activates Android, Linux and Unix build conditions. It then builds the upstream generators, emits resources and compiles CoreLib without any reference assembly. SDK references are used only to compile the generators and the audit helper. The helper reads the public identity of the matching host CoreLib. Mono.Cecil reads metadata without loading the candidate DLL. No Mono runtime or Mono CoreLib is involved.

The upstream VM headers produce linker roots through `CreateRuntimeRootILLinkDescriptorFile.targets`. On Linux, the standalone MSBuild task host may fail with MSB4216; the offline descriptor project executes the same two locked ILLink tasks in-process via MSBuild UsingTask overrides. This does not change the input files, descriptor logic or assembly identity. The script applies the library-mode ILLink pass with explicit descriptors and suppressions. Review `build/<target>/link.log` on every upgrade. The pinned Unix build can report IL2009 for Windows-only activation roots. Windows can report IL2026 and IL2121 about trimming and COM support.

## Porting boundaries

| CPU family | Selection and exceptions |
| --- | --- |
| x86, x64, Armv7, Arm64, LoongArch64, RISC-V64 | The upstream CoreCLR project selects the CPU. The experimental Android RISC-V64 identifier still selects upstream `Architecture.RiscV64` (9). |
| Apple Watch armv7k and arm64_32 | armv7k uses 32-bit ARM. arm64_32 reports `Architecture.Arm64` with `TARGET_32BIT` and 4-byte native integers, C longs and native floats. Its CoreLib digest and Mach-O CPU are distinct from arm64. |
| s390x, ppc64le, armv6 | Explicit `TARGET_S390X`, `TARGET_POWERPC64` or `TARGET_ARMV6` enables an existing shared-source branch. |
| Android armeabi, mips, mips64 | Each target adds only its own historical enum member (100, 101 or 102) and `ProcessArchitecture` branch. |
| Linux armv5 | The soft-float ARMv5TE port reports `Architecture.Arm` (2). It has its own target metadata and does not select the upstream ARMv7 VM context. |
| Linux ppc64, ppc32, riscv32, mips32, mips32le, mips64, mips64le, sh4, loongarch32, sparc64 | The public enum lacks a matching member. `ProcessArchitecture` returns WindAOT's unknown value `(Architecture)(-1)`. The exact target stays in assembly metadata. |

Only CPUs in the first row have upstream CoreCLR exception-context offsets for this build. For all other rows the script excludes the four private VM unwinder files and their four matching linker roots. Shared exception handling remains present. WindAOT must handle unwinding independently. Revisit these exclusions when upstream adds a native port. This output cannot replace CoreLib in a stock runtime.

The experimental [win-arm](../../../evaluation/WindowsArm32/README.md) uses the original `TARGET_ARM` and Windows build conditions, with its own IL-only CoreLib. Windows x64 and Arm64 use LLP64. Other 64-bit profiles use LP64. Every 32-bit profile uses ILP32. Big-endian profiles are Linux s390x, ppc64, ppc32, mips32, mips64 and sparc64. The managed architecture enum cannot establish a native calling convention. For example, upstream documents `Armv6` as hard-float while WindAOT's Linux ARMv6 target requests soft-float. Verify native flags, argument passing and linked objects separately.

## Evidence and controls

* Consume only `<out>/<target>/System.Private.CoreLib.dll`. Its adjacent `corelib.json` records the source and toolchain digests, preprocessor symbols, optional patch, VM exclusions, raw and linked DLL hashes and the hash of `audit.json`. Preserve the upstream license and notices.
* `audit.json` records identity, layout facts, MVID and the hashes of `signatures.txt`, `imports.txt` and `icalls.txt`. Static checks cover process architecture, OS selection, pointer and C scalar sizes, byte order, 128-bit and Decimal layout, volatile reads, intrinsic selection, CoreCLR MethodTable offsets, VM exception roots and linker substitutions.
* `build/<target>/` contains MSBuild evaluation, response files, diagnostics, raw IL and any `architecture.patch`. All source edits apply to generated copies. Input trees remain unchanged.
* Repeat the build in a different directory. Require the same final DLL SHA-256 before accepting a lock update. Check it against the compiler's target lock when creating a pack via [pack.py](../pack.py).
* For a matching 11.0.1 official CoreCLR reference, run the optional metadata control below. It compares the type, field and method declarations including layout values, P/Invoke entry points and InternalCall status. The comparison allows ReadyToRun in the official DLL. It does not compare method bodies.

```powershell
$rid = "android-arm64"
$reference = "$HOME/.nuget/packages/microsoft.netcore.app.runtime.$rid/11.0.1/runtimes/$rid/lib/net11.0/System.Private.CoreLib.dll"
& "$dotnet/dotnet.exe" exec --fx-version 11.0.1 "$out/tools/CoreLibTools.dll" compare "$out/$rid/System.Private.CoreLib.dll" $reference
```

Use [verify.py](verify.py) on trusted local build directories. It checks all 75 receipts by default. Use `--targets` to restrict verification to a subset. The optional `--repeat` compares build receipts including both DLL digests and all audit data. The optional `--official` runs the generated comparison helper against matching targets in a verified official pack produced by [pack.py](../pack.py). Review the reported control count.

```powershell
python -B tools/Bcl/CoreLib/verify.py --out $out --repeat artifacts/bcl-corelib/repeat --targets android-arm64
python -B tools/Bcl/CoreLib/verify.py --out $out
python -B tools/Bcl/CoreLib/verify.py --out $out --dotnet-root $dotnet --official artifacts/bcl/official --targets osx-arm64 osx-x64 ios-arm64 iossimulator-arm64 iossimulator-x64 maccatalyst-arm64 maccatalyst-x64 tvos-arm64 tvossimulator-arm64 tvossimulator-x64
```

With the 11.0.1 lock, all 75 receipts and all ten Apple declaration comparisons pass. Omitting `--targets` in the last command compares all 24 same-RID controls. The check reports all failures and exits with an error for `linux-bionic-arm64` and `linux-bionic-x64`. The [Linux Bionic source profiles](../../../evaluation/LinuxBionic/README.md#bcl-input-audit) use Linux project conditions. Microsoft's Bionic CoreLib includes Android time-zone and special-folder declarations. A separate comparison with the corresponding Linux CoreLib matches all 56,911 ARM64 and 57,081 x64 declarations. This comparison does not establish Bionic PAL or ABI compatibility.

When adding a CPU, update `TARGETS`, `ARCH`, byte order and the compiler's target profile together. Check the MSBuild file list and every new symbol against upstream. Only add a CPU to `CORECLR_CPU` after verifying the VM offset tables. An SDK or runtime upgrade also requires reviewing the archive and binaries, product revision, pinned resources, feature switches, descriptors and public identity.

Static checks cannot establish target execution. Native acceptance still requires PAL and GC integration, the correct interop and internal-call implementations, SIMD lowering, layout and unaligned-access tests, exception propagation and device or emulator probes for the target ABI. The managed build retains upstream CoreCLR feature flags. WindAOT must provide the actual runtime capability answers.
