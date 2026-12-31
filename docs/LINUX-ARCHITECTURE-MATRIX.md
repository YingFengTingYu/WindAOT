# Linux 架构与运行验证

这份记录对应 WindAOT 主线在 0.3.0-preview.1 之后的改动。工具在 Linux x64 上运行，`--target` 选择生成程序的 CPU。MSBuild 中使用 `WindAOTPlatform=linux`、`WindAOTTarget` 和可选的 `WindAOTMinOS`。实验性选择在 `windaot.json` 中标记为 `experimental`。运行时标识说明进程目标，不能据此推断微软提供同名框架包。

主线当前要求每个 Linux 目标使用自己的 CoreLib。请先按[统一 BCL 说明](../tools/Bcl/README.md)安装完整的 `packs/` 或为脚本传 `--runtime-pack <目录>`。CLI 固定实际目标并记录来源和摘要。下表记录早期执行结果。ARMv5、MIPS64 N64 大小端、SH4 和 LA32S 的分支验收截至 `df62b5c6`，使用引入统一包前的 BCL。统一包仍需按目标分别进行原生复验。

## 早期已运行的目标

下列每行均完成了 C++11 导出、Release 编译、链接和三个托管探针的原生执行。x64 直接运行在 Ubuntu 24.04 的 WSL2 环境中，其余使用 QEMU Linux 用户模式和目标 glibc。CPU 一栏列的是测试模型。它不代表最低硬件配置。

| `--target` | 位宽和字节序 | GNU 前缀 | 测试 CPU | 状态 |
| --- | --- | --- | --- | --- |
| x64 | 64 小端 | x86_64-linux-gnu | x86-64 宿主 | 已有 |
| x86 | 32 小端 | i686-linux-gnu | max | 已有 |
| arm32 | 32 小端 | arm-linux-gnueabihf | cortex-a9 | 已有，ARMv7-A 硬浮点 |
| arm64 | 64 小端 | aarch64-linux-gnu | max | 已有 |
| ppc64 | 64 大端 | powerpc64-linux-gnu | power9 | 已有，ELFv1 |
| ppc64le | 64 小端 | powerpc64le-linux-gnu | power9 | 已有，ELFv2 |
| armv5 | 32 小端 | arm-buildroot-linux-gnueabi | arm926 | 实验，ARMv5TE/TEJ EABI5 软浮点，见后续验收 |
| armv6 | 32 小端 | arm-linux-gnueabi | arm1176 | 实验，EABI5 软浮点 |
| ppc32 | 32 大端 | powerpc-linux-gnu | 750 | 实验 |
| mips32 | 32 大端 | mips-linux-gnu | 24Kf | 实验，O32 |
| mips32le | 32 小端 | mipsel-linux-gnu | 24Kf | 实验，O32 |
| mips64 | 64 大端 | mips64-unknown-linux-gnu | 5Kf | 实验，N64 硬浮点，见后续验收 |
| mips64le | 64 小端 | mips64el-unknown-linux-gnu | 5Kf | 实验，N64 硬浮点，见后续验收 |
| riscv32 | 32 小端 | riscv32-buildroot-linux-gnu | rv32 | 实验，ILP32D |
| riscv64 | 64 小端 | riscv64-linux-gnu | rv64 | 实验，LP64D |
| s390x | 64 大端 | s390x-linux-gnu | max | 实验 |
| loongarch64 | 64 小端 | loongarch64-linux-gnu | la464 | 实验，LP64D |
| sparc64 | 64 大端 | sparc64-linux-gnu | TI UltraSparc II | 实验，SPARC V9 |

历史矩阵使用 .NET 11.0.1 Linux x64 实现程序集中的 IL、ILDiet、GCC 13.2/13.3 和 glibc 2.39。未逐个验证各架构专用的微软实现包。需要原生 PAL 的路径仍须提供匹配目标、系统 ABI 及框架版本的库。QEMU 用户模式沿用宿主内核，不能代替旧内核、实机和完整应用测试。

## 如何复现

在 Linux x64 上从仓库根目录运行。下例假定已安装 .NET 11 SDK、Python 3.11+、Ninja、CMake、GNU readelf、交叉编译器、目标开发包和 QEMU。使用[源码构建的工具](../README.md#从源码试用)，每次选择新的输出目录。先为一个目标导出，再把原始 DLL、依赖描述和运行配置按哈希原样复用。

```bash
set -eu
tool="$PWD/artifacts/tool/windaot"
out=$(mktemp -d)
test=evaluation/check_linux_targets.py
python3 "$test" --tool "$tool" --invariant-globalization --target sparc64 --min-os 2.39 \
  --cases RuntimePlatform Portability LinuxFileTime64 --export-only --out "$out/inputs"
python3 "$test" --tool "$tool" --invariant-globalization --target sparc64 --min-os 2.39 \
  --cases RuntimePlatform Portability LinuxFileTime64 --inputs "$out/inputs" \
  --emulator qemu-sparc64 --cpu 'TI UltraSparc II' --sysroot /usr/sparc64-linux-gnu \
  --repeat 2 --out "$out/sparc64"
python3 "$test" --tool "$tool" --invariant-globalization --target loongarch64 --min-os 2.39 \
  --cases RuntimePlatform Portability LinuxFileTime64 --inputs "$out/inputs" \
  --emulator qemu-loongarch64 --cpu la464 --sysroot /usr/loongarch64-linux-gnu \
  --repeat 2 --out "$out/loongarch64"
```

- `--sysroot` 对应 QEMU 的 `-L`。独立解压的工具链还可用 `--compiler-sysroot` 设置 CMake 编译根目录，用 `CC`、`CXX` 指定匹配目标的 GNU 编译器。两处路径可能不同。
- [静态检查脚本](../evaluation/check_linux_target_admission.py) 只验证接受目标和完成分析。`--export-only` 再验证工程和配置。上面后两次命令才包含链接和执行，结果在各自的 `targets.json`、日志及输出文件中。
- 默认 `--gc-backend unity --symbols strip`。对照使用 `--gc-backend upstream --symbols separate`。复用 `--runtime-export /path/to/dn2cpp-targets.cmake` 时必须保持工具版本、目标、构建选项和 GC 一致。导入静态库后改变开关无法替换已经编译的收集器。
- `--min-os 2.39` 限制最终 ELF 对 glibc 的直接需求。此次 67 个样本的最高直接版本均为 `GLIBC_2.38`。要降低要求，需使用较老且兼容的目标 sysroot、启动文件和库重新编译链接，再检查动态依赖、运行时加载的库和目标内核。编译器自身的宿主 glibc 基线与应用分开计算。

## 本轮核对内容

- [RuntimePlatform](../evaluation/RuntimePlatform/Program.cs) 检查架构、RID 和指针宽度。进程 RID 为 `linux-<目标>`，其中 `arm32` 对应 `linux-arm`。PPC32、大端 PPC64、两种 MIPS32、RISC-V32 和 SPARC64 在 .NET 11 的 `Architecture` 中没有对应值，返回 `-1`。
- [Portability](../evaluation/Portability/Program.cs) 检查紧凑布局、RVA 初始化、泛型分派、跨回收的内部指针和宽整数运算。[LinuxFileTime64](../evaluation/LinuxFileTime64/Program.cs) 在稀疏文件超过 4 GiB 的位置读写并回读 2042 年的时间戳。对照使用同一份 IL 的 x64 CoreCLR 输出，只按目标调整架构、指针宽度和字节序相关字段。
- 默认 Unity GC 下 15 × 3 个程序均运行两次。LoongArch64、SPARC64 用上游 BDWGC 另跑 2 × 3 个程序，并验证独立调试文件及目标端序下的调试链接校验值。17 组 `Portability` 另在全停顿和增量模式各运行一次，逐次核对模式和回收计数。独立的[原生收集器探针](../evaluation/UnityGCArchitecture/README.md) 还覆盖工作线程、弱引用、终结器和写屏障。
- PPC32、RISC-V32、LoongArch64、SPARC64 另跑 `UnalignedVariants`、`BitCastContracts`、`AsyncFiles`、`UnixSockets`，每个程序各两次。总计 67 个 ELF、134 次输出对照，另有 34 次 GC 模式检查。
- [原子与 futex 探针](../evaluation/LinuxAtomicCapabilities/README.md) 验证整数和指针的无锁条件。构建时还会实际链接 8、16、32 和 64 位原子操作，按需引入 `libatomic`。例如 [RISC-V64 的两套 GCC](../evaluation/LinuxAtomicCapabilities/link-20261231.json) 都能直接处理 64 位操作，但其中的 GCC 12.3 需要额外的字节与半字操作符号。以前测试的 ARMv6、PPC32、MIPS32 两种端序和 RISC-V32 工具链需要该库提供 64 位操作。RISC-V32 的无超时等待与唤醒使用 `futex_time64`。带超时的系统调用必须另行核对时间结构布局。
- [Linux PAL 探针](../evaluation/LinuxAbiProbe/README.md) 验证文件锁、映射、时钟、信号、套接字与 epoll。在七种 32 位目标上，QEMU 8.2.2、10.0.13 和 11.1.4 的套接字超时检查失败，单独调用 libc 也能复现。同一二进制和用户态库在 [QEMU 开发快照 a8576ec5](https://github.com/qemu/qemu/blob/a8576ec53c3204c6335270e7b71270da272bf56a/linux-user/syscall.c#L2661-L2695) 上通过。x86 直接使用宿主内核也通过。
- 全部主程序的 `GNU_STACK` 都为 `RW`。本轮 MIPS O32 sysroot 的部分共享库仍请求可执行栈，部署时需独立核对依赖库。

## 后续验收：ARMv5 Linux

2026-12-30 在 Linux x64 云端，使用 Bootlin
[ARMv5 EABI](https://toolchains.bootlin.com/releases_armv5-eabi.html)
`armv5-eabi--glibc--stable-2024.02-1`（GCC 12.3、glibc 2.39，
压缩包 SHA-256 `9c43357d0eb79ba3f1aab8f020bdc673d24af0a44e2825c19eee2917308bc47e`），
Debian QEMU 10.0.13 用户模式 `-cpu arm926`，Release C++11、默认 Unity GC、
默认 strip。编译参数为 `-march=armv5te -mfloat-abi=soft`。
链接后检查 EABI5、ELF32 小端 EM_ARM、v5TE/TEJ CPU attributes 与软浮点，
而不是仅认 ELF machine；armv5 产物分别作为 armv6 和 arm32 检查时均被拒绝。
使用 Linux x64 的 .NET 11.0.1 实现 IL 与三个原样冻结的测试 DLL：

| 探针 | DLL SHA-256 | 真正生成、链接和运行 |
| --- | --- | --- |
| RuntimePlatform | `4e77de5ed64533fbb8a36097d06e76ad593109c481c45a24b6f51cad9be8b253` | 2 次，Arm、linux-armv5、4 字节 |
| Portability | `e5683336dd3a9813b95a9f7fc0eec0c884e837b7e45645f01cc45c6e88435c4a` | 2 次；全停顿和增量模式额外各 1 次，Unity GC 7.7.0 各 6 次回收 |
| LinuxFileTime64 | `7e1b2097fcf64bf9cb8e7c9c2ff7bacf5ce081a03b8849d7dfd80242175e51a4` | 2 次；大文件偏移和 2042 时间戳通过 |

三个程序最高直接 glibc 需求均为 GLIBC_2.38，动态链接器检查全部依赖
（包括 64 位操作使用的 libatomic）可解析；GNU_STACK 均为 RW，无 CoreCLR/JIT。
ARMv5 的位宽、RID 与 ARM 架构 enum 一致：`Architecture.Arm`（没有独立 Armv5 enum）。
回归使用相同 RuntimePlatform IL 在 Linux x64 生成并运行 2 次，
逐字节匹配原版 CoreCLR 输出。独立原生 Unity collector 在 ARM926
与 x64 各进行 STW 和 incremental 3 次，4 个登记线程、内部根、弱引用、
终结器及线程局部分配计数均通过。[原子和信号探针](../evaluation/LinuxAtomicCapabilities/README.md)
验证了 ARMv5 的 kuser 原子路径，不依赖锁式 libatomic 模拟来处理中断/暂停相关的 32 位槽。
这只适用于提供 Linux kuser helpers 的匹配 EABI5 工具链；没有实机、
旧内核或通用应用兼容性承诺，默认仍标为实验。

复现时选择匹配的 ARMv5 glibc 工具链（不要误用硬浮点或 ARMv7 编译器）：

```bash
set -eu
tool="$PWD/artifacts/tool/windaot"
out=$(mktemp -d)
test=evaluation/check_linux_targets.py
export CC=arm-buildroot-linux-gnueabi-gcc
export CXX=arm-buildroot-linux-gnueabi-g++
sysroot=$("$CC" -print-sysroot)
python3 "$test" --tool "$tool" --target armv5 --min-os 2.39 \
  --cases RuntimePlatform Portability LinuxFileTime64 \
  --emulator qemu-arm --cpu arm926 --sysroot "$sysroot" --repeat 2 --out "$out/armv5"
```

## 后续验收：MIPS64 N64 两种端序

2026-12-30 在 Linux x64 云端顺序使用开源构建项目
[cross-tools/gnu-cross 的 20261001 release](https://github.com/cross-tools/gnu-cross/releases/tag/20261001)
（GCC 16.2.0，glibc 2.44）和 Debian QEMU 10.0.13 用户模式 `-cpu 5Kf`；
两个下载包均与该 release 公布的 SHA-256 一致。

| 目标 | 编译器压缩包 SHA-256 | 实际程序 |
| --- | --- | --- |
| mips64 | `ef21c62b4308c7d6d93f6ca65662dd8984866accab87087e878addaa726fb1f8` | ELF64 大端，N64，MIPS III |
| mips64le | `48fca0813fb032adb2254d37276d82a32688d197417cf8c9e102cb26882b9c74` | ELF64 小端，N64，MIPS III |

两者显式 `-mabi=64`，原生预检实际验证 `_MIPS_SIM == _ABI64`、
指针及 long 为 8 字节，内存字节顺序分别为 01 和 04，glibc 2.44，硬浮点双精度。
动态加载器为 `/lib64/ld.so.1`。ELF gate 要求 64 位和正确端序，
拒绝 N32/O32/O64 等不匹配 ABI flags 与软浮点；两种真实产物还分别
作为相反端序和 O32 进行拒绝测试。Linux 的 `mips64` 与旧版 Android 的同名选择
由目标 OS 区分：历史 Android 的 MIPS64 仍为小端私有实现包，不受本改动影响。

六个实际 C++11 Release 产物均符合 N64（flags `0x20000007`）且 GNU_STACK RW；
各自的三个托管探针均使用上文 ARMv5 验收列出的同版本、相同 SHA-256 的原始 DLL，
每程序运行两次（12 次匹配）：

- RuntimePlatform：`process=-1`、`os=-1`（.NET 11 无 MIPS64 Architecture 成员）、
  width=8、process64/system64=True、RID 为 `linux-mips64` 或 `linux-mips64le`。
- Portability：运行期 layout/大小端、RVA、泛型、宽整数和通过 GC 保留内部根全部匹配；
  每架构另外运行 STW 和 incremental 各一次，Unity GC 7.7.0 均实际回收 6 次。
- LinuxFileTime64：大文件和 2042 时间戳测试全通过。

每架构原生 GC 探针再进行 3 次 STW + 3 次 incremental（共 12 次），
四个登记线程、内部根、弱引用、终结器、线程局部分配统计通过。
整数/指针/64 位原子、futex 及 512 次定向信号各验证通过（信号测试各 3 次），
无需为 N64 写新的锁自由原子实现。六个 ELF 最高直接 GLIBC 要求均为 **2.42**，
动态依赖全部可解析，不含 CoreCLR/JIT。该值只是 glibc 2.44 sysroot 的实际链接结果，
不是旧版 MIPS 系统兼容承诺。应使用较老且匹配的 sysroot 才能测试更低 glibc 基线。
没有物理硬件、旧内核、完整应用验收；Linux 两个 N64 选择均保持实验标记。

复现时也可以使用 Debian 的 `mips64-linux-gnuabi64` / `mips64el-linux-gnuabi64`，
注意不能拿只支持 N32 的编译器代替。本次工具链 prefix：

```bash
set -eu
tool="$PWD/artifacts/tool/windaot"
out=$(mktemp -d)
test=evaluation/check_linux_targets.py
for pair in mips64:mips64 mips64le:mips64el; do
    target=${pair%:*}
    prefix=${pair#*:}-unknown-linux-gnu
    export CC="$prefix-gcc"
    export CXX="$prefix-g++"
    export PATH="$(dirname "$(command -v "$CC")"):$PATH"
    python3 "$test" --tool "$tool" --target "$target" --min-os 2.44 \
      --cases RuntimePlatform Portability LinuxFileTime64 \
      --emulator "qemu-${pair#*:}" --cpu 5Kf --sysroot "$("$CC" -print-sysroot)" \
      --repeat 2 --out "$out/$target"
done
```

## 后续验收：SH4 小端

使用 [cross-tools/gnu-cross 20261001 release](https://github.com/cross-tools/gnu-cross/releases/tag/20261001)
的 SH4 multilib 工具链（GCC 16.2.0、glibc 2.44）；压缩包 `sh4-multilib-linux-gnu.tar.xz`
SHA-256 为 `038f818b8069b69416aaa2deadb055dd8e5c076f8411c541d061e86a7fd2070a`，
与发布校验值一致。编译器默认宏为 `__sh__`、`__SH4__`、`__SH_FPU_DOUBLE__` 和小端；
默认 sysroot 为正确的 SH4 double-float 变体，额外指定 `-m4` 反而会查找不存在的
multilib 启动文件，因此验证工具链保留默认参数并由 CMake 编译期确认 ISA。
GNU SH 链接器可产生共有 ISA flag，所以 ELF gate 验证 32 位小端 EM_SH，
而不把 ELF flag 当作能独立证明 SH4 的依据。三件托管产物均为
ELF32 EM_SH，flags `0x17`（sh2a-or-sh4），GNU_STACK RW。

使用 Debian QEMU 10.0.13 用户模式，最小原生 setjmp/getcontext 程序在
sh7750r、sh7751r、sh7785 三种 CPU 全部通过，未重现旧工具链组合的非法指令。
32 位 int/pointer 为 lock-free，64 位原子允许 libatomic；futex 240 次，
定向信号 512 次成功。Unity GC 原生四线程探针在 sh7751r STW 3 次和增量 3 次均通过，
内部根、终结器、弱引用和线程局部分配统计正确；未改 GC 实现。

同前述原始三个 .NET 11.0.1 DLL 经 WindAOT 导出 C++11 Release 并编译：
RuntimePlatform、Portability、LinuxFileTime64 各运行两次（6 次匹配）。
RuntimePlatform 为 `process=-1`、`os=-1`（无标准 SH4 Architecture 枚举）、
`width=4`、`rid=linux-sh4`；Portability 另跑 STW 和增量模式，各真实 GC 6 次，
布局、RVA、泛型、宽运算与 GC 根均正确；大文件与 2042 时间戳正确。
三件产物最高直接 GLIBC 要求均为 2.38，但只在 glibc 2.44 sysroot 实测，
不能据此保证更老的用户空间或内核。物理硬件及完整应用未验收，保持实验标记。

```bash
export CC=sh4-multilib-linux-gnu-gcc
export CXX=sh4-multilib-linux-gnu-g++
python3 evaluation/check_linux_targets.py --tool artifacts/tool/windaot \
  --target sh4 --min-os 2.44 --cases RuntimePlatform Portability LinuxFileTime64 \
  --emulator qemu-sh4 --cpu sh7751r --sysroot "$("$CC" -print-sysroot)" \
  --repeat 2 --out "$(mktemp -d)/sh4"
```

## 后续验收：LoongArch32 ILP32D（LA32S）

GCC 16 已[正式支持 LA32/LA32R](https://gcc.gnu.org/gcc-16/changes.html)，
glibc 2.44 [加入 LoongArch32](https://sourceware.org/pipermail/libc-alpha/2026-July/179159.html)。
但 2026-12-30 使用 cross-tools/gnu-cross 20261001 的
`loongarch32-unknown-linux-gnu.tar.xz`（GCC 16.2.0、glibc 2.44，
SHA-256 `d562c63e60041f571afdb3e5b980f7b888d5e88ba412fac99fa28e556c8a6f14`，
发布校验值匹配）导出的真正 ELF32 ILP32D 在 QEMU LA32 用户模式启动时即 SIGILL，
普通 C hello world 及原生静态/动态程序均在进入 main 前失败。
glibc 的 setjmp 实现包含不适用于 LA32 的 64 位指令，上游的
[2026-08-24 patch review](https://sourceware.org/pipermail/libc-alpha/2026-August/179958.html)
也记载 LA32 pointer guard 支持有待维护者审查。未修改/禁用指针保护，
也不把该正式工具链记为已通过。

改用 Loongson 社区 LA32 相关项目的 [Yongbao-Embedded 0.15 release](https://github.com/sunhaiyong1978/Yongbao-Embedded/releases/tag/0.15)，
与其 [CLFS LA32 文档](https://github.com/sunhaiyong1978/CLFS-for-LoongArch32/blob/main/Qemu_For_LoongArch32-Simple.md)
提供的模拟器配套的社区工具链，实测版本 GCC 16.0.0 20251201 experimental、
带 LA32 移植的 glibc 2.42、QEMU LoongArch32 9.2.94（`-cpu max32`）。
下载文件的实际 SHA-256（记录本次实验使用的字节，不是签名认证）：

- `loongarch32-unknown-linux-gnu-gcc-libc.x86_64.tar.xz`：
  `23dd5bc68058fcea72d3e88bd1960a5189359e329872153bec1b2cc0a25f1a0c`
- `qemu-x86_64-to-loongarch32`：
  `844a968e8977c779b10a96067e1fdbbd3d432f4665ffedfad1b1004ce221ec22`

原生 hello world、setjmp/getcontext、int/pointer lock-free、
futex_time64 422 次、定向信号 512 次均成功。Unity GC 原生 4 线程探针
全停顿 3 次、增量 3 次全部通过，内根/弱引用/终结器/线程局部分配统计均正确，
无需修改现用 GC。Brotli 的原有模型属性排除规则只覆盖 LA64；此处扩展到 LA32，
以免传给编译器不支持的 `model("small")` 优化属性。LA32 和 Linux x64 原生编码解码往返
均通过（2048 -> 79 -> 2048 字节，内容匹配）。

选项 `loongarch32` 显式要求 `__loongarch_grlen == 32`、ILP32D 双浮点、小端。
同一组原始 .NET 11.0.1 DLL 分别经 ILDiet + C++11 Release 导出并实际运行：
RuntimePlatform、Portability、LinuxFileTime64 各两次（6 次匹配）。
每个 ELF32 EM_LOONGARCH flags `0x43`，GNU_STACK RW，
动态加载器 `/lib32/ld-linux-loongarch-ilp32d.so.1`。
RuntimePlatform = width 4、linux-loongarch32 RID、标准 Architecture 枚举缺失时返回 -1；
Portability 每种 GC 模式额外匹配一次，各发生真实 6 次 GC，
大文件/2042 时间戳匹配。最高直接 GLIBC 要求均为 2.38，仅说明这次社区 sysroot 的 ELF 属性；
并不是 glibc 2.38 已支持 LA32，也不是 glibc 2.44 正式发行或物理硬件验证。
LA32R/ILP32S 无 FPU 软浮点变体未运行，不应按 LA32S 通过宣称支持，
该目标仍为实验标记。

```bash
export CC=loongarch32-unknown-linux-gnu-gcc
export CXX=loongarch32-unknown-linux-gnu-g++
python3 evaluation/check_linux_targets.py --tool artifacts/tool/windaot \
  --target loongarch32 --min-os 2.42 --cases RuntimePlatform Portability LinuxFileTime64 \
  --emulator /path/to/qemu-x86_64-to-loongarch32 --cpu max32 \
  --sysroot "$("$CC" -print-sysroot)" --repeat 2 --out "$(mktemp -d)/loongarch32"
```

## 尚未验收的边界

上述 LA32S 实测只覆盖社区工具链，正式 glibc 2.44 启动问题、LA32R/ILP32S、
物理硬件、旧系统及大规模应用尚未验收。其余 glibc Linux 目标的实验适配
已覆盖前述 CPU/ABI 矩阵；实验验证不代表产品正式支持。

Android 的历史 ABI 使用另一套 NDK、Bionic 和实现程序集，验收情况见 [Android](ANDROID.md)。
