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

## MIPS64 N64 Linux: both endian variants

Used GCC 16.2/glibc 2.44 toolchains with actual `-mabi=64`, and QEMU
10.0.13 `qemu-mips64` / `qemu-mips64el -cpu 5Kf`. All four frozen
DLLs on both BE and LE N64 were exported, compiled, and actually
executed twice (16 matching runs). Both Portability variants performed
an additional STW and incremental execution with six genuine collections
apiece. The BclAbi checker measured ptr/long/nfloat 8 bytes and the expected
byte order, confirmed ELF64 EM_MIPS with N64 flags; all eight export manifests
verified the source origin and exact distinct per-target CoreLib hashes.
RuntimePlatform reports -1 (no public .NET Architecture enum) and distinct
`linux-mips64` / `linux-mips64le` RIDs. Layout, RVA, generics, wide arithmetic,
GC roots and 2042/large file test passed. ELF flags `0x20000007` and
highest direct GLIBC_2.42 for all eight, tested on glibc 2.44 only.

| Case | MIPS64 BE ELF SHA-256 | MIPS64 LE ELF SHA-256 |
| --- | --- | --- |
| BclAbi | `26b5980a3417ec0ecea66124a254999fe90e543773d53727af505f20570a42d1` | `5e78aa43e0ab26a6e6531931a08a233f5d2fea4c78fec75b8873882b59b956c6` |
| RuntimePlatform | `9a682a9faf18c55e10585fb02dc59f70a929296f27d14cb4a948224f2577e6ea` | `26e2099246e4bd4fa3ec3cb409dbb6b922a03abb338f9ca6e7fa9ca601062ad3` |
| Portability | `fa898d93d4d262397922464c82c456e08f9972c1af42d416fc050ac4135de614` | `97f9dc074a637dd4ff14cf6a9c66108846b3194f87a088a00d305e2c44293d65` |
| LinuxFileTime64 | `acccdd88e21741e2aa124bf288409fe6028c3d4d69c4141b030c0a40a81ffbc6` | `b33a8b7d9772ca675c636f2e41908bcfd21e2762e7d44796d4a4738bb89dace9` |

Use the ARMv5 command above with target `mips64` or `mips64le`, min-os
2.44 and the respective N64 compiler, sysroot and emulator (`-cpu 5Kf`).

## SH4 and LoongArch32 ILP32D: native acceptance

SH4: GCC 16.2/glibc2.44 default SH4 double-float multilib (not a mismatching
explicit multilib), QEMU10.0.13 `qemu-sh4 -cpu sh7751r`. ELF32 little-endian
EM_SH, flags 0x17 (shared SH2A-or-SH4 flag; the compiler architecture probe
ensures SH4). BclAbi verified ptr/long/nfloat 4 bytes. Highest direct
GLIBC_2.38, actual glibc2.44. RuntimePlatform `process=-1`,
`rid=linux-sh4`. Four original DLLs each run twice, all passed.

LA32S: same matching Yongbao experimental GCC16.0.0 / glibc2.42 and
LA32 QEMU9.2.94 `-cpu max32` documented in the previous matrix. Actual
ELF32 little-endian EM_LOONGARCH ILP32D flags 0x43, ABI measurements 4 bytes
and little-endian. Highest direct GLIBC_2.38, actual community glibc2.42.
RuntimePlatform `process=-1`, `rid=linux-loongarch32`.
All four original DLLs ran twice, all passed. The previously observed upstream
glibc2.44 startup defect and LA32R/ILP32S admission remain distinct and
unverified; no claim of formal released glibc or soft-float LA32R support.

Both Portability implementations also ran each GC mode once, six real
collections per mode. Layout, RVA, generics, wide arithmetic, internal roots,
large file offsets and year 2042 times matched. All eight exported manifests
verified `origin=source` and the exact locked per-ABI CoreLib hashes above.

| Case | SH4 ELF SHA-256 | LA32S ELF SHA-256 |
| --- | --- | --- |
| BclAbi | `bcc784f84ebbb1cb6b243adba1d731dadc2344917bcc3e7be7ab969f9ac2752a` | `7f27be55d82ff3fcdf25f6d6d48c64419ed9a8e683ccd3bff99ad0921d50f8da` |
| RuntimePlatform | `93f970d08cffa5e081c03853e0ba7d19457e2927ba30f5220342c30a2f9826fc` | `eac486efc52e2a8dc9e2ad7be870f289ef65e039f445966ae6e1c938d181fd87` |
| Portability | `79b8880abcc11e8ea95995be3d54b5b197dd505521b78aaaf7d013558f26b6e5` | `0c7c5d5693adda11a9fdb8133132a4d1a24d8847c7f14314412d2f2d01e1b392` |
| LinuxFileTime64 | `299fd93823bc48dacd630870c2bfb3fc5539595b299f70b09b134c8b8fa24e69` | `be4f106c4879a1a35e9d43ba5712fae2b44ab1320c38c32a692e9afab0d9fb8c` |

Use the ARMv5 command above with `--target sh4 --min-os 2.44` and
`qemu-sh4 --cpu sh7751r` or `--target loongarch32 --min-os 2.42`
and community `qemu-x86_64-to-loongarch32 --cpu max32`.
Use the corresponding compiler and sysroot documented in the previous matrix.

## Summary and limits

Five new locked source BCL targets: 20 actual generated native ELF images,
40 expected-output matching runs, 10 additional GC-mode runs, and 5 BclAbi
native-architecture check_native.py reruns, all passed. The pack and all 20
export manifests were also checked; the empty host NuGet cache remained
empty. No changes to target lock, app IL, GC or BCL implementation were
needed. This is not a new run of the 15 pre-existing Linux ABIs under the
new source BCL, nor a physical-hardware or large-application acceptance on
any of these five experimental guest targets.
