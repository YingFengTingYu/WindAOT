# Apple 工作负载与原生回调验证

`Desk` 是 `net11.0-macos` AppKit 窗口，`Mobile` 是 `net11.0-ios` UIKit 场景。[AppleUI](AppleUI/) 通过 `net11.0-maccatalyst` 和 `net11.0-tvos` 复用 Mobile 的 UIKit 源码。三个项目均使用系统控件切换配色。应用从 `NSBundle` 读取随包分发的 `Palette.txt`，在完整 GC 后检查同一对象的跟踪内存和句柄，再向按钮发送原生操作。首次回调打印 `Palette selected Tide` 并更新界面。三个项目都只依赖标准 .NET 11 平台工作负载。

`AppleUI` 的项目文件用 `RuntimeHostConfigurationOption` 传递已求值的 `$(TargetFramework)/$(RuntimeIdentifier)`。进入 UIKit 前，应用分别打印从 `AppContext` 读取的值和 `RuntimeInformation.RuntimeIdentifier`。执行测试时，脚本核对两者与请求的 TFM、RID 一致，再结合按钮回调验证原项目的配置和运行时选择。

`Tracker` 使用普通 `net11.0` 入口和原生 C++ 回调。它检查原生引用是否阻止回收、终结器入队通知、消息发送重定向、待处理异常和反向 P/Invoke 异常传播。后者同时覆盖函数指针和委托。测试还将同一句柄的目标清空并改为另一个对象，确认旧对象能够终结，新对象在原生端持有引用时继续存活，再清空后也能终结。运行时分别使用 STW 和增量 GC。

## 绑定与运行时的边界

1. [macios 的 MSBuild 目标](https://github.com/dotnet/macios/blob/34b3b25d471c22f2a62c36ec0971b021d0a0e000/dotnet/targets/Xamarin.Shared.Sdk.targets) 负责求值项目、选择注册器和生成平台资源。[WindAOT 的导出目标](../../src/WindAOT/templates/AppleSdk.targets) 收集这些结果，交给 CMake 编译和链接。更新工作负载后，先用下列上游项目核对生成物。
2. [macios 的 ObjCRuntime](https://github.com/dotnet/macios/blob/34b3b25d471c22f2a62c36ec0971b021d0a0e000/src/ObjCRuntime/Runtime.CoreCLR.cs) 注册消息发送和对象跟踪回调，负责解释跟踪内存。针对同一托管对象反复创建跟踪句柄时，内存地址需保持一致。
3. [NativeAOT 的 ObjectiveCMarshal](https://github.com/dotnet/runtime/blob/deae2e32bf0e018e09d64597b7c59b62b73bb3ce/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/InteropServices/ObjectiveCMarshal.NativeAot.cs) 定义消息回调和线程上的待处理异常语义。[WindAOT 的实现](../../runtime/core/dn2cpp_objc_marshal.inc) 将这些操作接入自带 GC，在停止线程前协调原生引用计数，按回调结果保活对象，终结器入队时通知绑定层。

## 运行

在安装了对应 .NET 工作负载、Xcode、Ninja 和 CMake 的 Mac 上，从仓库根目录运行下列命令。把包路径改成要验证的已锁定实现包。也可用 `--tool` 选择已构建的 WindAOT。

```sh
dotnet build src/WindAOT -c Release -m:1
python3 evaluation/AppleSdk/check.py tracker --pack artifacts/apple-bcl --run
python3 evaluation/AppleSdk/check.py tracker-simulator --pack artifacts/apple-bcl --simulator "$UDID"
python3 evaluation/AppleSdk/check.py tracker-device --pack artifacts/apple-bcl
python3 evaluation/AppleSdk/check.py macos --pack artifacts/apple-bcl --run
python3 evaluation/AppleSdk/check.py macos --pack artifacts/apple-source-bcl --xcode --run
python3 evaluation/AppleSdk/check.py simulator --pack artifacts/apple-bcl --xcode --simulator "$UDID"
python3 evaluation/AppleSdk/check.py simulator --pack artifacts/apple-bcl --arch x64
python3 evaluation/AppleSdk/check.py device --pack artifacts/apple-bcl
python3 evaluation/AppleSdk/check.py maccatalyst --pack artifacts/apple-source-bcl --xcode --run
python3 evaluation/AppleSdk/check.py tvos-simulator --pack artifacts/apple-source-bcl --simulator auto
python3 evaluation/AppleSdk/check.py tvos-device --pack artifacts/apple-source-bcl --xcode
python3 evaluation/AppleSdk/check.py maccatalyst --pack artifacts/apple-source-bcl --msbuild \
  --sdk "$(xcrun --sdk macosx --show-sdk-version)" --xcode --run
python3 evaluation/AppleSdk/check.py tvos-simulator --pack artifacts/apple-source-bcl --msbuild \
  --sdk "$(xcrun --sdk appletvsimulator --show-sdk-version)" --simulator auto
```

默认只构建。设置 `CMAKE_BUILD_PARALLEL_LEVEL=1` 可串行编译。使用 `--run` 时，macOS 或 Catalyst 窗口会在收到按钮回调后关闭。`check.py --simulator auto` 在构建和检查结束后启动一台临时 iOS 或 tvOS 模拟器，结束时立刻关闭并删除。已有模拟器在运行时会停止。也可用 `--simulator <UDID>` 测试唯一已启动的对应平台模拟器，传入的设备由调用者管理。如果同一标识的应用已经存在，脚本会在安装前停止。脚本最后移除自己安装的测试应用和临时构建目录。设备路径仅检查未签名 IPA 及其资源，真机运行需要有效的签名和描述文件。

普通调用从命令行传入原项目、TFM 和目标。`--msbuild` 从同一项目执行 `WindAOT` 目标，由随工具发布的 `WindAOT.targets` 从 `TargetFramework` 和 `RuntimeIdentifier` 推导平台与 ABI。`--sdk` 可以显式选择 SDK 版本，Mac Catalyst 使用 macOS SDK 版本。两条路径都检查应用资源和绑定回调。Tracker 为普通 `net11.0`，不使用本脚本的 `--msbuild` 选项。

## Flipside

[check_flipside.py](check_flipside.py) 先分别执行 `git fetch origin main`，按两边的远端提交将源码导出到新的 `--work` 目录，并写入 `revisions.json`。该流程不会切换源仓库分支，也不使用工作区的未提交改动。构建需要受信任的 FlipsideReloaded 和 WindEngine 本地仓库、游戏依赖的 .NET 10、.NET 11 以及匹配的官方 Catalyst 和 tvOS 工作负载。

脚本在快照内沿用游戏的 iOS 启动代码，选择相应的 WindEngine 平台委托。游戏库仍使用自己的 TFM，平台入口和对应的引擎宿主使用官方 .NET 11 平台 TFM。引擎与打包工具从源码构建，启用游戏已有的 `FlipsideSwitchReplay`，用原有 MSBuild 资源目标和真实赛道进行双人回放。无需制作或推送临时 NuGet 包。

```sh
args=(--game ../FlipsideReloaded --engine ../WindEngine --jobs 1
      --tool "$PWD/artifacts/tool/windaot" --pack "$PWD/artifacts/apple-source-bcl")
python3 -B evaluation/AppleSdk/check_flipside.py "${args[@]}" \
  --work artifacts/game-run --rid maccatalyst-arm64 --rid tvossimulator-arm64 --run
python3 -B evaluation/AppleSdk/check_flipside.py "${args[@]}" \
  --work artifacts/game-device --rid tvos-arm64
```

可将 `--rid` 换为 `maccatalyst-x64` 或 `tvossimulator-x64`。`--sdk` 选择 SDK 版本，`--generator Xcode` 切换生成器。每次调用使用新目录。模拟器只在执行阶段启动一台，退出时关闭并移除。每个已构建的应用都会检查 Mach-O、资源摘要和包结构。加上 `--run` 还会检查 Metal 驱动、双人分屏、GPU 效果、软件回退计数和比赛结算值，最后确认回到标题界面。中途截图、控制台输出和结果在工作目录下的 `evidence`。设备路径只检查未配置签名身份的 IPA。[本轮提交与结果](../Apple/EXPANDED.md#flipside)。

## UIKit HTTP 处理器

[Http](Http/) 通过普通 `HttpClient` 异步读取本机回环服务器的 UTF-8 响应。一次沿用 macios 的默认 `NSUrlSessionHandler`，另一次设置 `UseNativeHttpHandler=false` 使用 `SocketsHttpHandler`。脚本同时确认与 SDK 冲突的 `--feature` 会被拒绝，`Trim="false"` 的自定义开关只在运行时通过 `AppContext` 读取。

`Microsoft.NET.ILLink.targets` 从需要裁剪的配置取得 `_TrimmerFeatureSettings`，`Microsoft.NETCore.Native.targets` 把这组布尔值传给原生编译器。已裁剪的绑定和自建 portable BCL 必须按同一组开关解析功能分支，否则可能引用绑定中已删除的方法。HTTP 的默认值和实现选择由 [macios](https://github.com/dotnet/macios/blob/34b3b25d471c22f2a62c36ec0971b021d0a0e000/dotnet/targets/Xamarin.Shared.Sdk.targets) 决定。

```sh
python3 -B evaluation/AppleSdk/check_http.py --tool artifacts/tool/windaot \
  --pack artifacts/apple-source-bcl --simulator auto
python3 -B evaluation/AppleSdk/check_http.py --tool artifacts/tool/windaot \
  --pack artifacts/apple-source-bcl --platform maccatalyst --run
python3 -B evaluation/AppleSdk/check_http.py --tool artifacts/tool/windaot \
  --pack artifacts/apple-source-bcl --platform tvos --simulator auto
```

省略 `--simulator` 和 `--run` 时只导出、编译、链接并校验清单和签名。默认为 iOS 和 arm64。其他平台在临时目录沿用原始 C# 文件，调整项目 TFM、部署版本和设备清单。执行时分别测试两种 GC。模拟器先运行 UIKit 程序，再用 `simctl spawn` 运行同一映像的无界面入口。可用 `--simulator auto` 临时启动一台设备，也可传入唯一已启动设备的 UDID。服务只监听 `127.0.0.1` 的临时端口，每次运行必须恰好请求一次 `/probe`。

Mac Catalyst 的无界面入口用 `open -n -g -j -W` 通过 Launch Services 启动，核对实际应用的成功标志和服务端请求数。此次在 macOS 27.2 直接执行包内二进制文件时，默认 NSURLSession 请求在发出前超时。采样中 CFNetwork 打开缓存时正在等待 RunningBoard 的连接。纯 Objective-C 对照也能复现。通过 Launch Services 启动后，同一份应用的两种 HTTP 处理器、窗口与无界面入口、两种 GC 共八次请求全部通过。

macios 在调用 `Main` 之前安装 UIKit 同步上下文。窗口应用让 `UIApplication.Main` 运行事件循环，网络请求完成后用 `NSThread.IsMain` 和托管线程身份检查界面更新。无界面的 SDK 入口不启动主循环，库方法用 `ConfigureAwait(false)` 继续执行，避免挂起的主线程等待需要它自己执行的回调。

在 iOS 17.0 和 27.2 ARM64 模拟器上，两种处理器的窗口和无界面入口均通过。将服务端响应延迟 1.1 秒，分别以 STW 和增量 GC 各执行一轮，每版八次请求全部通过。作为对照，在 17.0 用 `async Main` 在启动事件循环前直接等待会捕获 UIKit 上下文。官方 NativeAOT 与 WindAOT 的这组对照都收到 HTTP 200，却无法完成入口。官方构建两次均超时，WindAOT 原生处理器报等待无法完成，托管处理器超时。

## 未修改的上游程序

`check_upstream.py` 通过 `git cat-file` 从本地可信仓库的固定提交提取项目和所需文件，在临时目录内构建。脚本不会切换上游分支或修改源文件。省略 `--run` 和 `--simulator` 只检查编译、链接、签名和资源。默认用 Ninja，可选 `--xcode` 直接构建导出的 Xcode 工程。

```sh
python3 evaluation/AppleSdk/check_upstream.py MobileSmokeTest \
  --source ../NativeAOT_Apple --pack artifacts/apple-bcl --simulator "$UDID"
python3 evaluation/AppleSdk/check_upstream.py AppWithResources \
  --source ../macios --pack artifacts/apple-source-bcl --xcode --run
python3 evaluation/AppleSdk/check_upstream.py AppWithOnDemandResources \
  --source ../macios --pack artifacts/apple-source-bcl --xcode --simulator "$UDID"
```

- [MobileSmokeTest](https://github.com/dotnet/runtime/tree/deae2e32bf0e018e09d64597b7c59b62b73bb3ce/src/tests/nativeaot/MobileSmokeTest) 取自 dotnet/runtime 提交 `deae2e32bf0e018e09d64597b7c59b62b73bb3ce`。独立构建时提供上层测试项目属性。模拟器内通过 `simctl spawn` 启动，读取空指针时应捕获托管异常并返回 100。
- [AppWithOnDemandResources](https://github.com/dotnet/macios/tree/34b3b25d471c22f2a62c36ec0971b021d0a0e000/tests/dotnet/AppWithOnDemandResources) 取自 dotnet/macios 提交 `34b3b25d471c22f2a62c36ec0971b021d0a0e000`。脚本检查标有 `MusicTag` 的资源包和清单。启动 UIKit 场景后，应用异步请求资源并用 `NSData` 读取 `SoundBank.bin`，脚本等待其成功回调。
- [AppWithResources](https://github.com/dotnet/macios/tree/34b3b25d471c22f2a62c36ec0971b021d0a0e000/tests/dotnet/AppWithResources) 取自同一版本的 dotnet/macios。macOS 样例包含 storyboard、资产目录、字体、SceneKit 场景、纹理图集、Core ML 模型和架构专属文件。脚本检查编译后的目录结构，逐字节对照工作负载和最终应用包的内容。执行时再检查原版程序读取并输出指定的 Unicode 环境变量。该项目没有窗口，带窗口的 AppKit 验证见上面的 `Desk`。

## 多目标项目与静态原生库

`check_references.py` 在临时目录创建多目标项目，通过 `ProjectReference` 引用普通 `net11.0` 类库。项目包括 macOS、iOS 和本次指定的额外平台。脚本为同一个 C 函数编译多份 ARM64 静态库，用 `xcodebuild -create-xcframework` 合成 XCFramework，再通过项目的 `NativeReference` 引入。脚本逐字节确认 SDK 根据平台和设备类型选择的切片，检查 `ForceLoad`、弱链接及签名设置。它还核对项目声明的 `RdXmlFile` 和 `TrimmerRootDescriptor` 的摘要，运行时通过反射调用保留的方法。macOS 和 Mac Catalyst 额外链接一个静态 Framework。`--negative` 同时从项目和命令行传入这两份文件，检查去重，并验证工作负载对生成文件的 IL2008 警告豁免不会掩盖用户文件中的类型名错误。

```sh
python3 evaluation/AppleSdk/check_references.py macos --pack artifacts/apple-bcl --run --negative
python3 evaluation/AppleSdk/check_references.py simulator --pack artifacts/apple-bcl --xcode --simulator "$UDID"
python3 evaluation/AppleSdk/check_references.py device --pack artifacts/apple-bcl
python3 -B evaluation/AppleSdk/check_references.py maccatalyst --pack artifacts/apple-bcl --run --negative
python3 -B evaluation/AppleSdk/check_references.py tvos-simulator --pack artifacts/apple-bcl --simulator auto
python3 -B evaluation/AppleSdk/check_references.py tvos-device --pack artifacts/apple-bcl --xcode
```

脚本将二进制权限模板与项目中的布尔、字符串、数组和删除项合并，覆盖包标识，检查 macOS、Mac Catalyst 应用签名和模拟器可执行文件的 XML、DER 权限段。设备版本保留 `$(AppIdentifierPrefix)` 等变量，供 Xcode 签名时展开。原生函数在 macOS、Mac Catalyst、iOS 模拟器和 tvOS 模拟器上分别返回 53、54、52 和 55。设备构建不安装应用。`--simulator auto` 在产物检查结束后临时启动一台设备，执行结束时立即关闭并删除。

独立 Objective-C 绑定项目、动态 Framework 的资源、相对加载路径、嵌入和签名验证见[动态 Framework](EMBEDDED.md)。

## 导出到 Xcode

```sh
dotnet src/WindAOT/bin/Release/net11.0/windaot.dll \
  --apple-sdk-project evaluation/AppleSdk/Mobile/Mobile.csproj \
  --platform ios --abi simulator --target arm64 --apple-tfm net11.0-ios \
  --runtime-pack artifacts/apple-bcl --xcode-project artifacts/palette
open artifacts/palette/xcode/WindApplication.xcodeproj
```

只对可信的项目使用 `--apple-sdk-project`。WindAOT 运行项目的 MSBuild 目标、代码生成器、资源编译器及 ILLink，收集 macios 的托管静态注册器、原生入口、Framework 依赖和 Info.plist。目标平台只有一个匹配的 TFM 时自动选用，否则用 `--apple-tfm` 指定已声明的 TFM。导出会记录实际选中的 SDK 版本。工作负载的裁剪后 CoreLib 留在临时目录，最终的框架程序集仍由 WindAOT 包选择逻辑确认。

WindAOT 读取工作负载求值后的 `CodesignEntitlements` 和 `CustomEntitlements`，按照 macios 的 [PListItemGroup](https://github.com/dotnet/macios/blob/34b3b25d471c22f2a62c36ec0971b021d0a0e000/msbuild/Xamarin.MacDev.Tasks/PListItemGroup.cs) 和 [CompileEntitlements](https://github.com/dotnet/macios/blob/34b3b25d471c22f2a62c36ec0971b021d0a0e000/msbuild/Xamarin.MacDev.Tasks/Tasks/CompileEntitlements.cs) 合并项目声明的权限。仅应用标识键展开通配符，域名等其他字符串保留 `*`。显式传入 `--apple-entitlements` 可覆盖合并结果。开发团队、证书与描述文件需要另行指定。涉及描述文件前缀的权限应在正式签名前核对最终取值。

工作负载有独立的最低系统和架构要求。旧工具链可以从普通 `net11.0` 的 DLL 导出，再指定相应部署版本。原生库或控制台也可沿用 DLL 入口。带扩展或额外签名步骤的工程尚未纳入本组验证。包含依赖反射的绑定时，应核查导出目录中的 `generated/reflection-unrecognized.tsv` 并按需要声明保留项。
