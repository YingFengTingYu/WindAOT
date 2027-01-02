# WindAOT 平台支持与实测矩阵

这份矩阵汇总各平台**已有的验证记录**，每条记录对应当时的源码、工具链和测试输入。**Preview 2 本轮实际重测的项目见[回归记录](../evaluation/Preview2/README.md)**。下面的历史数字不计入本轮通过数。

**运行**表示指定程序实际执行过，结果按表中环境和用例解读。**编译链接**表示已生成原生镜像，部分目标还检查了安装包。**实验**表示需要特定工具链或仅验证了部分能力。**不支持**表示已知限制。未验证的设备或功能单独标明。部署下限、SDK 版本和运行时的系统版本可以不同。

同一份应用 IL 可以复用。请为每个目标选择匹配的 [BCL 和原生库](../tools/Bcl/README.md)，分别导出、编译和运行。`--check` 只做静态检查。网络功能另见[托管 TLS 与 HTTP 后端](MANAGED-TLS.md)。

## Windows

### Win32 桌面

使用 `--platform windows --target <CPU>`。x86 和 x64 默认下限为 Windows 7（6.1）。XP 与 Vista 需要显式指定 `--min-os`，并匹配编译器、SDK 和兼容的 CRT。历史实测使用静态 CRT（`/MT`），详见[桌面工具链](../src/WindAOT/templates/build-windows.md)。

| 目标 | 验证阶段 | 已有结果与边界 |
| --- | --- | --- |
| Windows XP SP3 x86（5.1）、XP Professional x64 SP2（5.2） | 运行 | 各 77/85 对通过。同步管道取消、符号链接、稳定单播通知、CNG 签名密钥存储、扩展 DNS 记录查询、HTTP Server API v2 在 XP 上不支持。 |
| Vista SP2（6.0） | 运行 | x86 80/85，x64 81/85。x86 稳定单播地址查询超时，冷启动重试通过，保留原超时结果。 |
| Windows 7 SP1、Windows 8 | 运行 | Windows 7 的 x86、x64 各 81/85，Windows 8 各 82/85。Vista 和 Windows 7 同样不支持上述扩展 DNS 记录查询。 |
| 现代 Windows x86、x64 | 运行 | Windows 主机 build 26300 运行同一批 XP 目标程序，两种进程各 82/85。 |
| ARM32（`arm32`，默认 6.2） | 实验，运行 | [Windows 10 ARM32 build 15035 的 QEMU 记录](../evaluation/WindowsArm32/README.md)中，桌面 ABI 探针两种 GC 模式各通过 10 项。Windows RT 8.1 在入口前被代码完整性策略阻止，RT 8.0 未执行。 |
| ARM64（`arm64`，默认 10.0） | 编译链接 | [Windows x64 主机的跨架构检查](../evaluation/CheckWindowsTargets.ps1)逐目标导出并核对 PE，ARM64 只交叉链接。 |

[旧版 Windows 桌面报告](../evaluation/WindowsLegacy/Audit/Results.md#execution)中的一对包含关闭和开启增量 GC 的两次运行。每组使用 84 个程序，另加一次单处理器 `Exceptions` 对照。五台客机的八组系统与进程组合共通过 **641/680 对**。多核 Server GC 前提、符号链接权限、`Preinitialization` 失败等均单列。独立的 XP Mbed TLS 测试使用主机转发，不代表系统 TLS 能力。

### 应用包

| `--windows-model` | 运行 | 编译链接与限制 |
| --- | --- | --- |
| `uwp` / `uap` | Windows 11 激活了 x86、x64 AppX，含[现代 .NET UWP 原项目](../evaluation/WindowsApps/Projects.md)。[ARM32 来宾](../evaluation/WindowsApps/ArmLab/README.md)还激活了独立 BCL 探针。 | ARM64 和 Mobile 专项目标完成交叉构建。 |
| `store` 8.0 / 8.1 | 两代 x86、x64 AppX 均在 Windows 11 激活。ARM32 测试包在 Windows 10 来宾激活。 | 部分进程在 Main 返回 0 后仍以非零码退出。未证明原版 8.x 或 RT 的包激活与运行。 |
| `phone81` / `phone80` | 仅部分 Phone 8.0 ARM 映像在 Windows 11 的 [WPR 兼容层](../evaluation/WindowsApps/PhoneRunner.md#常规验证)运行。 | x86、ARM32 分别生成 8.1 AppX 或 8.0 XAP。未验证手机安装。Phone 8.0 仅覆盖 Modern Native，不支持 Silverlight、XNA 或手机 CLR。 |

[应用包验收记录](../evaluation/WindowsApps/README.md#已验证范围)区分包激活、托管入口和进程退出。首批 6 个 WindAOT 探针的 Main 均返回 0，其中 5 个进程退出码为 1，详见[窗口退出对照](../evaluation/WindowsApps/WindowClose.md)。[BCL 能力矩阵](WINDOWS-APP-BCL.md)另列 SDK、静态包及无包身份对照的范围。未完成商店认证。

## Linux

`--platform linux` 默认选择 glibc。用 `--linux-libc musl` 或 `--linux-libc bionic` 切换 ABI。应用、运行库、工具链和加载器必须匹配。

| libc | 运行范围 | 证据与限制 |
| --- | --- | --- |
| glibc | 20 个目标各 4 项。x64 在宿主机运行，其余为 QEMU 用户模式。 | [分提交回执](../evaluation/LinuxBclRegression/summary-final.json)合计 80 项通过。`f002ff3` 完成 19 个目标，RISC-V 64 首次失败，`9888b37` 仅重跑该目标的 4 项。 |
| musl（实验） | [18 个目标各 5 项](../evaluation/LinuxMusl/README.md#verified-core-matrix-current-checkpoint)，90/90。x64 使用 Alpine 加载器，交叉目标用 QEMU 用户模式或完整内核客机。 | [旧版 musl 1.2.0](../evaluation/LinuxMusl/legacy120/expanded/README.md)单独验证了 16 个目标，80/80。RISC-V 32 的大文件偏移测试要求内核含相应修复，Linux 6.6.93 失败，6.12.60 通过。 |
| Bionic（实验） | x64 使用 AOSP 宿主 CRT，ARM64、x86、ARM32 使用 QEMU 下的 Bionic 设备用户态。 | [四 ABI 回执](../evaluation/LinuxBionic/README.md#32-bit-tls-fresh-non-bionic-controls-and-final-archive-check)记录核心与加密探针 24/24，TLS 正向用例 96/96。这里验证 Linux 进程，不含 Android Activity 或 APK 安装。 |

- glibc 的常规目标为 `x64`、`x86`、`arm32`、`arm64`、`ppc64`、`ppc64le`。实验目标有 `armv5`、`armv6`、`ppc32`、`mips32`、`mips32le`、`mips64`、`mips64le`、`riscv32`、`riscv64`、`s390x`、`loongarch64`、`sh4`、`sparc64` 和 `loongarch32`。LoongArch32 只验证了社区工具链的 LA32S ILP32D。详见[架构矩阵](LINUX-ARCHITECTURE-MATRIX.md)。
- musl 覆盖上述列表中除 `sparc64` 和 `loongarch32` 外的 18 个目标。大端 PPC64 的 glibc 使用 ELFv1，musl 使用 ELFv2。musl 的 x64、ARM64 和 ARM32 使用官方平台库，其余目标只验证了内置平台库的 invariant 全球化子集。

glibc 的四项为 `RuntimePlatform`、`BclAbi`、`Portability` 和 `LinuxFileTime64`，musl 增加 `UnixLibrary`。[x64 glibc 2.14.1 专项](../evaluation/LinuxGlibc214/README.md)中仅 `Runtime112629` 完整重建，另有既有二进制复测。未验证 2.14.0，**不支持 glibc 2.12**。

## Apple

[构建指南](APPLE.md)列出设备与模拟器的 RID、默认部署版本及 SDK。macOS、iOS、Mac Catalyst、tvOS 可用普通 DLL 或受支持的 .NET 平台项目。visionOS、watchOS 使用普通 DLL 与原生宿主。现代 x64 的运行记录来自 Apple Silicon 翻译执行，未验证 Intel 真机。

| 目标 | 运行 | 编译链接与限制 |
| --- | --- | --- |
| [macOS](../evaluation/Apple/README.md#产品与-abi) | 27.2 上运行 ARM64 与 Rosetta x64。ARM64 另在 [12.5.1 虚拟机](../evaluation/Apple/README.md#macos-monterey)运行。 | 可执行文件、应用包、静态库和动态库均已链接。历史 i386、x64 在 [Mojave 10.14.6 模拟环境](../evaluation/Apple/LEGACY.md#macos-i386-实跑)执行，10.9 仅为部署下限。 |
| [现代 iOS](../evaluation/Apple/README.md#ios-模拟器跨版本复核) | ARM64 模拟器在 iOS 17.0、27.2 运行。x64 模拟器另有[完整 PAL 与原生库测试](../evaluation/Apple/EXPANDED.md#输入和执行)。 | SDK 27.3 的 ARM64 设备 IPA 只完成链接与未签名包检查。 |
| [历史 iOS 实验](../evaluation/Apple/LEGACY.md#ipad-mini-4-真机验证) | 同一台 ARM64 iPad mini 4（iOS 10.0.2）安装 ARMv6、ARMv7 和 ARM64 三个单切片应用，`BclAbi` 两种 GC 模式共 6 次通过。 | ARMv7 经 ld64-305 重链。未在原生 ARMv6、ARMv7 处理器或 iOS 4.0、7.0 上运行。 |
| Mac Catalyst | ARM64、x64 在 macOS 27.2 运行。 | 13.1、14.0 为低部署版本测试，未在对应旧版 macOS 上验证。 |
| tvOS | ARM64 模拟器 27.2、x64 模拟器 26.5。 | ARM64 设备 IPA 和历史 tvOS 9.0 x64 模拟器产物只构建检查。 |
| visionOS | ARM64 模拟器 27.3。 | ARM64 设备仅完成链接与 IPA 检查。不支持 x64。 |
| watchOS | ARM64 模拟器 27.3、x64 模拟器 26.5。 | 设备 `arm64`、`arm64_32`、历史 `armv7k` 和历史 i386 模拟器仅构建检查。`arm64_32` 使用 32 位指针。 |

后四个平台的 [Mach-O 与应用包检查](../evaluation/Apple/EXPANDED.md#原生探针矩阵)和[原生库客户端](../evaluation/Apple/EXPANDED.md#原生库)分别记录。另一次[上游 NativeAOT 回归](../evaluation/Apple/README.md#net-nativeaot-原始回归)中，WindAOT 在 macOS ARM64 通过 10/12，x64 通过 10/13，iOS ARM64 模拟器每版通过 5/6。未通过项涉及 Server GC 前提、CoreLib 私有类型和 x64 文件大小断言。

## Android

[Android 构建指南](ANDROID.md)区分普通 DLL、APK、AAR、窗口宿主和 SDK 项目捕获。默认最低 API 为 24。以下运行记录均注明实际执行的 ABI。

| 入口 | 验证阶段 | 已有结果与边界 |
| --- | --- | --- |
| 默认 Gradle 工程 | 编译链接 | `armeabi-v7a`、`arm64-v8a`、`x86`、`x86_64` 四份 JNI 共享库完成 [NDK 与 ELF 检查](../evaluation/Apple/EXPANDED.md#非-apple-回归)。[APK 验收](../evaluation/AndroidProject/README.md)另查应用资源和 ABI。 |
| `--android-sdk` | 实验，运行 | [API 24 x86_64 模拟器](../evaluation/AndroidSdk/README.md)验证启动、窗口调整、重启及 Java 回调与对象身份。按单一 RID 捕获，[完整 SDK 绑定仍有边界](../evaluation/AndroidSdk/PROJECT.md)。 |
| NDK r16b | 实验，运行 | [七 ABI APK](../evaluation/AndroidHistorical/Gradle/APK.md#recorded-seven-abi-run)在 API 21 模拟器运行 x86、x86_64，在 API 24 模拟器运行 ARMv7、ARM64 及 ARMv7 兼容模式的 `armeabi`。另有 x86 单包在 API 16、19 运行。`mips`、`mips64` 只做 [Bionic 用户态测试](../evaluation/AndroidHistorical/Gradle/DYNAMIC.md)。 |
| `riscv64` | 实验，编译链接和用户态运行 | [NDK r27d 以 API 35 构建 APK 和 AAR](../evaluation/AndroidRiscv64/README.md#verified-scope)，用 QEMU 在 API 37 用户态运行 Bionic、ART 和 JNI 测试。整机模拟器上混合 APK 选用的是 x86_64，未验证 RISC-V 整机安装或 API 35 运行。 |

r16b 不支持窗口宿主、Activity 或 SDK 项目捕获，也不支持 `riscv64`。用户态测试不覆盖 Android 安装、权限及 Activity 生命周期。

## 其他入口

仓库保留上游 dn2cpp 的 [Emscripten / WebAssembly 构建逻辑](../runtime/CMakeLists.txt)。Preview 2 的 [WindAOT 命令行](../src/WindAOT/Arguments.cs)没有独立的 WASM 平台选项。旧版 WASI 用法见 [0.2 系列](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。
