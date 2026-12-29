# Linux architecture experiments

This branch is an independent test/reference branch. It does not establish production support or replace the platform refactoring on `main`. Tests record target admission, IL analysis, C++ compilation, ELF identity, and actual execution separately. The architecture list refers to target CPU/ABI, not the architecture of the compiler host.

## Initial baseline (main b3bb5570)

Cloud: Debian 13 x86_64, .NET SDK 11.0.101 (runtime 11.0.1), GCC for the native build, Zig 0.15.2 (Clang 20.1.2) and QEMU user-mode 10.0.13 for cross experiments. The source test is the unmodified `evaluation/RuntimePlatform`: direct and reflective architecture/pointer-size queries, RID and Linux identification. Its managed input is built once; output and exit code are checked against the expected platform identity. The use of invariant globalization and the portable HTTP selection is explicit. A single probe does not certify all BCL, GC, interop or application behavior.

| Target | Initial explicit CLI | Execution evidence |
|---|---|---|
| x64 | Accepted, static analysis passed | glibc native ELF ran, exact CoreCLR output; exit 0 |
| x86 | Accepted | Previous repository coverage; not yet repeated on this branch |
| arm32 (ARMv7) | Accepted | Previous repository coverage; not yet repeated on this branch |
| arm64 | Accepted | Previous repository coverage; not yet repeated on this branch |
| ppc64 / ppc64le | Accepted | Previous repository coverage; not yet repeated on this branch |
| armv5 / armv6 / armv7 | Rejected as distinct target names | Not yet verified |
| riscv32 / riscv64 | Rejected | glibc cross experiment pending |
| loongarch32 / loongarch64 | Rejected | Not yet verified |
| mips32 / mips32le / mips64 / mips64le | Rejected | Not yet verified |
| s390x, ppc32, sparc64, sh4 | Rejected | Not yet verified |

The explicit CLI acceptance matrix can be repeated using `evaluation/check_linux_target_admission.py`. For unsupported names the tool emits a diagnostic and returns 2. This is distinct from actual code-generation failure. In the initial source, `auto` allows the C++ compiler to choose the architecture; this is an experimental path only and can accidentally use a host-specific CoreLib. Do not consider an `auto` executable a verified target-specific BCL.

## libc findings (secondary priority)

* x64 musl: the generated C++ runtime and dependencies largely compiled using Zig/Clang 20, but x86 AVX-512 code failed compilation because Clang requires `evex512` for some vector intrinsic ABI boundaries. This may also affect newer Clang on glibc; do not classify this solely as a musl issue.
* RISC-V64 musl: with `--target auto` and optional HTTP/compression dependencies disabled, all 65 initial C/C++ compile steps reached linking. The bundled BDWGC required `getcontext` and `__data_start`, which the static musl linking environment did not provide; no executable was produced. Do not bypass GC or fake symbols to claim a pass.
* The official `.NET 11.0.1` NuGet runtime pack for `linux-musl-x64` was available; the package requests for `linux-riscv64` and `linux-musl-riscv64` returned 404. A target-matched BCL must be obtained or built before claiming full RISC-V64 compatibility.

Prioritize glibc architecture experiments first. For targets without official runtime packs, record exactly which implementation IL was used and distinguish smoke testing from complete platform support. Track both byte orders of MIPS and PowerPC separately. New target names alone are insufficient; verify actual ELF class, machine, byte order, native pointer/struct layout, GC, virtual calls, P/Invoke and representative BCL behavior.

## RISC-V64 glibc experiment

* `--target auto`: unmodified `RuntimePlatform` produced ELF64 little-endian RISC-V (LP64D), dynamically linked against glibc 2.36. QEMU exited 0 and reported `RiscV64`, `linux-riscv64`, pointer size 8, and matching direct/reflective queries.
* The same runtime compiled repository `Portability/Program.cs` unchanged, using a .NET 11 test project. All lines exactly matched x64 CoreCLR: packed structure/union, RVA data, generic/interface call, GC with an interior reference and explicit collections, motion arithmetic, signed/unsigned `BigMul`, and 64-bit interlocked/volatile operations.
* Added the explicit experimental `riscv64` CLI/MSBuild target, exact CMake ISA and 64-bit little-endian checks, GNU cross-toolchain definition and ELF/QEMU test mapping. Generated C++ is byte-identical to the successful `auto` export for the runtime probe. An explicit export compiled and executed on QEMU with the same result; configuration with an x64 compiler was rejected.
* Both probes used Linux x64 .NET 11.0.1 implementation IL, invariant globalization, portable HTTP selection and disabled optional native HTTP/compression libraries. This establishes the tested architecture/C++ runtime behavior, not a matching RISC-V64 BCL or a complete application/HTTP/ICU support claim. The next phase should obtain/build matching implementation IL and exercise broader target-specific runtime boundaries.
