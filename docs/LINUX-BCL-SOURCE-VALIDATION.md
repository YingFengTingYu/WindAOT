# Locked source BCL: additional Linux CPU acceptance

Scope: exact main `b9fe2c8c036dd42a138fdc2c44019faf5d01791e`, plus the
already verified host-only CoreLib producer fix for Linux in-process MSBuild
tasks. No lock changes. Build/execute on cloud Debian 13 Linux x64; guest
programs run in real architecture-specific QEMU user mode. This validates
the **new locked source BCL**, separate from earlier stock-BCL experiments.

The pinned runtime archive, SDK 11.0.101, ILLink 11.0.1 and references were
verified, all five CoreLib builds independently produced on Linux.
All SHA-256 values match the repository's existing embedded lock byte-for-byte.

| Target | Source CoreLib SHA-256 | Build status |
| --- | --- | --- |
| linux-armv5 | `43e54641b7ccd264bf67a04048e3c0f71fa0e1f58a6a7b5e524beea3637616d6` | PASS |
| linux-mips64 | `209b669f02c8939eeacad0c7e376e7677df58b40fbf31c2bded1c5991ce65a33` | PASS |
| linux-mips64le | `25ff7dfb129e77c62a64f52d12950860a3a835f9e1e1594fc834c8b6b11bd0d5` | PASS |
| linux-sh4 | `14560bef0f9fe87e1e595ba84b2df15d7753033cf74c12b968913af6c084c17a` | PASS |
| linux-loongarch32 | `dfdf129493b8242e59dd03612d9a317272e2cad244b5fdf86d98eaf232a6069a` | PASS |

Audit verified all 5 builds. A five-target source pack constructed with
`tools/Bcl/pack.py create` and `verify` passed all 196 files and 2 layers.
The same verified pack beside the compiler and the explicit `--runtime-pack`
argument are used with empty host NuGet cache. Manifest SHA-256:
`5de37eb55252429ccf4612551069af2257fb98d0031d211b9b1300c90ebbaefb`.

All guest inputs are the same untouched IL, frozen from earlier stock-host
builds. Exact DLL SHA-256:

* BclAbi: `28c8ad3b09fe74acfc95335cf3ae2c3aa0f44af1638cc0e3607d9f635101a4dd`
* RuntimePlatform: `4e77de5ed64533fbb8a36097d06e76ad593109c481c45a24b6f51cad9be8b253`
* Portability: `e5683336dd3a9813b95a9f7fc0eec0c884e837b7e45645f01cc45c6e88435c4a`
* LinuxFileTime64: `7e1b2097fcf64bf9cb8e7c9c2ff7bacf5ce081a03b8849d7dfd80242175e51a4`

The script uses the established cross toolchains and QEMU CPU choices in
[Linux architecture matrix](LINUX-ARCHITECTURE-MATRIX.md). Each test uses
the explicit invariant-globalization contract for the unsupported
experimental native globalization PALs; neither unsupported crypto nor
full cultural behavior is silently made available by these tests.

## ARMv5 Linux: native acceptance

The Bootlin ARMv5TE EABI soft-float, GCC12.3/glibc2.39 toolchain and
Debian QEMU10.0.13 `qemu-arm -cpu arm926` were used. All four DLLs
were exported, compiled to ELF32 little-endian C++11 native executables,
and each executed successfully twice. Portability was additionally
executed with both GC modes, six actual collections in each mode. BclAbi
repository checker confirmed ptr/long/nfloat 4 bytes, little-endian,
EABI5 soft-float flags; all exported manifests verified `origin=source`,
`rid=linux-armv5` and the exact CoreLib SHA above. RuntimePlatform reports
`Arm`, 32-bit, `linux-armv5`. Portability layout, GC roots, RVA, generics
and wide arithmetic passed; large file and year-2042 times passed.
All four ELF images have highest direct requirement GLIBC_2.38, actually
run against glibc 2.39; this does not claim older libc or hardware support.

Image SHA-256:

| Case | ELF SHA-256 |
| --- | --- |
| BclAbi | `1cef21443aa1303175b6aca29b5edffc6b6f5eabcc99006bfeeb17d85f3d2c47` |
| RuntimePlatform | `3642f927a8b84b8fccb5ce29c8696332eff34554852c0d8f167ac74ef8e37749` |
| Portability | `94de8af7cffc941b209c3e095c902299d7e6f6730207ea05d186ec33384ad635` |
| LinuxFileTime64 | `0837b71856b568d1a07cee3e3305b53dc2046f696e76b90d2649b42c6f1192ee` |

For reproduction with the correct cross compiler on PATH, run:

```sh
python3 -B evaluation/check_linux_targets.py --tool "$tool" --runtime-pack "$pack" \
  --target armv5 --invariant-globalization --min-os 2.39 \
  --cases BclAbi RuntimePlatform Portability LinuxFileTime64 --inputs "$frozen" \
  --emulator qemu-arm --cpu arm926 --sysroot "$sysroot" --repeat 2 --out "$out"
```

## Remaining native acceptance

MIPS64 BE, MIPS64LE, SH4, LA32S ILP32D: source pack verified; actual new
BCL ELF/QEMU regression pending. Old BCL evidence does not satisfy this gate.
