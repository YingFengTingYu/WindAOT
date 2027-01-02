# 在 Apple 平台构建 WindAOT 程序

macOS、iOS、Mac Catalyst、tvOS、visionOS 和 watchOS 共用 Apple 后端。选择入口时，先看应用是否依赖 Apple 托管绑定。

| 输入 | 适用情形 | 构建时需要 |
| --- | --- | --- |
| 普通 `net11.0` DLL | 命令行、跨平台代码、自定义原生宿主、旧系统、原生库 | .NET 11 SDK 编译 IL，WindAOT 按目标选 BCL，无需安装 .NET 的 Apple 平台工作负载 |
| `net11.0-ios`、`net11.0-macos`、`net11.0-maccatalyst` 或 `net11.0-tvos` 可执行项目 | AppKit、UIKit、Foundation、原生注册器和 SDK 资源 | Mac、Xcode、匹配的 .NET 11 工作负载和原始项目 |

visionOS 和 watchOS 接受普通 `net11.0`，使用原生宿主。两者都无需额外的托管平台绑定、平台 TFM 或 NuGet 包。

两种路径最终都生成 C++11 和 CMake，使用同一套目标 BCL、WindAOT 运行时与 GC。编译后的应用无需安装 .NET。选择普通 TFM 可避开平台工作负载的最低版本要求，应用使用的原生 API、PAL 和 Apple SDK 仍各有部署下限。

各平台的实测范围和已知限制见 [Apple BCL 能力矩阵](APPLE-BCL.md)。默认使用系统 TLS。需要显式离线自定义根时，可以选择 `--tls-provider mbedtls` 或 `WindAOTTlsProvider=mbedtls`，先核对[证书策略限制](MANAGED-TLS.md#支持的策略)。

## 选择一个目标

| 目标 | 参数 | 运行时包 RID | SDK | 默认最低版本 |
| --- | --- | --- | --- | --- |
| Apple Silicon Mac | `--platform macos --target arm64` | `osx-arm64` | `macosx` | 14.0 |
| Intel Mac | `--platform macos --target x64` | `osx-x64` | `macosx` | 14.0 |
| iPhone 或 iPad | `--platform ios --abi device --target arm64` | `ios-arm64` | `iphoneos` | 15.0 |
| Apple Silicon 模拟器 | `--platform ios --abi simulator --target arm64` | `iossimulator-arm64` | `iphonesimulator` | 15.0 |
| Intel 模拟器 | `--platform ios --abi simulator --target x64` | `iossimulator-x64` | `iphonesimulator` | 15.0 |
| Mac Catalyst | `--platform maccatalyst --target arm64` 或 `x64` | `maccatalyst-arm64`、`maccatalyst-x64` | `macosx` 的 `iosmac` | 17.0 |
| Apple TV | `--platform tvos --abi device --target arm64` | `tvos-arm64` | `appletvos` | 15.0 |
| tvOS 模拟器 | `--platform tvos --abi simulator --target arm64` 或 `x64` | `tvossimulator-arm64`、`tvossimulator-x64` | `appletvsimulator` | 15.0 |
| Apple Vision Pro | `--platform visionos --abi device --target arm64` | `visionos-arm64` | `xros` | 1.0 |
| visionOS 模拟器 | `--platform visionos --abi simulator --target arm64` | `visionossimulator-arm64` | `xrsimulator` | 1.0 |
| Apple Watch 64 位 | `--platform watchos --abi device --target arm64` | `watchos-arm64` | `watchos` | 26.0 |
| Apple Watch AArch64 ILP32 | `--platform watchos --abi device --target arm64_32` | `watchos-arm64_32` | `watchos` | 9.0 |
| 早期 Apple Watch | `--platform watchos --abi device --target armv7k` | `watchos-armv7k` | 历史 `watchos` | 8.0 |
| watchOS 模拟器 | `--platform watchos --abi simulator --target arm64` 或 `x64` | `watchossimulator-arm64`、`watchossimulator-x64` | `watchsimulator` | 9.0 |
| 早期 watchOS 模拟器 | `--platform watchos --abi simulator --target x86` | `watchossimulator-x86` | 历史 `watchsimulator` | 2.0 |

`osx` 是 `macos` 的别名。可把完整 RID 传给 `--abi`，例如 `--platform tvos --abi tvossimulator-arm64`。也可以用 `--platform tvossimulator --target arm64`。macOS 和 Mac Catalyst 各有自己的 ABI，无设备和模拟器之分。其他平台建议显式选择 `device` 或 `simulator`，尤其在两者 CPU 相同时。visionOS 仅支持 ARM64。

表中列出可覆盖的默认值。实际可用范围取决于 CPU、SDK、代码使用的系统 API 和 PAL。示例见[部署到旧系统](#部署到旧系统)和[各切片验证结果](../evaluation/Apple/EXPANDED.md)。`arm64_32` 仍使用 AArch64 指令集，指针、`nint`、`CLong` 和 `NFloat` 均为 4 字节。其 Mach-O CPU 与普通 `arm64` 不同。

每次导出只对应一个目标。每个 RID 独立选择目标 CoreLib、平台 IL 层和原生静态库。设备、模拟器、Mac Catalyst 与 macOS 使用各自的 Mach-O 平台号。切换目标要重新导出。只改 Xcode 的目的地、`ARCHS` 或 CMake 的 SDK，无法改变已经生成的 IL 闭包和原生 ABI。

- `--apple-sdk 27.3` 选择当前 Xcode 安装的具体 SDK 版本。省略时，普通项目在 CMake 配置时解析默认 SDK，平台项目沿用工作负载实际选中的 SDK。可用 `xcodebuild -showsdks` 查询，可通过 `DEVELOPER_DIR` 选择另一套 Xcode。
- `--min-os 16.1` 设置部署目标。WindAOT 核对架构、原生归档和项目最低版本，CMake 读取 SDK 公布的范围。链接以后复查镜像的 CPU、平台、最低版本和 SDK。指定版本不会自动下载工具链，也不会使高版本 API 在旧系统可用。
- Mac Catalyst 的 `--apple-sdk` 选择 macOS SDK，`--min-os` 使用 Catalyst 的 iOS 版本。工程按 SDK 的 `VersionMap` 计算 Mach-O 的 SDK 版本和 `Info.plist` 的 macOS 下限。使用独立 SDK 时传 `--apple-sdk <版本>`，再给 Ninja 生成器传 `-DCMAKE_OSX_SYSROOT=/完整路径/名称.sdk`。
- 运行时包决定实际采用哪些实现。`--check --report <新目录>` 可以先核对可达 IL、目标和 PAL 导入。它不编译或执行原生程序。

## 从普通 DLL 开始

以下命令从仓库根目录运行，使用 Bash 或 zsh、.NET 11 SDK、Python 3、CMake 3.20+（visionOS 需 3.28+）、Ninja 和安装了所选 SDK 的 Xcode。输出目录使用新路径。

已有 [WindAOT portable BCL](../tools/Bcl/README.md#apple-平台与-portable-bcl) 时，将 `pack` 指向其根目录即可。开发时也可以先用同一把锁生成微软 CoreCLR 对照包。

```sh
dotnet build src/WindAOT -c Release -o artifacts/tool
dotnet build evaluation/BclAbi -c Release -o artifacts/input
tool="$PWD/artifacts/tool/windaot"
app="$PWD/artifacts/input/BclAbi.dll"
pack="$PWD/artifacts/apple-bcl"
python3 -B tools/Bcl/pack.py create --download artifacts/bcl/packages \
  --target osx-arm64 --target osx-x64 --target ios-arm64 \
  --target iossimulator-arm64 --target iossimulator-x64 \
  --target maccatalyst-arm64 --target maccatalyst-x64 --target tvos-arm64 \
  --target tvossimulator-arm64 --target tvossimulator-x64 --out "$pack"
python3 -B tools/Bcl/pack.py verify "$pack"
```

`--download` 只补齐本地缺少的锁定包。已准备好依赖时可省略。自建 portable BCL 使用 `pack.py create --cores`，清单记录 `origin=source`。上面的对照包记录 `origin=official`。两者均可由 `--runtime-pack` 指定，也可放入工具旁的 `packs/`。独立封装的外部实现使用 `--external-runtime-pack`，两个参数互斥。`--portable-http` 只改变 HTTP 传输实现。

### macOS 可执行文件和应用包

```sh
"$tool" "$app" --platform macos --target arm64 --runtime-pack "$pack" \
  --check --report artifacts/mac-check
"$tool" "$app" --platform macos --target arm64 --runtime-pack "$pack" \
  -o artifacts/mac-cli
cmake -S artifacts/mac-cli -B artifacts/mac-build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/mac-build --target app --parallel 2
artifacts/mac-build/bin/BclAbi

"$tool" "$app" --platform macos --target arm64 --runtime-pack "$pack" \
  --apple-output app --application-id org.example.bclabi --xcode-project artifacts/mac-bundle
open artifacts/mac-bundle/xcode/WindApplication.xcodeproj
```

普通 macOS 项目默认输出命令行可执行文件。`--apple-output app` 创建标准 `Contents/MacOS` 和 `Contents/Resources` 布局。应用窗口、菜单和 AppKit 事件循环由程序提供。控制台样例可在终端运行 `.app/Contents/MacOS/BclAbi` 查看输出。

[Counter](../evaluation/Apple/Counter/) 演示如何用普通 `net11.0` 打开 AppKit 窗口。C# 将函数指针交给 Objective-C，按钮在主线程回调托管计数器。示例只需要 macOS SDK 和普通 .NET SDK。应用可以直接从 Finder 打开。下例在本机构建并自动点击两次，校验按钮文字和线程身份后退出。

```sh
dotnet msbuild evaluation/Apple/Counter/Counter.csproj -restore -t:WindAOT \
  -p:Configuration=Release -p:CustomAfterMicrosoftCommonTargets="$PWD/artifacts/tool/WindAOT.targets" \
  -p:WindAOTRuntimePack="$pack" -p:WindAOTOutput="$PWD/artifacts/counter"
cmake -S artifacts/counter -B artifacts/counter-build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/counter-build --target app
artifacts/counter-build/bin/Counter.app/Contents/MacOS/Counter --check-ui
```

### iOS 应用和 IPA

```sh
"$tool" "$app" --platform ios --abi simulator --target arm64 --min-os 15.0 \
  --runtime-pack "$pack" --xcode-project artifacts/ios-sim
open artifacts/ios-sim/xcode/WindApplication.xcodeproj

"$tool" "$app" --platform ios --abi device --target arm64 --min-os 16.1 \
  --runtime-pack "$pack" --apple-sign off --xcode-project artifacts/ios-device
cmake --build artifacts/ios-device/xcode --config Release --target ipa --parallel 2
unzip -l artifacts/ios-device/xcode/ipa/Release/BclAbi.ipa
```

普通 iOS DLL 默认使用 `--apple-entry console`。UIKit 在主线程维护窗口，托管 `Main` 在后台启动一次，界面显示输出和返回值。stdout 和 stderr 仍是独立的流。若程序自行启动事件循环，或需用 `simctl spawn` 读取进程返回值，可选 `--apple-entry managed`。该模式直接在主线程调用托管入口，普通 `Main` 返回时进程结束。

iOS、tvOS、visionOS 和 watchOS 的设备应用生成 `ipa` 目标。脚本在私有临时目录中封装已构建的 `Payload/<应用>.app`，保留资源以及已有的签名和描述文件。**未配置设备签名的 IPA 只能检查结构**。它不提供设备安装、分发验证、公证或商店上传功能。

### 复用普通 DLL 与原生宿主

Mac Catalyst、tvOS 和 visionOS 与 iOS 共用 UIKit 控制台入口。watchOS 9 起由 SwiftUI 启动专用线程执行 `Main`，早期部署版本使用 WatchKit 的应用壳和独立扩展。`--apple-entry managed` 供需要自行启动原生事件循环的程序使用。已有原生应用可直接链接 `--apple-output static` 的结果。

watchOS 6 起默认导出[仅在手表上提供的应用](https://developer.apple.com/documentation/bundleresources/information-property-list/wkwatchonly)。如有配套 iOS 应用，用 `--apple-plist` 传入它的 [WKCompanionAppBundleIdentifier](https://developer.apple.com/documentation/bundleresources/information-property-list/wkcompanionappbundleidentifier)。手表应用的标识符须以该值加点开头，未指定时自动追加 `.watchkitapp`。配套模式不能同时设置 `WKWatchOnly=true`。双目标工程在应用壳中保存配套标识符，在扩展中保存独立运行设置。watchOS 2 至 5 需要配套 iOS 应用，导出手表工程不会同时生成该 iOS 项目。

下面的[探针](../evaluation/Apple/Probe/)只构建一次普通 DLL。请先用[自建 CoreLib](../tools/Bcl/CoreLib/README.md)生成包含所需 RID 的 portable BCL，再按[Apple PAL 配方](../tools/Bcl/Apple/README.md)为 visionOS 和 watchOS 生成独立外部包。`vision` 和 `watch` 各指向已封装的根目录。使用同一份程序集导出设备、模拟器和 Mac 应用。

```sh
dotnet build evaluation/Apple/Probe/Probe.csproj -c Release -o artifacts/probe
probe="$PWD/artifacts/probe/Probe.dll"
host=(--apple-native evaluation/Apple/Probe/Native.m --content evaluation/Apple/Probe/Assets)
"$tool" "$probe" "${host[@]}" --platform maccatalyst --target arm64 \
  --runtime-pack "$pack" -o artifacts/catalyst
"$tool" "$probe" "${host[@]}" --platform tvos --abi tvossimulator-arm64 \
  --runtime-pack "$pack" -o artifacts/tv-sim
"$tool" "$probe" "${host[@]}" --platform visionos --abi visionossimulator-arm64 \
  --external-runtime-pack "$vision" -o artifacts/vision-sim
"$tool" "$probe" "${host[@]}" --platform watchos --abi watchos-arm64_32 \
  --external-runtime-pack "$watch" --min-os 9.0 --xcode-project artifacts/watch-device
cmake -S artifacts/vision-sim -B artifacts/vision-build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/vision-build --target app --parallel 1
cmake --build artifacts/watch-device/xcode --config Release --target ipa --parallel 1
```

设备和模拟器即使使用相同 CPU 也不能互换原生库。只含 IL 的源码包需要补齐对应 RID 的 PAL，再用 `--external-runtime-pack` 选择。完整复现、两种 GC 和模拟器生命周期管理见[运行记录](../evaluation/Apple/EXPANDED.md)。

### CMake 与 Xcode

`-o` 生成可搬移的源工程。`--xcode-project` 在 Mac 上额外运行 Xcode 生成器。两者选择其一。使用 `-o` 后也可在 Mac 上运行以下命令。

```sh
cmake -S artifacts/mac-cli -B artifacts/mac-xcode -G Xcode
cmake --build artifacts/mac-xcode --config Release --target app --parallel 2
open artifacts/mac-xcode/WindApplication.xcodeproj
```

选择 `program` scheme 和匹配的运行目的地。可用 `xcodebuild -project <路径> -scheme program -configuration Release -destination 'generic/platform=iOS Simulator' -jobs 2 build` 只编译模拟器目标。Ninja 输出在构建目录的 `bin/`，Xcode 输出在 `bin/<配置>/`。Xcode 工程含绝对路径，移动源工程后应在新的构建目录重新生成。`windaot.json` 中的 `targetProfile`、`runtimePack` 和 `apple` 记录本次选择。另见导出根目录的 `BUILD.md` 和 `SHA256SUMS`。

## 接入现有平台项目

只将可信的项目交给 `--apple-sdk-project`。该入口会执行项目的 MSBuild 目标、代码生成器、资源编译器和 ILLink。使用与本机 Xcode 匹配的 `ios`、`macos`、`maccatalyst` 或 `tvos` 工作负载。平台项目本身应能通过原生 .NET SDK 的托管编译、裁剪与注册器生成阶段。

```sh
"$tool" --apple-sdk-project evaluation/AppleSdk/Desk/Desk.csproj \
  --platform macos --target arm64 --apple-tfm net11.0-macos \
  --runtime-pack "$pack" --xcode-project artifacts/desk

"$tool" --apple-sdk-project evaluation/AppleSdk/Mobile/Mobile.csproj \
  --platform ios --abi iossimulator-arm64 --apple-tfm net11.0-ios \
  --apple-configuration Release --runtime-pack "$pack" --xcode-project artifacts/mobile
```

[AppleUI](../evaluation/AppleSdk/AppleUI/) 在同一项目中声明两个官方平台 TFM，复用 iOS 的 UIKit 代码和资源。

```sh
ui=evaluation/AppleSdk/AppleUI/AppleUI.csproj
"$tool" --apple-sdk-project "$ui" --apple-tfm net11.0-maccatalyst \
  --platform maccatalyst --target arm64 --runtime-pack "$pack" --xcode-project artifacts/ui-cat
"$tool" --apple-sdk-project "$ui" --apple-tfm net11.0-tvos \
  --platform tvos --abi tvos-arm64 --runtime-pack "$pack" --xcode-project artifacts/ui-tv
```

只声明了一个匹配框架时可省略 `--apple-tfm`。多目标项目可显式选择带平台版本的已声明 TFM。`--apple-configuration` 默认 `Release`，控制工作负载的输入配置，Xcode 的构建配置另选。平台项目提供入口、Info.plist、已编译资源和注册器，无需另传 `--apple-entry`、`--apple-plist` 或 DLL。未指定最低部署版本时，按默认值与项目要求中的较高值导出。显式降低至项目要求以下会收到错误。

[SDK 交接目标](../src/WindAOT/templates/AppleSdk.targets) 保留工作负载生成的 Objective-C 入口和注册器、托管绑定、静态和动态 Framework、XCFramework 所选切片、强弱 Framework 依赖及原生库。独立绑定项目可用 `ProjectReference` 引入。[动态 Framework](../evaluation/AppleSdk/EMBEDDED.md) 在打包时重建 macOS 版本目录，按 `@rpath` 解析依赖，并在应用签名前分别签名。最终 CoreLib 和平台 BCL 由选定的 WindAOT 包提供。动态反射仍应检查 `generated/reflection-unrecognized.tsv` 和项目裁剪警告。应用扩展有各自的入口与签名，当前不支持。

临时构建完成交接后跳过工作负载原有的签名、IPA、安装器和归档步骤，避免设备项目在没有描述文件时提前展开签名前缀。原项目中的 `BuildIpa`、`CreatePackage` 或 `ArchiveOnBuild` 不会在这次导出中生成发布包。可在导出的工程中配置签名并单独构建 `ipa` 目标。

工作负载已经对平台绑定执行过裁剪。WindAOT 从同一次构建取得 ILLink 的布尔功能开关，在目标 BCL 中应用相同的分支选择。比如 iOS 项目默认使用原生 HTTP 处理器，可在原项目中设置 `<UseNativeHttpHandler>false</UseNativeHttpHandler>` 选择托管处理器。不要用冲突的 `--feature` 试图恢复已经裁掉的成员。仅供 `AppContext` 使用的运行时配置仍单独传递。可在 `windaot.json` 的 `featureSwitches` 中复核实际选择，全球化选项由专用字段记录。

平台项目会传入 NativeAOT 编译阶段实际收到的 `RdXmlFile` 和 `TrimmerRootDescriptor`，包括工作负载生成的描述文件。普通 `net11.0` 项目通过下方的 MSBuild 目标导出到 Apple 时也会传入这两项。直接输入 DLL 时，请用 `--rdxml <文件>` 和 `--descriptor <文件>` 指定，可重复。可在 `windaot.json` 中按文件名和 SHA-256 核对 `runtimeDirectives`、`trimmerRootDescriptors`。需要通过反射访问的代码应在项目裁剪阶段就保留下来。

### MSBuild

可从项目导入工具目录中的 `WindAOT.targets`，也可通过 `CustomAfterMicrosoftCommonTargets` 只对当前命令导入。`WindAOT` 是显式目标，常规 `Build` 保持原流程。普通 TFM 先生成 DLL。Apple TFM 从原始项目进入独立的工作负载构建，不会先部署到设备。

```sh
dotnet msbuild evaluation/Apple/Bundle/Bundle.csproj -restore -t:WindAOT \
  -p:CustomAfterMicrosoftCommonTargets="$PWD/artifacts/tool/WindAOT.targets" \
  -p:Configuration=Release -p:WindAOTRuntimePack="$pack" \
  -p:WindAOTPlatform=ios -p:WindAOTAbi=iossimulator-arm64 \
  -p:WindAOTXcodeProject="$PWD/artifacts/bundle-sim"

dotnet msbuild evaluation/AppleSdk/Desk/Desk.csproj -t:WindAOT \
  -p:CustomAfterMicrosoftCommonTargets="$PWD/artifacts/tool/WindAOT.targets" \
  -p:Configuration=Release -p:WindAOTRuntimePack="$pack" \
  -p:RuntimeIdentifier=osx-arm64 -p:WindAOTOutput="$PWD/artifacts/desk-src"
```

| CLI | MSBuild 属性或项 |
| --- | --- |
| `-o`、`--xcode-project` | `WindAOTOutput`、`WindAOTXcodeProject`，只设一个 |
| `--platform`、`--target`、`--abi` | `WindAOTPlatform`、`WindAOTTarget`、`WindAOTAbi`。平台 TFM 可从 `RuntimeIdentifier` 推导 ABI |
| `--apple-sdk`、`--min-os` | `WindAOTAppleSdk`、`WindAOTMinOS` |
| `--apple-output`、`--apple-entry` | `WindAOTAppleOutput`、`WindAOTAppleEntry` |
| `--application-id`、`--apple-plist` | `WindAOTApplicationId`、`WindAOTApplePlist` |
| `--apple-sign`、`--apple-team`、`--apple-provision` | `WindAOTAppleSign`、`WindAOTAppleTeam`、`WindAOTAppleProvision` |
| `--apple-entitlements` | `WindAOTAppleEntitlements` |
| `--apple-framework`、`--apple-native`、`--content` | 项 `WindAOTAppleFramework`、`WindAOTAppleNative`、`WindAOTAppleContent`，可重复 |
| `--runtime-pack`、`--external-runtime-pack` | `WindAOTRuntimePack`、`WindAOTExternalRuntimePack`，只设一个 |

## 原生依赖、资源与签名

- `--apple-framework CoreText` 链接系统 Framework。传名称即可。可重复使用 `--apple-native` 加入 C、C++、Objective-C、Objective-C++ 源码、头文件及静态库。使用不同的文件名。静态库的 Mach-O 成员须匹配 CPU、平台和部署版本。应用中的 `DllImport("__Internal")` 可直接调用这些符号。见[包含原生资源读取器的普通项目](../evaluation/Apple/Bundle/Bundle.csproj)。
- 原程序集使用具名导入时，例如 `[DllImport("Platform")] static extern int ApplePlatform();`，传入 `--direct-pinvoke 'Platform!ApplePlatform' --apple-native /path/to/libPlatform.a`。链接器使用随工程导出的归档，静态产品还会将归档合并到交付库中，宿主无需再搜索 `-lPlatform`。选择器按元数据中的模块名、入口名精确匹配。仅传入原生源码时可用 `__Internal`。见[原生库探针](../evaluation/Apple/Library/Platform.cs)。
- `--apple-plist` 接受 XML Info.plist。包名、可执行文件、平台、部署版本由导出目标决定。应用自定义键、隐私声明和嵌套字典保留。`--application-id` 可覆盖 bundle identifier。UIKit 控制台提供自己的场景声明。需要自己管理场景时，使用托管入口或平台项目。
- `--content path/to/Assets` 保留最后一级目录名及内部路径。macOS 和 Mac Catalyst 应用使用 `Contents/Resources/Assets`，移动端使用 `Assets`，旧 WatchKit 宿主将资源放在扩展内。移动端顶层的 `Resources`、`Contents` 会改变系统对包结构的识别，`Frameworks` 和签名目录也有专用用途。可用 NSBundle 定位打包资源。许可证与资源一起分发。
- 导出后可直接编辑 `apple/Info.plist` 中的应用字段，或增删、改名和替换 `runfiles/` 内的普通文件。下次构建会在签名前同步文件，只清理先前安装且本次已移除的资源。直接构建 Xcode 的 `program` scheme 也会更新包内的 `WindResources.sha256` 清单，供 Xcode 追踪签名依赖。请保留这个顶层文件名。修改项目中的资源编译设置或资产目录时需重新导出。
- macOS、Mac Catalyst 和模拟器可执行产物默认本地 ad hoc 签名 `--apple-sign -`。设备默认 `--apple-sign off`。静态库随最终应用签名。工作负载项目合并 `CodesignEntitlements` 和 `CustomEntitlements`，显式 `--apple-entitlements` 可覆盖合并结果。导出的设备工程为 Xcode 保留描述文件前缀变量，未签名 IPA 仍需签名才能安装。模拟器的应用权限写入 Mach-O 的 `__TEXT,__entitlements` 和 `__TEXT,__ents_der`，与 macOS 宿主签名分开。
- 当 Mac Catalyst 的工作负载项目嵌入动态 Framework 时，Xcode 的临时签名没有 Team ID，可能通过逐层验签却无法加载库。只有这类以 `--apple-sign -` 导出的本地工程，在 Xcode 实际选择临时身份时才不启用 Hardened Runtime，行为与 Ninja 本地构建一致。切换到证书身份时恢复启用。开发或分发应使用相同团队的身份签署应用和所有嵌入库。参见 [Apple 对库验证的说明](https://developer.apple.com/documentation/bundleresources/entitlements/com.apple.security.cs.disable-library-validation)和[验证步骤](../evaluation/AppleSdk/EMBEDDED.md)。
- 配置设备签名时使用 Xcode 生成器。`--apple-team <TeamID> --apple-sign automatic` 选择自动签名。手动配置使用 `--apple-sign "Apple Development" --apple-provision "<描述文件名称>"` 并按需指定团队。项目中的证书和描述文件不会自动移植到导出工程。需要核对 bundle identifier、权限、证书和本机已配置的描述文件。打包时，选择了正式身份的设备应用须通过签名检查并含嵌入的描述文件。

- 旧版 WatchKit App 和扩展需要独立签名。导出工程支持未配置身份的结构检查，正式部署需将两者接入配套项目并分别配置描述文件。

## 从托管类库导出原生库

使用没有 `Main` 且提供具名 `[UnmanagedCallersOnly(EntryPoint = "...")]` 导出的程序集。宿主管理进程和 UI 生命周期。声明应与原生 ABI 完全匹配，异常不得跨出原生入口。

```sh
dotnet build evaluation/WindowsNativeLibrary -c Release -o artifacts/library
"$tool" artifacts/library/WindowsNativeLibrary.dll --platform macos --target arm64 \
  --runtime-pack "$pack" --apple-output static -o artifacts/mac-lib
cmake -S artifacts/mac-lib -B artifacts/mac-lib-build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/mac-lib-build --target app --parallel 2
bin=artifacts/mac-lib-build/bin
xcrun --sdk macosx clang++ -arch arm64 -mmacosx-version-min=14.0 -std=c++11 \
  evaluation/Apple/NativeHost.cpp "$bin/libWindowsNativeLibrary.a" \
  "@$bin/libWindowsNativeLibrary.rsp" -o artifacts/native-host
artifacts/native-host
```

`static` 在产物目录中合并生成对象、运行时、GC、所需编解码库、PAL 与应用指定的归档。请使用 `bin` 下的完整 `.a`，同名 `.rsp` 含系统链接依赖。`dylib` 生成使用 `@rpath` 的动态库，仅公开声明的导出。各 Apple 平台都可用原生宿主调用类库。宿主负责嵌入、运行路径及最终签名，发行时还须遵守目标系统对动态库的封装要求。

宿主和库须使用匹配的目标三元组。Mac Catalyst 使用 `-target arm64-apple-ios17.0-macabi` 之类的参数，单独传 `-arch arm64` 会得到普通 macOS 目标。watchOS 真机 `-target arm64_32-apple-watchos9.0` 的指针为 32 位，不能用 `arm64-apple-watchos26.0` 或 `arm64-apple-watchos9.0-simulator` 代替。示例中的部署版本均可按应用、SDK 与 PAL 调整。[原生客户端测试](../evaluation/Apple/EXPANDED.md#原生库)会同时检查宿主和库。

## 部署到旧系统

11.0.1 锁定包中 macOS 原生 PAL 要求 14.0，iOS 设备和 x64 模拟器要求 13.0，ARM64 模拟器要求 14.0。实际部署还要满足所选 SDK 和项目的要求。本次 Xcode 27.3 的 SDK 声明下限为 macOS 12.0、iOS 15.0。需要较早 macOS 时，可按[重建 PAL](../tools/Bcl/Apple/README.md)用固定的 .NET 源码重建五个原生库，再和 portable BCL 封成外部包。示例中的 `--external-runtime-pack artifacts/pal-mac12 --min-os 12.0` 已完成两种 CPU 的编译和链接。相同 ARM64 程序在 macOS 27.2 和 [Monterey 12.5.1](../evaluation/Apple/README.md#macos-monterey) 上通过了两种 GC 模式的命令行、应用包、窗口和本地 HTTPS 测试。

Mac Catalyst 的锁定 PAL 最低 17.0。重建 PAL 可分别链接 x64 13.1 和 ARM64 14.0。tvOS 的锁定 PAL 要求设备与 x64 模拟器最低 13.0，ARM64 模拟器最低 14.0。SDK 27.3 声明的 tvOS 下限为 15.0，visionOS 为 1.0，watchOS 为 9.0。watchOS 设备 arm64 的 ABI 从 26.0 起使用。历史 SDK 及裁减后的 PAL 可将 tvOS 和 watchOS 的部分架构部署目标分别降到 9.0 和 2.0，详见[旧 SDK 配方及限制](../evaluation/Apple/LEGACY.md#tvos-9-和-watchos-2)。

watchOS 的 SDK 下限还需要结合具体 ABI 检查。在 Xcode 27.3 上，给设备 arm64 指定 9.0，Clang 的预处理宏仍显示 9.0，但目标文件和可执行文件的 `LC_BUILD_VERSION` 均写入 26.0。对照组的设备 arm64_32 和模拟器 arm64 才能保留 9.0。可在所选 Xcode 上独立复查这三个目标。

```sh
work=$(mktemp -d)
printf 'int main(void) { return 0; }\n' > "$work/min.c"
for triple in arm64-apple-watchos9.0 arm64_32-apple-watchos9.0 arm64-apple-watchos9.0-simulator
do
  sdk=watchos
  if [ "$triple" = arm64-apple-watchos9.0-simulator ]; then sdk=watchsimulator; fi
  xcrun --sdk "$sdk" clang -target "$triple" -dM -E "$work/min.c" | grep WATCH_OS_VERSION_MIN_REQUIRED
  xcrun --sdk "$sdk" clang -target "$triple" -c "$work/min.c" -o "$work/$triple.o"
  xcrun --sdk "$sdk" clang -target "$triple" "$work/$triple.o" -o "$work/$triple"
  xcrun vtool -show-build "$work/$triple.o"
  xcrun vtool -show-build "$work/$triple"
  rm -f "$work/$triple.o" "$work/$triple"
done
rm -f "$work/min.c"
rmdir "$work"
```

一个外部包可以包含部署下限不同的原生库。所有归档均校验文件摘要、CPU 和平台。部署版本需满足 `libSystem.Native.a`、单独提供的 `libaotminipal.a` 以及应用实际链接的其他 PAL。用 `--check` 可在编译前检查当前应用的需求，导出后的 `generated/apple-pal-imports.txt` 中有详细的导入列表。

历史目标用于移植实验。macOS `--target x86` 对应 `osx-x86` 和 i386，iOS 设备 `--target armv7` 或 `arm32` 对应 `ios-arm`，`--target armv6` 对应 `ios-armv6`。这些 RID 的源码包提供 32 位 CoreLib IL。可以从同一份 .NET 源码构建[基础 PAL](../evaluation/Apple/LEGACY.md#从固定源码构建基础-pal)，默认包含内存、errno、随机数和自动释放池接口。用 `--minimal --with-io` 可增加文件和控制台等接口。更大的应用仍需与其导入匹配的外部 PAL。使用独立 SDK 时，在导出时显式选择 `--apple-sdk` 版本，在 CMake 配置时指定 `-DCMAKE_OSX_SYSROOT` 绝对路径。CMake 按 SDK 自身的元数据校验平台和版本。

在 [iPad mini 4 真机验证](../evaluation/Apple/LEGACY.md#ipad-mini-4-真机验证)中，普通 `net11.0` 的 `BclAbi` 以 ARMv6、ARMv7 和 ARM64 三份单切片应用在 iOS 10.0.2 启动，停顿式与增量 GC 均通过。ARMv6 使用 iPhoneOS 4.0 SDK、最低 iOS 4.0 和独立的 C++ 库。ARMv7、ARM64 使用 iPhoneOS 9.3 SDK 和最低 iOS 7.0，在该部署配置下 CMake 自动为运行时、生成代码和 GC 选择 pthread 存储。未在 iOS 4.0 或 7.0 实跑。

ARMv7 应用和动态库会先检查所选链接器能否保留初始化函数的 ARM/Thumb 指令集位。即使 SDK 和 CPU 正确，丢失 Thumb 位也可能使进程在 `main` 前收到 `SIGILL`。若构建报告 `Invalid ARMv7 initializer pointer`，请按[历史 SDK 配置](../evaluation/Apple/LEGACY.md#构建检查)选择兼容的链接器并重新配置。ARMv7 真机通过的组合使用 Apple Clang 21 和 ld64-305，ARM64 使用同一编译器和 ld-27200。

对缺少兼容系统库的工具链，可以组合使用 `--apple-output static` 与 `-DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY`，只编译并检查归档。使用 9.3 SDK 的 iOS 4.2 ARMv6 组合只完成了这一步。使用 [iPhoneOS 4.0 SDK](../evaluation/Apple/LEGACY.md#用-iphoneos-40-sdk-验证-armv6) 的另一轮实验中，touchHLE 执行了独立的[原子操作探针](../evaluation/Apple/LEGACY.md#armv6-的-64-位原子操作)和两种 GC 下的 `BclAbi` 托管入口。该[诊断宿主](../evaluation/Apple/LEGACY.md#运行边界)使用单线程 GC，标准 UIKit 应用在 touchHLE 中止于初始化。

在 macOS 上另用包含 i386 系统库的 SDK 10.13 和 ld64-305 [链接 32 位原生宿主](../evaluation/Apple/LEGACY.md#在新-mac-上交叉链接-i386)，最低部署版本设为 10.9。该宿主和八个命令行程序已在 [Mojave 10.14.6 模拟环境](../evaluation/Apple/LEGACY.md#macos-i386-实跑)下运行，两种 GC 均通过。

## 代码与验证入口

[目标配置](../src/WindAOT.IL/Targets/TargetProfile.cs) 处理 CPU、RID、SDK 和 Mach-O 平台。[应用模型](../src/WindAOT/AppleExport.cs) 决定可执行形式、入口、控制台和 IPA 能力。[Apple CMake](../src/WindAOT/templates/apple/Apple.cmake) 在启用编译器之前确定 SDK，复用公共 C++11 构建和运行时。[原生 PAL 导入](../runtime/cmake/dn2cpp_apple_pal.cmake) 依据实际调用选择静态库和系统依赖。[扩展验证](../evaluation/Apple/EXPANDED.md)列出 Mac Catalyst、tvOS、visionOS 和 watchOS 的部署范围与实跑证据。

[构建与运行矩阵](../evaluation/Apple/README.md) 分列原生编译、链接、运行和限制。另见 [PAL 与 TLS](../evaluation/ApplePal/README.md)、[AppKit、UIKit 和官方样例](../evaluation/AppleSdk/README.md)。
