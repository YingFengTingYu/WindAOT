# Linux 架构与运行验证

这份记录对应 WindAOT 主线在 0.3.0-preview.1 之后的改动。工具在 Linux x64 上运行，`--target` 选择生成程序的 CPU。MSBuild 中使用 `WindAOTPlatform=linux`、`WindAOTTarget` 和可选的 `WindAOTMinOS`。新增的九种选择在 `windaot.json` 中标记为 `experimental`。运行时标识说明进程目标，不能据此推断微软提供同名框架包。

主线当前要求每个 Linux 目标使用自己的 CoreLib。请先按[统一 BCL 说明](../tools/Bcl/README.md)安装完整的 `packs/` 或为脚本传 `--runtime-pack <目录>`。CLI 固定实际目标并记录来源和摘要。下表记录早期执行结果。统一包仍需按目标分别进行原生复验。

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
| armv6 | 32 小端 | arm-linux-gnueabi | arm1176 | 实验，EABI5 软浮点 |
| ppc32 | 32 大端 | powerpc-linux-gnu | 750 | 实验 |
| mips32 | 32 大端 | mips-linux-gnu | 24Kf | 实验，O32 |
| mips32le | 32 小端 | mipsel-linux-gnu | 24Kf | 实验，O32 |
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
- [原子与 futex 探针](../evaluation/LinuxAtomicCapabilities/README.md) 验证整数和指针的无锁条件。ARMv6、PPC32、MIPS32 两种端序和 RISC-V32 的 64 位操作需要 `libatomic`。RISC-V32 的无超时等待与唤醒使用 `futex_time64`。带超时的系统调用必须另行核对时间结构布局。
- [Linux PAL 探针](../evaluation/LinuxAbiProbe/README.md) 验证文件锁、映射、时钟、信号、套接字与 epoll。在七种 32 位目标上，QEMU 8.2.2、10.0.13 和 11.1.4 的套接字超时检查失败，单独调用 libc 也能复现。同一二进制和用户态库在 [QEMU 开发快照 a8576ec5](https://github.com/qemu/qemu/blob/a8576ec53c3204c6335270e7b71270da272bf56a/linux-user/syscall.c#L2661-L2695) 上通过。x86 直接使用宿主内核也通过。
- 全部主程序的 `GNU_STACK` 都为 `RW`。本轮 MIPS O32 sysroot 的部分共享库仍请求可执行栈，部署时需独立核对依赖库。

## 尚未验收的 Linux 目标

[此前的架构实验](https://github.com/YingFengTingYu/WindAOT/blob/0e600725d1f54fac0e353c5fa86392f3ec1f51f3/docs/LINUX-ARCHITECTURE-MATRIX.md) 为移植提供了线索。以下目标本轮没有加入 Linux 选择器。

| 目标 | 仍需验证 |
| --- | --- |
| ARMv5 | 对应 GNU 工具链下整数和指针的无锁保证、信号与 GC 路径 |
| LoongArch32 | 匹配的 LA32 编译器、glibc 加载器和执行环境 |
| MIPS64 N64 大端与小端 | ELF64 N64 的编译器和加载器。此前的大端样本实际使用 ELF32 N32 |
| SH4 | 早期 QEMU 下原生 `getcontext` 非法指令及备用路径首次 GC 停滞 |

Android 的历史 ABI 使用另一套 NDK、Bionic 和实现程序集，验收情况见 [Android](ANDROID.md)。
