# Apple 扩展目标验证

[构建指南](../../docs/APPLE.md)列出 CLI、MSBuild 和 Xcode 的参数。[PAL 构建说明](../../tools/Bcl/Apple/README.md)给出各 RID 的封装命令。以下结果来自 Apple Silicon Mac、macOS 27.2、Xcode 27.3、.NET SDK 11.0.101 和锁定的 .NET 11.0.1 源码。历史 SDK 单独列出。

## 原生探针矩阵

`SDK` 是编译和链接使用的版本。`默认` 是未指定 `--min-os` 时的部署目标。`已链接下限` 是本轮实际检查过的最低 Mach-O 部署版本。只有最后一列记录执行。各设备行的 IPA 均做了未配置签名身份的包检查，未安装到物理设备。模拟器与桌面运行均包含两种 GC。架构为 x64 的运行结果来自翻译执行。

| RID | CPU 与数据模型 | Mach-O 平台 | SDK | 默认 | 已链接下限 | 编译、链接、包检查 | 实际执行环境 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| `maccatalyst-x64` | x86_64 LP64 | 6 | macOS 27.3 | 17.0 | 13.1 | .app 通过 | macOS 27.2，Rosetta |
| `maccatalyst-arm64` | arm64 LP64 | 6 | macOS 27.3 | 17.0 | 14.0 | .app 通过 | macOS 27.2 |
| `tvos-arm64` | arm64 LP64 | 3 | 27.3 / 9.2 | 15.0 | 15.0 / 9.0 | .app 与 IPA 通过 | 未运行 |
| `tvossimulator-arm64` | arm64 LP64 | 8 | 27.3 | 15.0 | 15.0 | .app 通过 | tvOS 27.2 |
| `tvossimulator-x64` | x86_64 LP64 | 8 | 27.3 / 9.2 | 15.0 | 15.0 / 9.0 | .app 通过 | SDK 27.3 产物在 tvOS 26.5 通用模拟器运行 |
| `visionos-arm64` | arm64 LP64 | 11 | 27.3 | 1.0 | 1.0 | .app 与 IPA 通过 | 未运行 |
| `visionossimulator-arm64` | arm64 LP64 | 12 | 27.3 | 1.0 | 1.0 | .app 通过 | visionOS 27.3 |
| `watchos-armv7k` | ARMv7k ILP32 | 4 | 2.2 | 8.0 | 2.0 | WatchKit .app、.appex 与 IPA 通过 | 未运行 |
| `watchos-arm64_32` | AArch64 ILP32 | 4 | 27.3 | 9.0 | 9.0 | .app 与 IPA 通过 | 未运行 |
| `watchos-arm64` | AArch64 LP64 | 4 | 27.3 | 26.0 | 26.0 | .app 与 IPA 通过 | 未运行 |
| `watchossimulator-x86` | i386 ILP32 | 9 | 2.2 | 2.0 | 2.0 | WatchKit .app 与 .appex 通过 | 未运行 |
| `watchossimulator-x64` | x86_64 LP64 | 9 | 27.3 | 9.0 | 9.0 | .app 通过 | watchOS 26.5 通用模拟器 |
| `watchossimulator-arm64` | arm64 LP64 | 9 | 27.3 | 9.0 | 9.0 | .app 通过 | watchOS 27.3 |

- Mac Catalyst 从 macOS SDK 选 `iosmac` 变体。该 SDK 将 13.1、14.0、17.0 分别映射为 macOS 10.15、11.0、14.0。13.1 和 14.0 的测试使用自建 PAL，直接托管入口和默认 UIKit 宿主都在这台 Mac 上通过两种 GC。17.0 另测了官方 TFM。低部署目标的链接成功不能证明老系统提供程序所需的每一个符号。
- SDK 27.3 的 `SupportedTargets` 规定 tvOS 最低 15.0、visionOS 最低 1.0、watchOS 最低 9.0。较早 ABI 可以配合其他 Xcode、SDK 和 PAL。另用 Clang 单独编译最小 C 目标文件，tvOS arm64 模拟器可写入 14.0，watchOS arm64_32 可写入 5.0，watchOS arm64 模拟器可写入 7.0。这三组只验证了目标文件，未验证低版本应用链接。当前工具链将 watchOS 设备 arm64 的最低版本提升至 26.0，导出前据此拒绝更低的值。
- Apple Watch 的 `arm64_32` 进程报告 `Architecture.Arm64`，CoreLib 同时设置 `TARGET_ARM64` 和 `TARGET_32BIT`。应用是 32 位 Mach-O，CPU 类型 `0x0200000c`、子型 1，指针、`nint`、`CLong` 和 `NFloat` 均占 4 字节。LP64 arm64 的类型为 `0x0100000c`。armv7k 的类型为 12、子型 12。真机与模拟器按平台号区分，老格式 `LC_VERSION_MIN_*` 另按 CPU 区分 Intel 模拟器。归档的每个成员均参与检查。
- [早期 SDK 测试](LEGACY.md#tvos-9-和-watchos-2)使用 Xcode 7.3.1 的 SDK、精简 PAL 和固定区域性。armv7k 的默认值适用于支持该 CPU 的早期工具链。实际测试将其覆盖为 2.0。历史链接不代表现代 Xcode 仍能安装这些应用。watchOS 早期宿主需要配套项目及分别签名的 WatchKit App 和扩展。对照 [Apple 的单目标迁移说明](https://developer.apple.com/documentation/watchos-apps/migrating-to-a-single-target-watchos-app)及 [64 位架构要求](https://developer.apple.com/news/?id=zt8rydnt)。

## 输入和执行

[Probe](Probe/) 是普通 `net11.0`。它通过 P/Invoke 读取原生平台号、字长、实际 GC 模式与 NSBundle 资源，检查异常过滤器和 finally、泛型与反射调用、临时文件和 TCP 回环。三个工作线程同步开始，各自分配对象并主动回收四次，验证每个线程及主线程的线程静态引用。UIKit、SwiftUI 或 WatchKit 拥有事件循环，托管入口只启动一次。模拟器测试要求入口返回 0 并核对所有成功标志。

同一份 `Probe.dll` 覆盖了 22 组构建，包括 16 个现代目标、4 组历史 SDK 和 2 组 Catalyst 低部署目标。13 组在 Mac 或官方模拟器运行了两种 GC，7 组完成了设备 IPA 检查。另 2 组是历史 tvOS 9.0 x64 和 watchOS 2.0 i386 模拟器产物，仅做编译、链接和包检查。每份镜像都独立核对 CPU、Mach-O 平台、最低版本、SDK 和资源。

同一份 [ApplePal.dll](../ApplePal/) 使用完整 PAL 链接了 16 个目标。macOS、Catalyst、iOS 模拟器、tvOS 模拟器、watchOS 模拟器各运行 arm64 和 x64，visionOS 模拟器运行 arm64。11 个目标都通过了两种 GC。iOS、tvOS、visionOS 设备 arm64 和 watchOS 设备 arm64_32、arm64 仅完成链接和未配置签名身份的 IPA 检查。其中 arm64_32 使用 Xcode 生成器。早期 SDK 的精简 PAL 不包含此探针的所有依赖。

实跑覆盖本地库加载、线程优先级、文件时间戳、Unicode、区域性、DNS、证书信任、TLS 1.2 和本地 HttpClient。证书和服务器仅用于回环测试。未验证公网连接或设备网络权限。watchOS 与 tvOS 的 SDK 无 GSS.framework，可共享不依赖该框架的纯托管网络 IL。两者分别使用自己的 CoreLib 和本平台 PAL。

watchOS 的 SDK 限制 Mach 线程挂起和寄存器读取。内置 GC 在 watchOS 上采用 pthread 信号暂停，使用 SIGUSR1、SIGUSR2 和无锁原子确认。原生宿主将托管入口放在自己创建的线程，避免系统工作队列对信号的限制。自定义宿主应保留这两个信号并使用可被暂停的线程。其他 Apple 目标保留原收集路径。

watchOS 模拟器另做了重复启动测试。arm64 和 x64 各运行 8 轮，每轮分别启动暂停式和增量式 GC 的新进程。32 次均完成多线程回收、线程静态引用、异常与其余探针断言，入口返回 0。此项覆盖模拟器的 LP64 进程，设备 ILP32 仍需真机执行。

## 复现探针

准备好[完整源码包](../../tools/Bcl/README.md#apple-平台与-portable-bcl)后，`pack` 指向该目录。`vision`、`watch`、`watch64` 分别指向[按 RID 封装的外部包](../../tools/Bcl/Apple/README.md#mac-catalysttvosvisionos-与-watchos)。示例从仓库根目录运行。需要旧 SDK 时见[历史命令](LEGACY.md#tvos-9-和-watchos-2)。

```sh
export CMAKE_BUILD_PARALLEL_LEVEL=1 DOTNET_PROCESSOR_COUNT=2
dotnet build src/WindAOT -c Release -o artifacts/tool -m:1
tool="$PWD/artifacts/tool/windaot"
check=evaluation/Apple/check_probe.py
mkdir -p artifacts/proof
python3 -B "$check" --tool "$tool" --pack "$pack" --rid maccatalyst-arm64 \
  --run --msbuild --report artifacts/proof/catalyst.json
python3 -B "$check" --tool "$tool" --pack "$pack" --rid tvossimulator-arm64 \
  --run --report artifacts/proof/tv-sim.json
python3 -B "$check" --tool "$tool" --pack "$pack" --rid tvos-arm64 \
  --xcode --report artifacts/proof/tv-device.json
python3 -B "$check" --tool "$tool" --external "$vision" --rid visionossimulator-arm64 \
  --run --report artifacts/proof/vision-sim.json
python3 -B "$check" --tool "$tool" --external "$vision" --rid visionos-arm64 \
  --xcode --report artifacts/proof/vision-device.json
python3 -B "$check" --tool "$tool" --external "$watch" --rid watchossimulator-arm64 \
  --run --report artifacts/proof/watch-sim.json
python3 -B "$check" --tool "$tool" --external "$watch" --rid watchos-arm64_32 \
  --msbuild --report artifacts/proof/watch-ilp32.json
python3 -B "$check" --tool "$tool" --external "$watch64" --rid watchos-arm64 \
  --report artifacts/proof/watch-lp64.json
# watch 包同时包含 watchos-armv7k 和 watchos-arm64_32 时，额外验证两种宿主的 plist
python3 -B evaluation/Apple/check_inputs.py --tool "$tool" --pack "$pack" --watch-pack "$watch"
dotnet run --project evaluation/TargetProfiles -c Release
python3 -B evaluation/Apple/test_simulator.py
dotnet run --project evaluation/RuntimePacks -c Release -- --apple-objects
dotnet run --project evaluation/RuntimePacks -c Release -- --apple "$pack"
```

x64 可直接更换对应的 RID，需安装支持 x86_64 的模拟器运行时。用 `xcrun simctl list runtimes --json` 检查 `supportedArchitectures`。如果使用 Apple Silicon，还要有 Rosetta。`--run` 在启动模拟器前会检查当前无模拟器运行，只在安装和执行时临时启动一台，结束时关闭并删除。同一工作树中的探针、SDK 应用和原生客户端共用启动锁，防止并行运行的脚本同时通过空闲检查。`test_simulator.py` 在不启动设备的情况下检查竞争、遇到已有设备时拒绝启动，以及中断后的清理。

也可以只编译一次托管输入，向每个 CLI 测试传入相同的 `--assembly`。例如，下面两个命令分别生成 watchOS 的 ILP32 与 LP64 设备包。使用完整 PAL 的独立测试见 [ApplePal](../ApplePal/README.md#扩展平台)。

```sh
dotnet build evaluation/Apple/Probe -c Release -m:1 -o artifacts/probe-input
python3 -B "$check" --tool "$tool" --external "$watch" --rid watchos-arm64_32 \
  --assembly artifacts/probe-input/Probe.dll --xcode --report artifacts/proof/ilp32.json \
  --save-ipa artifacts/proof/ilp32.ipa
python3 -B "$check" --tool "$tool" --external "$watch64" --rid watchos-arm64 \
  --assembly artifacts/probe-input/Probe.dll --report artifacts/proof/lp64.json \
  --save-ipa artifacts/proof/lp64.ipa
python3 -B "$check" --tool "$tool" --external "$watch" --rid watchossimulator-arm64 \
  --assembly artifacts/probe-input/Probe.dll --run --repeat 8 --report artifacts/proof/repeat.json
```

`--report` 记录实际 Mach-O 文件头中的魔数、CPU 类型、子类型和位宽，另记镜像、CoreLib、PAL 和设备 IPA 的 SHA-256。CLI 路径还记录输入程序集摘要。执行日志放在相邻的 `.logs` 目录。设备只接受构建与检查。可用 `--save-ipa` 保留通过检查的 IPA。脚本会再核对副本的 SHA-256，然后删除临时工程。设备样例要求签名设置为 `off`，包内不能有描述文件和签名资源目录。链接器自动添加的临时签名不代表具有开发或分发身份。

`--repeat` 默认为 1。指定多轮时只安装一次应用，每轮在 `round-01`、`round-02` 等子目录分别保存两种 GC 的启动日志。已构建的应用也可以直接交给 [run_app.py](run_app.py)，使用相同的 `--repeat` 参数。

## 原生库

用 [AppleLibrary](Library/) 和 [C++ 客户端](NativeHost.cpp) 检查 `static`、`dylib`，包括替换依赖归档后重新打包、导出符号、直接链接以及 `dlopen`。测试让 `__Internal` 和具名的 `Platform!ApplePlatform` 同时使用同一份 `libPlatform.a`，检查静态客户端的响应文件没有多余的 `-lPlatform`。运行客户端时还检查回调、并发 Join 以及原生线程重复进入托管代码后的线程静态状态。

```sh
lib=evaluation/Apple/check.py
python3 -B "$lib" --libraries-only --tool "$tool" --pack "$pack" \
  --rid maccatalyst-arm64 --run
python3 -B "$lib" --libraries-only --tool "$tool" --pack "$pack" \
  --rid tvossimulator-arm64 --simulator auto
python3 -B "$lib" --libraries-only --tool "$tool" --external "$vision" \
  --rid visionossimulator-arm64 --simulator auto
python3 -B "$lib" --libraries-only --tool "$tool" --external "$watch" \
  --rid watchossimulator-arm64 --simulator auto
python3 -B "$lib" --libraries-only --tool "$tool" --external "$watch" \
  --rid watchos-arm64_32
```

macOS、Mac Catalyst、iOS 模拟器、tvOS 模拟器和 watchOS 模拟器的 arm64、x64，以及 visionOS 模拟器的 arm64 均运行了三个客户端。模拟器使用 `simctl spawn`，每个目标的客户端共用同一台临时设备，退出后立即关机并删除。iOS、tvOS 和 visionOS 真机 arm64、watchOS 真机 arm64 和 arm64_32 的三个客户端仅做编译、链接和镜像检查。

## 官方平台项目与绑定

[静态引用](../AppleSdk/README.md#多目标项目与静态原生库)在同一份 XCFramework 中放入相同 CPU、符号相同而返回值不同的切片。逐字节校验 macios 的选择，同时核对强制加载、弱链接、反射保留项及权限。Catalyst ARM64 返回 54，tvOS ARM64 模拟器返回 55。tvOS 设备目标完成 Xcode 链接和签名状态检查。

[动态 Framework 测试](../AppleSdk/EMBEDDED.md)使用独立 Objective-C 绑定项目。应用直接调用 Origin，再通过 Relay 调用 Origin 并从 Relay 自身读取资源。两次构建之间只删 Origin 的同名资源，验证变更、签名和设备 IPA。Catalyst 与 tvOS 模拟器各在 arm64 和 x64 执行。Catalyst 还分别用 Ninja 和 Xcode 检查版本化 Framework，验证本地临时签名的应用能实际装载动态库。tvOS 设备目标已链接并检查 IPA。macOS 库替换 Catalyst 库、tvOS 设备和模拟器库互换均被拒绝。

作为对照，macOS arm64 和 iOS arm64 模拟器对静态、动态两种输入分别返回 53 和 52。iOS arm64 的设备项目均完成 Xcode 链接和未配置身份的包检查。没有使用开发或分发证书。Catalyst 嵌入库的本地临时签名与团队身份采用不同的 [Xcode 构建设置](../../docs/APPLE.md#原生依赖资源与签名)。

[UIKit HTTP 处理器](../AppleSdk/README.md#uikit-http-处理器)在 Mac Catalyst、tvOS 模拟器和 iOS 模拟器的 arm64 环境各完成 8 次请求。默认 `NSUrlSessionHandler` 与显式选用的 `SocketsHttpHandler` 均覆盖 UIKit 与无界面入口、两种 GC，逐次核对响应、线程与请求次数。Catalyst 无界面入口经 Launch Services 启动。

## Flipside

[平台项目脚本](../AppleSdk/check_flipside.py)从两个仓库的 `origin/main` 取得干净快照，具体命令见[平台项目验证](../AppleSdk/README.md#flipside)。本轮使用 FlipsideReloaded `a8558c2d6b82c3c19f2bf5f81c88f91c166871ec`、WindEngine `fc44198113c07b340e78d082679ccf8fe3e2f2dc`。上游缺少这两个平台的游戏启动项目。脚本在临时目录复用游戏的 iOS 入口，接入 WindEngine 对应的平台委托、资源构建与回放开关。游戏逻辑与回放代码未更改。

| 产物 | 实际运行环境 | 结果 |
| --- | --- | --- |
| `maccatalyst-arm64` | macOS 27.2 | Metal 回放通过 |
| `maccatalyst-x64` | macOS 27.2，Rosetta | Metal 回放通过 |
| `tvossimulator-arm64` | tvOS 27.2，Apple TV 4K 模拟器 | Metal 回放通过 |
| `tvossimulator-x64` | tvOS 26.5，Apple TV 4K 通用模拟器 | Metal 回放通过 |
| `tvos-arm64` | 未执行 | 已编译、链接，检查了未配置签名身份的 IPA |

四次实跑均进入双人分屏，2660 帧后玩家 0 获胜，分数 1331，校验值 `239D3D68`，随后回到标题画面。GPU 效果计数非零，软件回退次数 0。五份产物中的三个资源包总共 32,680,807 字节，内容相同，均与各自的 SHA-256 文件名匹配。visionOS 和 watchOS 仅运行原生宿主和探针。

## 兼容性检查

- macOS arm64、Rosetta x64、iOS 27.2 arm64 和 iOS 26.5 x64 模拟器通过两种 GC。iOS x64 由 MSBuild 导出，在通用模拟器的 iPhone 17 Pro 机型上运行。iOS arm64 设备应用通过 Xcode 链接和 IPA 检查。AppKit、iOS UIKit、Catalyst UIKit 和 tvOS UIKit 的原生回调与资源读取通过，tvOS 设备项目另做了 IPA 检查。
- 多目标 [AppleUI](../AppleSdk/AppleUI/) 项目在 arm64 上使用 `dotnet msbuild -t:WindAOT`，在 x64 上使用 `--apple-sdk-project`。Mac Catalyst 与 tvOS 模拟器的四个进程都从 `AppContext` 读取原项目写入的官方 TFM 和 RID，核对实际进程 RID，并取得 `Palette selected Tide` 回调。tvOS 真机项目完成 Xcode 导出和 IPA 校验。
- 重新编译 75 份 CoreLib，再单独重建 21 个 Apple 目标。原始 IL、链接后 DLL 和审计摘要均可复现。48 个依赖包重新审计后，候选版本锁与仓库文件逐字节一致。10 个 Apple 官方对照全部匹配。全矩阵官方声明匹配 22/24，两项 Linux Bionic 差异与[既有记录](../../tools/Bcl/CoreLib/README.md#evidence-and-controls)一致，对应 Linux 对照均匹配。
- 同一份 `BclAbi.dll` 的静态转换中，64 个源码目标和全部 24 个官方目标通过。其余 11 个源码目标在缺少原生 PAL 时按预期拒绝。visionOS 和 watchOS 补齐外部 PAL 后的 8 个目标全部通过。另以 20 组真实 Mach-O 对象做反向检查，覆盖相同 CPU 的不同平台及同一平台的不同 ABI。
- 对照起始提交 `d4f66e38`，重建的 62 份原有 CoreLib 的 SHA-256、原有依赖清单和 IL 层均未改变。跟进 `main` 至 `effe6490` 的过程中，在 Catalyst arm64 上运行了 [MemoryMappedFileModes](../BclTests/MemoryMappedFileModes/)、[CultureIetfTag](../BclTests/CultureIetfTag/)、[WaitAllEnumerable](../BclTests/WaitAllEnumerable/)、[FrameworkTypeAttributes](../BclTests/FrameworkTypeAttributes/)、[TypeSerializable](../BclTests/TypeSerializable/) 和 [TypeGenericVirtual](../BclTests/TypeGenericVirtual/)。六项输出都与 .NET 宿主和仓库基准逐字节相同。
- 合入 `531fcc28` 后，[AppContextActivitySwitch](../AppContextActivitySwitch/) 和 [AppContextRuntimeProperties](../AppContextRuntimeProperties/) 均用普通 `net11.0` 程序集和 `--apple-entry managed` 验证。Catalyst arm64 直接执行包内程序，tvOS 27.2 arm64 模拟器通过 `simctl spawn` 运行原生进程。开关覆盖、Activity 默认格式、模块初始化器读取中文键值、数组、嵌套对象和空值的输出均与 .NET 宿主逐字节相同。
- 合入 `a05a7052` 后，[TaskWaitAllArray](../TaskWaitAllArray/) 使用同一份普通程序集在 Catalyst arm64 和 tvOS 27.2 arm64 模拟器运行。超时、取消、异常聚合、空数组及任务完成结果共 18 行，均与 .NET 宿主逐字节相同。
- 合入 `cb835b94` 后，[UnmanagedCallbackReachability](../UnmanagedCallbackReachability/) 在相同的两个 arm64 目标都输出 `Used=42`，生成代码保留了 `wind_test_named_export`。另以自建 `libWindAppleExtra.a` 验证 `__Internal` 与具名导入可共用同一归档。Catalyst 运行通过，watchOS arm64_32 完成两处符号检查和 IPA 检查。将同名的 tvOS 模拟器 arm64 归档用于 Catalyst arm64 时，导出被拒绝。
- [既有 Apple 低版本路径](LEGACY.md)另测了 macOS 12.0 arm64 静态库和原生宿主，实际运行两种 GC。macOS 10.9 i386 用 SDK 10.13 完成链接，iOS 7.0 armv7 和 arm64 用 SDK 9.3 完成应用及 IPA 检查。这三组没有执行。

### 非 Apple 回归

| 平台 | 产物与范围 | 实际执行 |
| --- | --- | --- |
| Linux arm64、x64 | 同一份 [BclAbi](../BclAbi/) 使用 Zig 0.14.1 的 glibc 2.28 目标交叉链接，检查 ELF 架构、依赖和版本化符号 | 两者均输出 `PASS BCL ABI`。使用 Apple Virtualization 的 Debian arm64 临时虚拟机，x64 经 Linux Rosetta 执行 |
| Windows x86、x64、arm64 | 同一份 BclAbi 在临时导出副本中用 llvm-mingw UCRT 交叉链接，核对 PE 机器类型、位宽、导入和子系统版本。x86 和 x64 为 6.1，arm64 为 10.0 | 没有运行。Mac 上没有 MSVC，交叉编译只在副本中替换了部署参数脚本，未覆盖正式 MSVC 构建 |
| Android armeabi-v7a、arm64-v8a、x86、x86_64 | [AndroidRuntime](../AndroidRuntime/) 使用 NDK r27c、API 24 编译及链接四份 JNI 共享库，核对 ELF、JNI 入口和导出。64 位库的 LOAD 段对齐均至少 16 KiB | 没有在 Android 上安装或运行 |

Linux x64 的 Zig 编译命令另外传入 `-mevex512` 以编译带独立目标属性的指令集函数。没有全局开启 AVX、AVX2 或 AVX512F。以上交叉编译设置仅用于本机回归，未改变产品默认配置。可用 [check_native.py](../RuntimePacks/check_native.py) 的 `--inspect-only` 检查二进制，或传入 `--runner` 核对真实输出。
