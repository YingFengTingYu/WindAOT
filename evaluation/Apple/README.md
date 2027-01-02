# Apple 后端验证

运行时和 BCL 的最新范围见 [Apple 能力矩阵](../../docs/APPLE-BCL.md)、[完整包验证记录](BclResults.json)及[旧 iOS 托管 BCL 测试](LEGACY.md#旧-ios-的托管-bcl-测试)。旧版目标的实机记录与本轮未签名构建分别列出。

Mac Catalyst、tvOS、visionOS 与 watchOS 的 [13 个目标、原生宿主、Flipside 和复现步骤](EXPANDED.md)单独列出。下表保留既有的 macOS 和 iOS 记录。

环境为 Apple Silicon、macOS 27.2、Xcode 27.3（27C47）、macOS 和 iOS SDK 27.3、.NET SDK 11.0.101 和 CMake 3.31.10。应用使用 C++11 和 WindAOT 自带 GC。下列记录区分 IL 分析、原生编译、最终链接及实际执行。使用 27.3 SDK 的 iOS 设备构建仅做本地未签名检查。历史 SDK 的[真机验证](LEGACY.md#ipad-mini-4-真机验证)另列。

## 产品与 ABI

| RID | 原生编译 | 链接和镜像检查 | 实际运行 |
| --- | --- | --- | --- |
| `osx-arm64` | CLI、.app、静态库、动态库 | Ninja、Xcode、ad hoc 签名 | macOS 27.2，进程、AppKit 窗口和原生宿主通过。macOS 12.5.1 另测 CLI 和 .app |
| `osx-x64` | 同上 | x86_64 Mach-O，常规链接通过 | macOS 27.2，Rosetta 下 `BclAbi` 两种 GC 均通过，Intel 真机未测 |
| `iossimulator-arm64` | .app、静态库、动态库 | Ninja、Xcode、ad hoc 签名 | iOS 17.0 和 27.2，UIKit 安装启动和独立进程通过 |
| `iossimulator-x64` | .app、静态库、动态库 | x86_64 IOSSIMULATOR，常规链接通过 | 未运行 |
| `ios-arm64` | .app、静态库、动态库 | IOS，Ninja 和 Xcode 均生成 IPA，CRC 与 Payload 内容通过 | 未签名、未安装、未连接真机 |

静态库检查另用独立的 clang++ 程序，从最终 `.a` 和 `.rsp` 完成链接。动态库检查导出表、安装名、直接链接和 `dlopen` 两条路径。[宿主](NativeHost.cpp) 首次从两个原生工作线程调用托管代码，核对 Unicode、窄整数和共享状态。待两个线程退出后，在主线程和四个新线程中反复进入托管代码，检查 `SetLastError`、标量和对象线程静态字段、线程身份及强制 GC。初次进入的线程可能早于进程退出，运行时在它退出时注销初次 GC 注册。

打包探针通过 NSBundle 读取资源，同时检查含空格和中文的参数、标准输出与错误流、部署版本、设备族、应用标识和嵌套 plist。iOS 由 Xcode 的 `TARGETED_DEVICE_FAMILY` 或其他生成器的签名前步骤写入设备族。测试分别在初次编译和只修改 plist 后核对仅限 iPhone 的设置。增量构建还会增删、改名和修改资源，随后检查签名和 Xcode 包内的资源摘要。iOS 设备检查还对照 IPA 与构建目录内的程序、资源和清单。

### 复现

从根目录执行。按[构建指南](../../docs/APPLE.md)准备工具和含五个现代 RID 的 BCL。`--pack` 使用锁定包，`--external` 使用单独封装的外部包，按需二选一。`--run` 执行本机 Mac 产物，`--simulator` 使用唯一已启动的 iOS 模拟器，脚本不会启动其他实例。省略这两个参数只构建和检查产物。

```sh
export CMAKE_BUILD_PARALLEL_LEVEL=1 DOTNET_PROCESSOR_COUNT=2
tool="$PWD/artifacts/tool/windaot"
pack="$PWD/artifacts/apple-source-bcl"
probe=evaluation/Apple/check.py

python3 -B evaluation/Apple/check_inputs.py --tool "$tool" --pack "$pack"
python3 -B "$probe" --tool "$tool" --pack "$pack" --rid osx-arm64 --libraries --run
python3 -B "$probe" --tool "$tool" --pack "$pack" --rid osx-x64 --libraries
python3 -B "$probe" --tool "$tool" --pack "$pack" --rid iossimulator-arm64 \
  --xcode --libraries --simulator "$UDID" --report artifacts/simulator.json
python3 -B "$probe" --tool "$tool" --pack "$pack" --rid iossimulator-x64 --libraries
python3 -B "$probe" --tool "$tool" --pack "$pack" --rid ios-arm64 \
  --xcode --min-os 16.1 --libraries --report artifacts/device.json
```

`--sdk` 指定已安装的 SDK 版本。本次以 27.3 明确选择 SDK，另验证了 macOS 15.2 和 iOS 16.1 部署设置。错误的 CMake 架构、SDK 与部署版本会在配置阶段失败。`check_inputs.py` 还会拒绝选错的归档、过高的原生库部署要求及不合规的签名选项。自动与手动签名只核对生成的工程配置，没有访问开发者账户。

### iOS 模拟器跨版本复核

使用 iOS 17.0 和 27.2 的 ARM64 运行时。两个实例依次启动，测试前核对唯一已启动的 UDID。SDK 为 27.3，普通程序部署版本为 15.0。两个系统使用同一批映像，分别以 STW 和增量 GC 执行。启动已安装应用时在测试结束后卸载该应用。

| 输入 | 启动方式 | 两个版本的结果 |
| --- | --- | --- |
| BclAbi、ApplePal | `simctl spawn` | portable CoreLib 配锁定 PAL、同一 CoreLib 配源码重建的外部 PAL，均返回 0 |
| [SharedThreadStatics](../SharedThreadStatics/) | `simctl spawn` | 泛型、线程本地状态和 GC 检查通过 |
| Bundle、[Mobile](../AppleSdk/Mobile/) | 安装和启动 | 控制台参数、NSBundle 资源、UIKit 按钮回调与颜色状态通过 |
| AppleLibrary | 原生宿主 | 静态、动态直链与 `dlopen` 通过。每种方式和 GC 模式各额外启动 6 个进程，每版共 36 个均通过 |
| [References、Embedded](../AppleSdk/EMBEDDED.md) | `simctl spawn` | 静态引用与嵌套动态 Framework 都返回模拟器切片的 52 |
| [AppWithOnDemandResources](../AppleSdk/README.md#未修改的上游程序) | 安装和启动 | 请求标签，成功异步读出资源 |
| MobileSmokeTest | `simctl spawn` | 捕获托管异常并返回 100 |
| [Http](../AppleSdk/README.md#uikit-http-处理器) | 安装启动及无界面入口 | 两种处理器，延迟回环响应，每版 8 次全部通过 |

原生库回归在 iOS 17.0 的第一次实跑复现过 `thread_suspend failed`。宿主的第一个托管调用发生在短命线程，GC 把它登记为初始线程。修复后由该线程的退出清理负责注销这条记录，上表为修复后的结果。这些结果均来自模拟器，不能作为 iOS 设备运行证据。

### macOS Monterey

使用普通 `net11.0`、源码 portable CoreLib 和[按 12.0 重建的外部 PAL](../../tools/Bcl/Apple/README.md)。四个 ARM64 程序均用 macOS SDK 27.3、Ninja Release、`-Wl,-fatal_warnings` 构建。先在开发机执行，再把同一份可执行文件或完整应用包复制到 macOS **12.5.1 (21G83)**。在客机重新校验 Mach-O 文件 SHA-256 和签名后直接执行。下面每项分别设置 `DN2CPP_GC_INCREMENTAL=0` 和 `1`，检查运行时报告的 GC 模式、退出码和输出。

| 程序 | 验证内容 | macOS 27.2 | macOS 12.5.1 |
| --- | --- | --- | --- |
| [BclAbi](../BclAbi/) | LP64、结构布局、向量与字节序 | 两种通过 | 两种通过 |
| [Bundle](Bundle/) | NSBundle、UTF-8 内容、带空格参数和独立的 stdout、stderr | 两种通过 | 两种通过 |
| [Counter](Counter/) | `--check-ui` 创建可见 AppKit 窗口，执行两次按钮操作并在托管主线程更新计数 | 两种通过 | 两种通过 |
| [ApplePal](../ApplePal/) | Unicode、线程、异常、反射、文件时间、排序、时区、DNS、RSA、X.509 及 TLS 1.2 回环 | 两种通过 | 两种通过 |
| ApplePal `--watch` | FileSystemWatcher 的超时及文件事件 | 另见 PAL 回归 | 两种通过 |

使用 [Tart](https://tart.run/quick-start/) 的 macOS ARM64 虚拟机，2 个虚拟 CPU、4 GiB 内存，仅使用主机网络。镜像为 `ghcr.io/cirruslabs/macos-monterey-base@sha256:77a2fbbf0e533200cb6b5585bbc0898e6f7f8aadd0e6e385fd0ea86b0bb2a9b4`。这些结果只覆盖实测的 12.5.1，12.0 是构建参数。测试未使用 Rosetta，也未降低原版平台项目的部署要求。

## .NET NativeAOT 原始回归

输入是 [dotnet/runtime 的固定提交](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests)。脚本先校验整个源码包，再记录每个参与文件的散列。未改动项目源文件、断言和预期退出码。各项目的具体结果、工具版本及源码包 SHA-256 见 [NativeAotResults.json](NativeAotResults.json)。

| 目标 | 编译并链接 | 实际运行 | 退出码 100 |
| --- | --- | --- | --- |
| macOS ARM64，WindAOT portable BCL | 12/12 | 12 | 10/12 |
| macOS ARM64，重建 PAL，部署目标 12.0 | 12/12 | 在 12.5.1 与 27.2 各运行 12 项 | 每版 10/12 |
| macOS ARM64，官方 .NET 11.0.1 NativeAOT 对照 | 12/12 | 12 | 12/12 |
| macOS x64，重建 PAL，部署目标 12.0 | 13/13，另含 `HardwareIntrinsics/X64Baseline` | 13，Rosetta 2 | 10/13 |
| macOS x64，官方 .NET 11.0.1 NativeAOT 对照 | 13/13 | 13，Rosetta 2 | 13/13 |
| iOS ARM64 模拟器，17.0 和 27.2 | 6/6 | 每版 6 | 每版 5/6 |
| iOS x64 模拟器 | 6/6 | 0 | 待测 |
| iOS ARM64 设备 | 6/6 | 0 | 待测 |

主轮设置 `DOTNET_PROCESSOR_COUNT=2`。WindAOT 默认 GC、显式 STW 和增量 GC 的退出码逐项一致。macOS 通过 Baseline、UseSystemResourceKeys、PInvoke、Reflection、Reflection_FromUsage、AttributeTrimming、StackTraceMetadata、StackTraceMetadata_Stripped、DynamicGenerics 和 UnitTests。PInvoke 使用上游配套原生库。iOS 通过 AttributeTrimming、DynamicGenerics、Reflection、StackTraceMetadata 和 UnitTests。另六项在上游项目求值时声明不支持 Apple 移动目标，脚本仅记录排除原因。

- `Exceptions` 在多核环境要求 `GCSettings.IsServerGC`，WindAOT 当前 GC 不提供 Server GC，macOS 两种架构均返回 42。另设 `DOTNET_PROCESSOR_COUNT=1` 单独重跑，未改动的程序在三种模式下均返回 100。对照进程应保留原项目的 `ServerGarbageCollection=true`，避免通过环境变量将其覆盖。两种架构的官方 NativeAOT 双核对照均返回 100。
- `Preinitialization` 在 macOS 两种架构和 iOS ARM64 模拟器上均未通过。程序最后一组 BCL 检查通过反射寻找 NativeAOT CoreLib 私有类型 `ComWrappers+VtableImplementations`。本次使用的 CoreCLR 系 BCL 不包含它。macOS 记录为信号 6，模拟器进程记录为 134。未增加伪造类型或绕过断言。
- `HardwareIntrinsics/X64Baseline` 首先要求程序大小在 1,116,160 到 1,536,000 字节之间。WindAOT 产物为 2,843,088 字节，返回 1，未执行后续 ISA 断言。官方 NativeAOT 产物为 1,423,480 字节并通过后续测试。

在 macOS 27.2 Apple Silicon 主机上，先用 `xcrun lipo -archs` 确认 x64 程序和配套库为 `x86_64` 单切片，`arch -x86_64 /usr/sbin/sysctl -n sysctl.proc_translated` 返回 1。用 [Rosetta 2](https://support.apple.com/zh-cn/102527) 运行这批程序，未在 Intel 真机执行。SDK 使用 ARM64，另用 `--coreclr-host` 选择同一 CPU 架构的 x64 .NET 11.0.1 运行时来加载配套库。CoreCLR 的 JIT 输出仅供诊断，表中官方对照使用 `--nativeaot-control` 生成和执行的独立映像。

在 [Monterey 虚拟机](#macos-monterey) 复核时，先以 `--min-os 12.0` 和[重建的外部包](../../tools/Bcl/Apple/) 构建 12 个程序及 `libPInvokeNative.dylib`。在 27.2 主机运行后，将同一批二进制文件复制到 12.5.1 虚拟机，逐个比对 SHA-256。两端各执行 39 次，包含双核 12 项的 3 种模式和单核 `Exceptions` 的 3 种模式。两版系统各项结果一致，`Preinitialization` 在主机的进程接口报告信号 6，在虚拟机的 shell 下记录为 134。哈希、版本和每项退出状态均保存在 [NativeAotResults.json](NativeAotResults.json)。

iOS 旧系统复核使用 iPhone 15 模拟器和 Apple 的 iOS 17.0 (21A328) 运行时。先核对六个 ARM64 模拟器镜像与 27.2 记录中的 SHA-256，再用 `xcrun simctl spawn "$UDID" "$image"` 逐个执行。设置 `SIMCTL_CHILD_DOTNET_PROCESSOR_COUNT=2`，将 `SIMCTL_CHILD_DN2CPP_GC_INCREMENTAL` 依次留空未设置、设为 0 和 1，18 个进程的退出码全部与 27.2 一致。此处测的是原生进程入口，UIKit 安装启动另测。

以下示例复现一项。`archive` 是上述提交的 GitHub 源码 tar.gz。运行官方对照前，需要在本机 NuGet 缓存准备匹配的 NativeAOT 包。详细命令和返回值由每次输出的 `report.json` 保存。使用新的输出目录。

```sh
runner=evaluation/NativeAotExpanded/check_smoke_current.py
export DOTNET_PROCESSOR_COUNT=2
unset DOTNET_gcServer COMPlus_gcServer
python3 -B "$runner" --archive "$archive" --tool "$tool" --runtime-pack "$pack" \
  --project UnitTests/UnitTests --rid osx-arm64 --nativeaot-control --gc-both \
  --jobs 1 --out artifacts/unit-mac
python3 -B "$runner" --archive "$archive" --tool "$tool" \
  --external-runtime-pack artifacts/pal-mac12 --min-os 12.0 --apple-sdk 27.3 \
  --project PInvoke/PInvoke --rid osx-arm64 --gc-both --jobs 1 --out artifacts/pinvoke-mac12
# dotnet_x64 指向微软 macOS x64 运行时解压目录中的 dotnet。
python3 -B "$runner" --archive "$archive" --tool "$tool" \
  --external-runtime-pack artifacts/pal-mac12-x64 --min-os 12.0 --apple-sdk 27.3 \
  --project PInvoke/PInvoke --rid osx-x64 --coreclr-host "$dotnet_x64" \
  --nativeaot-control --gc-both --jobs 1 --out artifacts/pinvoke-mac12-x64
python3 -B "$runner" --archive "$archive" --tool "$tool" --runtime-pack "$pack" \
  --project UnitTests/UnitTests --rid iossimulator-arm64 --simulator "$UDID" \
  --gc-both --jobs 1 --out artifacts/unit-simulator
python3 -B "$runner" --archive "$archive" --tool "$tool" --runtime-pack "$pack" \
  --project UnitTests/UnitTests --rid ios-arm64 --build-only \
  --jobs 1 --out artifacts/unit-device
```

## BCL 与运行时

- [BCL 构建与锁定](../../tools/Bcl/README.md)覆盖 75 个源码配置和 24 个官方配置。所有源码 CoreLib 的摘要均与锁匹配。对同一个 `BclAbi.dll` 执行 `--check`，64 个源码目标和全部官方目标通过。三个历史 macOS/iOS 目标、两个 visionOS 和六个 watchOS 目标按预期报告纯 IL 包缺少 PAL，另行验证匹配的外部包。现代 Apple 目标验证了自建 portable CoreLib、官方实现和外部封包三条路径。有官方对照的十个 Apple 目标，其 CoreLib 声明均与同 RID 的官方实现匹配。全矩阵有两项 [Linux Bionic 声明差异](../../tools/Bcl/CoreLib/README.md#evidence-and-controls)，与选包和转换检查分开记录。
- [重建 Apple PAL](../../tools/Bcl/Apple/) 用同一份 .NET 源码生成五个目标的原生归档，逐成员核对 CPU、平台和最低版本。macOS 12.0 部署目标的两种 CPU 和 iOS 15.0 的三种 ABI 均通过原生编译与链接。
- [历史 SDK 与基础 PAL](LEGACY.md)覆盖 `ios-armv6`、`ios-arm`（ARMv7）和 `osx-x86` 的 32 位 CoreLib。`BclAbi` 的 ARMv6、ARMv7、ARM64 单切片 UIKit 应用在 [iPad mini 4，iOS 10.0.2](LEGACY.md#ipad-mini-4-真机验证) 各通过两种 GC，实际指针宽度分别为 4、4、8 字节。ARMv7 需注意[链接器对 Thumb 初始化指针的处理](LEGACY.md#armv7-初始化指针)。
- ARMv6 和 i386 的静态库包含生成代码、运行时、自带 GC、编解码库和基础 PAL，分别核验了 123 和 124 个对象。i386 使用 SDK 10.13 和 ld64-305 链接，原生宿主与八个命令行探针已在 [Mojave 10.14.6 的 Intel 模拟环境](LEGACY.md#macos-i386-实跑)中通过两种 GC。ARM64 Mac 对照宿主已用同类基础 PAL 在两种 GC 模式下通过。
- [PAL 测试](../ApplePal/README.md)记录文件、线程、GC、P/Invoke、异常、反射、证书和 TLS 的实际结果。x64 使用微软 GSS 原包时会产生非对齐指针警告，两个 x64 目标使用源码重建包均通过 `-Wl,-fatal_warnings`。文件监听的事件时序、TLS 1.3 默认提供程序及服务端 SNI 的限制也单独记录。
- macOS ARM64 与 iOS 模拟器 ARM64 均运行 HttpCallback 和 HttpLoopback，额外使用 `--portable-http` 通过回环测试。UnixHttpCallback 在 macOS 通过，iOS 的 .NET 套接字实现未启用 AF_UNIX，不能据此声明 iOS 支持 Unix 域套接字。

## 平台应用和其他后端

[平台项目](../AppleSdk/README.md)覆盖原生 AppKit 和 UIKit 应用、Objective-C 回调、GC 后对象存活、静态原生库、[动态 Framework](../AppleSdk/EMBEDDED.md)及原始 dotnet/macios 资源项目。macOS 已运行 AppWithResources，iOS 模拟器已运行 AppWithOnDemandResources 并读出按需资源。原始 dotnet/runtime MobileSmokeTest 在模拟器返回 100。绑定中仍有动态反射调用点，需检查每次导出附带的 `generated/reflection-unrecognized.tsv` 和项目的裁剪警告。

### 现有后端回归

在 macOS ARM64 主机复跑了 [TargetProfiles](../TargetProfiles/)、[RuntimePacks](../RuntimePacks/)（含 `--apple-objects`）、[AndroidRuntime](../AndroidRuntime/) 的主机对照，以及 Windows、Linux 和 Android 的常规 MSBuild 导出。这些检查均通过。目标系统的编译、链接和执行分开记录。

| 目标 | 原生编译和链接 | 检查内容 | 目标系统执行 |
| --- | --- | --- | --- |
| Windows x86、x64、ARM64 | 三者均通过 | LLVM-MinGW、Clang 23.1.8，PE 架构、系统函数导入、版本资源和应用清单 | 未运行 |
| Linux x64、ARM64 | 两者均通过 | Zig 0.14.1，ELF64 架构及动态加载器 | 未运行 |
| Android ARM64、ARMv7、x86、x86_64 | 四种 ABI 均通过 | Android Studio 导出、NDK 编译、JNI 入口和本地未签名 APK | 未运行 |

Windows ARM64 使用 Win32 栈探测。x86 另编译并链接 [WindowsInterop](../WindowsInterop/)，检查了直接导入的 COFF 符号（含 `_GetLastError@0`、`_GetConsoleMode@8`、`_WriteConsoleW@20`）和动态 P/Invoke 使用的 `__stdcall` 函数指针。

Android 使用本机 Unity 工具链中的 NDK 27.2.12479018、API 24、Ninja 和 CMake，分别检查四个 `libwindaot_app.so` 的 ELF 头、JNI 主入口和 `windaot_android_run`。两个 64 位目标的全部 LOAD 段均按 16 KiB 对齐。另用 SDK 36 的 aapt2、javac、D8 和 zipalign 从导出工程组装了未签名测试包，按工程的应用 ID 补入临时清单，核对了启动 Activity、API 24/36、资源、DEX 和四份原生库。未执行 Gradle 构建，工程固定的 NDK 版本为 27.3.13750724。
