# Linux locked-BCL regression bootstrap (2026-12-31)

Exact WindAOT implementation baseline `f002ff30072c489cecad6f9305c4bf7b8669a321`.
The cloud workspace was newly allocated, so its previous x64 source pack, SDK,
three frozen probe inputs, several target compilers and QEMU were recovered.
The tool is rebuilt from the baseline, not the old tool: the current BclAbi
export logs identify the above exact commit. The harness adds native direct x64
execution and records the selected CoreLib provenance; all 11 existing ELF/glibc
unit tests passed.

## Inputs and BCL provenance

.NET SDK 11.0.101, stock CoreCLR 11.0.1, Linux x64 Debian 13, GCC 14 and
glibc 2.41 on the host. Microsoft runtime commit
`ee358105ac01d75539f3b08a5afd8230664af4ff`; exact runtime source archive
SHA-256 `ff91e86727a1ce1cf744b25797ef7ae2046dc4c652ff8211647022d1e254fa86`,
ILLink 11.0.1 `illink.dll` SHA-256
`b1f338e117031f53e7e1a3f4dc436a316e95de7418c1b7fc701426d4910375ed`,
both checked against the producer lock. The three official Linux NativeAOT
x64/arm/arm64 runtime packages were downloaded and their SHA-512 hashes
matched the target lock. The recovered locked source Linux x64 pack verified
all 187 files. The newly rebuilt MIPS64 big-endian CoreLib passed the source
audit and the assembled lock-selected pack verified all 184 files.

| Frozen input | Managed DLL SHA-256 |
| --- | --- |
| BclAbi | `0af44084599ad3a7ccd19492f92b931d6e4d2dcf4016588dbe96b0b698edfae4` |
| RuntimePlatform | `4e77de5ed64533fbb8a36097d06e76ad593109c481c45a24b6f51cad9be8b253` |
| Portability | `e5683336dd3a9813b95a9f7fc0eec0c884e837b7e45645f01cc45c6e88435c4a` |
| LinuxFileTime64 | `7e1b2097fcf64bf9cb8e7c9c2ff7bacf5ce081a03b8849d7dfd80242175e51a4` |

The last three match the historical frozen inputs; the previous BclAbi DLL
was unavailable, so the unchanged BclAbi project was rebuilt and frozen once.
The new BclAbi stock CoreCLR control actually returned
`abi ptr=8 long=8 nfloat=8 little=True` and `PASS BCL ABI`.
Use the same four inputs for all targets; do not compare the new BclAbi binary
SHA against the old, unavailable artifact.

Fresh source CoreLibs produced and exact lock digest at this checkpoint:

| Target | CoreLib SHA-256 |
| --- | --- |
| linux-mips64 | `209b669f02c8939eeacad0c7e376e7677df58b40fbf31c2bded1c5991ce65a33` |
| linux-mips64le | `25ff7dfb129e77c62a64f52d12950860a3a835f9e1e1594fc834c8b6b11bd0d5` |

These are source pack build/byte identity results, not claims of WindAOT
execution. More source CoreLib targets are being constructed from the same archive.

## Independent native toolchain preflight

A trivial native C program, not WindAOT output, printed pointer size, C long
size, actual memory byte order and target glibc version. All seven QEMU
preflights returned 0 under matching target compilers:

| Target | CPU model | ptr/long | order | guest glibc |
| --- | --- | --- | --- | --- |
| MIPS64 N64 BE | 5Kf | 8/8 | big | 2.44 |
| MIPS64 N64 LE | 5Kf | 8/8 | little | 2.44 |
| SH4 | sh7751r | 4/4 | little | 2.44 |
| LA32S ILP32D | max32 | 4/4 | little | 2.42.9000 |
| LA64 LP64D | la464 | 8/8 | little | 2.44 |
| ARMv5TE EABI soft | arm926 | 4/4 | little | 2.39 |
| ARMv6 EABI soft | arm1176 | 4/4 | little | 2.39 |

MIPS64, SH4 and LA64 GCC 16.2; community LA32S GCC 16.0.0 20251201
experimental, not the upstream 2.44 startup-failing LA32 toolchain; ARMv5/6
GCC 12.3 Bootlin checksum-verified `armv5-eabi--glibc--stable-2024.02-1`.
These are environment admission checks only. Tiny integer-only SH4 preflight
has SH flags 0x2 and is not an adequate test of full floating/SIMD/runtime ABI.
LA32S is an experimental target; LA32R and actual ARM/LoongArch hardware are
not validated by QEMU.

At 10:05 Beijing, first direct x64 and N64 BE WindAOT BclAbi exports were
underway using the exact implementation baseline and locked CoreLibs.
No native WindAOT probe is counted as passed in this bootstrap report.
