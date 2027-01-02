# WindAOT 参数速查

**先导出，再编译。** CLI 和 MSBuild 选择目标、托管实现和导出内容。生成工程的 `BUILD.md` 说明如何选择原生工具链、编译和打包。改目标、运行时包、全球化或 TLS 设置时重新导出。只换编译器、链接器或 GC 后端时，通常可复用导出的源码，在新构建目录配置。

[目标和输入](#目标和输入) · [Windows](#windows) · [Apple](#apple) · [Android](#android) · [Linux](#linux) · [运行时行为](#导出时选择运行时行为) · [原生构建与部署](#原生构建与部署) · [平台实测矩阵](PLATFORMS.md)

| 要做的事 | CLI | MSBuild |
| --- | --- | --- |
| 静态检查并保留报告 | `--check --report <新目录>` | 仅 CLI |
| 导出 CMake 源码工程 | `-o <新目录>` 或 `--output <新目录>` | `WindAOTOutput` |
| 导出 Windows 工程压缩包 | `--windows-project <新文件.zip>` | 仅 CLI |
| 导出 Android Studio 工程 | `--android-project <新目录>` | `WindAOTAndroidProject` |
| 在 macOS 导出并配置 Xcode 工程 | `--xcode-project <新目录>` | `WindAOTXcodeProject` |

## 两种导出入口

以下 PowerShell 示例在仓库根目录执行，假设已按[快速试用](WIND.md#windows-x64-快速试用)准备好 `artifacts/tool` 下的托管版工具和 Windows x64 目标实现。两条路径任选其一，分别写入新目录。

```powershell
# CLI 接收已编译的程序集
dotnet build evaluation/Portability -c Release -o artifacts/options-il
dotnet artifacts/tool/windaot.dll artifacts/options-il/Portability.dll `
    --platform windows --target x64 --invariant-globalization true -o artifacts/options-cli

# MSBuild 从项目生成程序集，再调用同一个导出器
$targets = (Resolve-Path artifacts/tool/WindAOT.targets).Path
dotnet msbuild evaluation/Portability/Portability.csproj -restore -t:WindAOT `
    -p:Configuration=Release "-p:CustomAfterMicrosoftCommonTargets=$targets" `
    -p:WindAOTPlatform=windows -p:WindAOTTarget=x64 -p:InvariantGlobalization=true `
    "-p:WindAOTOutput=$PWD/artifacts/options-msbuild"
```

也可以从项目导入工具目录内的 [WindAOT.targets](../src/WindAOT/WindAOT.targets)。普通 `Build` 不执行导出。调用 `-t:WindAOT` 时只设置上表中的一个输出属性，建议传绝对路径。多目标项目用 `-p:TargetFramework=...` 选择一个 TFM。普通项目传入 `TargetPath`，Apple 工作负载项目有单独的入口。下表中标为“项”的名称写在 `ItemGroup` 里，其余名称是属性。可对照 [MSBuild 传参测试](../evaluation/DeploymentBuild/Check.ps1)查看实际命令行。

## 目标和输入

| CLI | MSBuild | 选择规则 |
| --- | --- | --- |
| `--platform` | `WindAOTPlatform` | 普通 DLL 默认面向宿主系统。跨平台导出时显式指定 |
| `--target` | `WindAOTTarget` | 目标 CPU，例如 `x64`、`x86`、`arm64`、`arm32`。Windows 和 Linux 默认 `x64` |
| `--abi` | `WindAOTAbi` | Apple 的设备、模拟器或完整 RID，Android 的 ABI 名称。若同时指定 CPU，两者须一致 |
| `--min-os` | `WindAOTMinOS` | Windows 或 Apple 的部署版本、Linux 的 glibc 符号版本上限、Android 的原生 API 级别 |
| `--linux-libc` | `WindAOTLinuxLibc` | `glibc`（默认）、`musl`、`bionic`。后两者不接受 `--min-os` |
| `--runtime-pack` | `WindAOTRuntimePack` | 锁定的目标运行时目录或多目标集合。未指定时优先查找工具旁的 `packs/` |
| `--external-runtime-pack` | `WindAOTExternalRuntimePack` | 显式信任独立维护的 `windaot-external-v1` 目录。与上一项互斥 |
| `-r`、`--reference` | 仅 CLI 可逐项追加 | 传托管 DLL 或搜索目录。不能替换 CoreLib，也不能给残缺的运行时包补库 |
| `--content` | Apple 可用 `WindAOTAppleContent` 项，其他目标仅 CLI | 携带文件或目录，可重复。受宿主资源规则限制 |

目标包提供对应 RID 的框架 IL 和声明的原生平台适配库（PAL）。打开检查报告的 `summary.json` 或导出的 `windaot.json`，核对 `targetProfile`、`runtimePack`、`cryptoPolicy` 和 `httpTransport`。Android 多 ABI 工程还要查看各个 `native/<ABI>/windaot.json`。详见[目标包的制作与校验](../tools/Bcl/README.md)。

## 平台专用选项

### Windows

| CLI | MSBuild | 用途 |
| --- | --- | --- |
| `--windows-model` | `WindAOTWindowsModel` | `desktop`（默认）、`uwp`、`store`、`phone81`、`phone80` |
| `--windows-sdk`、`--windows-toolset` | `WindAOTWindowsSdk`、`WindAOTWindowsToolset` | 选择 SDK 版本和工具集系列，如 `10.0.22621.0`、`v143`。SDK 版本与最低系统版本分别指定 |
| `--windows-family`、`--winmd` | `WindAOTWindowsFamily`、`WindAOTWinMD` | UWP 设备系列和打包应用的 WinRT 元数据 |
| `--windows-package`、`--windows-publisher` | `WindAOTWindowsPackage`、`WindAOTWindowsPublisher` | 包名和发布者 |
| `--windows-version`、`--windows-product-id` | `WindAOTWindowsVersion`、`WindAOTWindowsProductId` | 四段包版本和手机产品 GUID |
| `--windows-socket-provider` | `WindAOTWindowsSocketProvider` | 仅 Phone 8.x。默认 `winsock` 保留同步 UDP，`streamsocket` 选择[出站 TCP](../evaluation/WindowsApps/Network/Tcp/README.md)，不改变 HTTP 传输或应用权限 |
| `--windows-internet-client` | `WindAOTWindowsInternetClient=true` | 在生成的 UWP、Store 或 Phone 8.1 AppX 中声明 `internetClient`，在 Phone 8.0 XAP 中声明 `ID_CAP_NETWORKING`。默认不添加。已有 UWP 项目自行配置清单 |
| `--windows-library`、`--custom-native-main` | 仅 CLI | x64 桌面类库导出，或选择 `executable`、`shared` 自定义原生入口。两种模式互斥 |
| `--uwp-configuration`、`--uwp-msbuild` | 仅 CLI | 指定 UWP 原项目的配置和 MSBuild 路径 |
| `--uwp-manifest`、`--uwp-assets`、`--uwp-resources` | 仅 CLI | 指定 UWP 清单、资源目录或资源文件列表，可用 `@属性名` 引用项目求值结果 |

桌面 x86/x64 默认最低版本为 `6.1`，arm32 为 `6.2`，arm64 为 `10.0`。XP SP3 x86 用 `5.1`，XP Professional x64 SP2 用 `5.2`。桌面构建使用生成的 [Build.ps1](../src/WindAOT/templates/Build.ps1)，打包应用按 [windows/build.py 的说明](../src/WindAOT/templates/build-windows-app.md)构建。直接从可信 UWP 项目导出时，在 Windows 上通过 CLI 传入 `.csproj`、`--windows-model uwp` 和所需的 `--uwp-*` 参数。参见[旧版 Windows](../evaluation/WindowsLegacy/README.md)和[应用包示例](../evaluation/WindowsApps/README.md)。

### Apple

`--platform` 接受 `macos`（或 `osx`）、`maccatalyst`、`ios`、`tvos`、`visionos`、`watchos`。例如 `--platform ios --abi simulator --target arm64` 也可写成 `--platform ios --abi iossimulator-arm64`。每次导出一个切片。macOS 和 Mac Catalyst 不区分设备与模拟器。

| CLI | MSBuild | 用途 |
| --- | --- | --- |
| `--apple-sdk` | `WindAOTAppleSdk` | 选择安装的 SDK 版本。切换 Xcode 可设置 `DEVELOPER_DIR` |
| `--apple-output`、`--apple-entry` | `WindAOTAppleOutput`、`WindAOTAppleEntry` | 普通 DLL 在 macOS 默认生成 `executable`，其他目标默认生成 `app`，还可选 `dylib` 或 `static`。应用入口可选 `managed` 或受支持的 `console` 宿主 |
| `--application-id`、`--apple-plist` | `WindAOTApplicationId`、`WindAOTApplePlist` | Bundle ID 和 Info.plist |
| `--apple-team`、`--apple-sign` | `WindAOTAppleTeam`、`WindAOTAppleSign` | 开发团队和签名方式或身份 |
| `--apple-provision`、`--apple-entitlements` | `WindAOTAppleProvision`、`WindAOTAppleEntitlements` | 描述文件和授权文件 |
| `--apple-framework`、`--apple-native` | `WindAOTAppleFramework`、`WindAOTAppleNative` 项 | 系统 Framework、原生源文件、头文件或静态库，可重复 |
| `--apple-sdk-project`、`--apple-tfm`、`--apple-configuration` | Apple 平台项目、`TargetFramework`、`Configuration` | 使用原项目和工作负载导入绑定。未设置 `WindAOTAbi` 时取该项目的 `RuntimeIdentifier` |

macOS、iOS、Mac Catalyst 和 tvOS 支持上述 .NET 11 平台项目入口。visionOS 和 watchOS 使用普通 `net11.0` 程序集与原生宿主。跨主机导出普通源码用 `-o`，在 Mac 上使用相应 SDK 编译。参见 [Apple 构建指南](APPLE.md)和[各切片检查](../evaluation/Apple/README.md)。

### Android

`--platform android -o <目录>` 导出一个 ABI 的原生工程，需指定 `--abi` 或 `--target`。`--android-project` 可一次生成多个 ABI，普通应用省略 ABI 和 CPU 时选择 `armeabi-v7a`、`arm64-v8a`、`x86`、`x86_64`。内置包的 x86 缺少匹配的全球化 PAL，使用这四个 ABI 时显式启用不变全球化。多值在项目文件内用逗号分隔，MSBuild 命令行写成 `-p:WindAOTAbi=arm64-v8a%2Cx86_64`。

| CLI | MSBuild | 用途 |
| --- | --- | --- |
| `--compile-sdk`、`--target-sdk` | `WindAOTCompileSdk`、`WindAOTTargetSdk` | Gradle 应用的编译 API 和行为目标。普通应用默认编译 API 36，目标 API 取编译 API 和 36 中较小者，需满足 `minSdk ≤ targetSdk ≤ compileSdk` |
| `--ndk-version` | `WindAOTNdkVersion` | Gradle 工程默认 `27.3.13750724`，可选兼容的 r27 或更新稳定版。历史 r16b 使用 `16.1.4479499` |
| `--application-id` | `WindAOTApplicationId` | Gradle 应用标识 |
| `--android-window`、`--android-permission` | `WindAOTAndroidWindow`、`WindAOTAndroidPermission` 项 | 窗口宿主和逐项声明的权限。窗口要求最低 API 24、编译 API 30 或更高 |
| `--android-argument`、`--android-library` | 仅 CLI | 前者向控制台宿主传固定参数，后者导出供外部宿主加载的共享库或 AAR 工程 |
| `--android-activity`、`--android-sdk` | 仅 CLI | 由 SDK 捕获目录提供应用和依赖。选择其中一种，省略位置参数 DLL |

普通应用 `--min-os` 默认 24，实验性 riscv64 最低 35。构建单 ABI 工程时，通过 NDK 工具链文件配置匹配的 `ANDROID_ABI` 与 `ANDROID_PLATFORM`。生成的 Activity 处理 PAL 加载，独立宿主需按 `BUILD.md` 携带相应的共享库和 JAR。参见 [Android 指南](ANDROID.md)、[SDK 捕获](../evaluation/AndroidSdk/README.md)和[外部宿主](../evaluation/AndroidLibraryHost/README.md)。

### Linux

| 要生成的程序 | 导出示例 | 原生编译条件 |
| --- | --- | --- |
| glibc | `--platform linux --target x64 --min-os 2.17` | 用匹配目标的工具链和 sysroot。示例要求链接后检查 GLIBC 符号版本不高于 2.17 |
| musl | `--platform linux --target arm64 --linux-libc musl` | 使用 musl 工具链，可选导出的 `LinuxMuslToolchain.cmake`。目前要求动态链接 |
| Bionic | `--platform linux --target x64 --linux-libc bionic` | 使用 Bionic 工具链，可选 `LinuxBionicToolchain.cmake`。产物为 Linux 命令行程序，无 Java 宿主 |

两个交叉编译示例文件读取环境变量 `WINDAOT_TARGET`。musl 示例接受 `CC`、`CXX` 或显式 CMake 编译器参数。Bionic 示例通过 `WINDAOT_BIONIC_LLVM` 选择 LLVM 目录，`WINDAOT_BIONIC_API` 默认且最低为 28。也可以用自己的工具链文件。详见 [Linux 架构矩阵](LINUX-ARCHITECTURE-MATRIX.md)、[旧 glibc](LINUX-BOOTSTRAP.md)、[musl](../evaluation/LinuxMusl/README.md)和 [Bionic](../evaluation/LinuxBionic/README.md)。

## 导出时选择运行时行为

| CLI | MSBuild | 作用和默认值 |
| --- | --- | --- |
| `--invariant-globalization true` | `InvariantGlobalization` | 选择不变全球化。普通应用默认 `false` |
| `--predefined-cultures-only false` | `PredefinedCulturesOnly` | 决定不变模式下是否限制命名文化。省略时跟随生效的 `InvariantGlobalization` |
| `--crypto-backend` | `WindAOTCryptoBackend` | 默认 `auto`，别名 `system`。Linux 和 [Store、Phone 8.x](../evaluation/WindowsApps/Crypto/README.md) 可选 `portable`（别名 `mbedtls`）。`openssl` 和 `disabled` 仅限 Linux |
| `--tls-provider` | `WindAOTTlsProvider` | 选择 `SslStream` 的实现，并作为 `X509Chain` 的默认选择。与密钥后端和目标共同决定 |
| `--chain-provider` | `WindAOTChainProvider` | 仅打包的 Windows 应用。单独指定 `X509Chain` 的实现。`system` 仅限 UWP，`mbedtls` 在 8.x 需同时指定 `--crypto-backend portable`，`disabled` 拒绝构建证书链。不会修改 TLS 对端策略 |
| `--portable-http` | `WindAOTPortableHttp=true` | 选择便携 HTTP 传输。桌面 Windows 要求 Vista 或更高版本。`false` 或省略保留该目标的默认传输 |

**全球化和 ICU**　两个全球化选项分别覆盖应用旁同名 `.runtimeconfig.json` 的设置。放开命名文化限制不会恢复被裁剪的区域数据。打包的 Windows 应用要求不变模式，Android r16b 和 riscv64 需要显式启用该模式或由应用配置提供。非 macOS 的 Apple 目标在非不变模式下使用混合全球化。需要区域数据时，除了目标 PAL，还应核对运行环境中的 ICU 或系统区域服务。详见[全球化模式](WIND.md#全球化模式)。

**TLS 和 HTTP**　Windows 桌面、UWP 及带加密 PAL 的 Android 可选 `--tls-provider mbedtls`。Linux、Store 和 Phone 8.x 用 `--crypto-backend portable --tls-provider mbedtls` 选择托管适配器。只指定 `portable` 不会开启托管证书链和流。Linux 的 curl 仍可提供 HTTPS。Apple 的托管 TLS 可选 `system` 或 `disabled`。打包的 Windows 应用默认为 `disabled`，不支持桌面 SSPI。HTTP 由各自的宿主提供。密钥、信任策略和验证范围见[托管 TLS](MANAGED-TLS.md)。

**Windows 打包应用**　仅需 UWP 系统证书链时指定 `--chain-provider system` 即可。若还显式启用 Mbed TLS，该选项不改变握手的自定义根与离线校验要求。8.x 的独立便携链用 `--crypto-backend portable --chain-provider mbedtls`，无须同时启用 TLS。详见[后端与应用分区](WINDOWS-APP-BCL.md#密码运算证书链与-tls)。

**裁剪与诊断**　以下选项通常直接传给 CLI。完整名称与取值见 [Arguments.cs](../src/WindAOT/Arguments.cs) 和 `windaot --help`。

| 用途 | CLI |
| --- | --- |
| 追踪可达性 | `--closure`，与 `--check` 同用时须给出 `--report`。导出时写入 `generated/closure`。参见[依赖报告](DEPENDENCIES.md) |
| 比较裁剪策略 | `--no-ildiet` 跳过 IL 预裁剪。反射元数据另由 `--reflection-trim-level`、`--reflection-discovery`、`--reflection-members` 控制 |
| 补充保留规则 | `--reflection-root`、`--rdxml`、`--descriptor`、`--substitution`。普通 DLL 导出到 Apple 时，MSBuild 也转发 `RdXmlFile` 和 `TrimmerRootDescriptor` 项 |
| 配置代码路径 | `--feature <名称> <布尔值>` 折叠功能开关，不改写应用的 `AppContext` 配置。`--preinitstatics` 在导出时求值受支持的静态初始化器 |
| 缩小体积 | `--compact-typeof` 允许紧凑反射表。`--compact-console` 选择 Windows 的精简 UTF-8 控制台 |
| 控制链接和导出 | `--order` 指定 Windows 或 Apple 链接产物的方法顺序，Apple 静态库不适用。Windows 桌面或 Apple 可用 `--generateunmanagedentrypoints <程序集简单名>` 把具名导出限制到主程序集与列出的应用程序集 |
| 调整代码生成 | `--jobs` 默认 2，`--cpp-unit-kib` 默认 1024。原生并行度另由构建命令指定。兼容选项 `--cpp-standard` 只接受 `11`，省略时同样生成 C++11 |
| 诊断和调试 | `--verbose`、`--stack-trace-line-numbers`。行号来自匹配应用的 portable PDB，可能包含源文件路径 |

## 原生构建与部署

在导出的 CMake 工程根目录运行。下面以已配置好目标编译器的 Ninja 构建为例。交叉编译时给第一条命令加上 `-DCMAKE_TOOLCHAIN_FILE=<工具链文件>`。

```sh
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DDN2CPP_GC_BACKEND=unity
cmake --build build --target app --parallel 2
```

| 构建选择 | CMake | Windows 桌面 `Build.ps1` |
| --- | --- | --- |
| 编译器与链接器 | `CMAKE_C_COMPILER`、`CMAKE_CXX_COMPILER`、`CMAKE_LINKER`。通过编译器驱动链接时，还需按工具链选择链接器 | `-CCompiler`、`-CxxCompiler`、`-Linker` |
| CRT | `CMAKE_MSVC_RUNTIME_LIBRARY` | `-RuntimeLibrary MT`（默认）或 `MD`，`-UcrtLibraryDirectory` |
| 配置和并行度 | 单配置用 `CMAKE_BUILD_TYPE`，多配置在构建时加 `--config Release`。并行度用 `--parallel` | `-Configuration Release` 或 `Debug`，`-Jobs` |
| 发布符号 | `WINDAOT_SYMBOLS`，按目标选 `strip`、`keep`、`separate` | `-Symbols`，MSVC 的 `keep` 和 `separate` 均生成独立 PDB |
| GC 源码 | `DN2CPP_GC_BACKEND` | `-GcBackend unity` 或 `-GcBackend upstream` |
| 导入匹配的预编译运行库 | `DN2CPP_RUNTIME_EXPORT`，传入 `dn2cpp-targets.cmake` 路径 | `-RuntimeExport` |

要编译前面 CLI 导出的 Windows 桌面工程，在仓库根目录运行 `pwsh -File artifacts/options-cli/Build.ps1 -GcBackend unity -Jobs 2`。脚本按导出清单选择架构和最低系统版本。切换兼容的工具链或 CRT 时，可用 `-BuildDirectory` 指定新目录。自定义可执行入口通过 `-NativeMainLibrary` 提供静态库。参见[桌面工具链](../src/WindAOT/templates/build-windows.md)。

**GC**　WindAOT 导出工程要求开启 GC，默认 `unity`，可用 `upstream` 做开发对照。watchOS 和 Windows 8.x 应用包要求 `unity`。预编译运行库需与所选后端一致。进程环境变量 `DN2CPP_GC_INCREMENTAL=0` 或 `1` 控制运行时是否采用增量回收。参见 [GC 构建规则](../runtime/cmake/dn2cpp_gc.cmake)。

**可选库**　生成工程中的 `DN2CPP_USE_CURL`、`DN2CPP_USE_ZLIB`、`DN2CPP_USE_BROTLI`、`DN2CPP_USE_ZSTD` 默认按 `AUTO` 决定。另加的原生代码用到了某个库时可显式设为 `ON`。强制 `OFF` 可能导致需要该库的代码链接失败。启用 curl 不会改变导出时选定的托管 HTTP 路径。

**原生导入与动态加载**　仅 CLI 可用 `--direct-pinvoke 模块名` 或 `--direct-pinvoke '模块名!入口名'` 指定链接时绑定，需同时提供实现。运行时查找的共享库需按目标加载规则部署。Windows 应用包按包依赖图加载，不能传桌面搜索标志或任意文件路径。参见[原生加载实现](../runtime/core/dn2cpp_marshal.cpp)和 [Unix 库名测试](../evaluation/UnixLibrary/Program.cs)。

Linux 工程通过 `runtimePack.palMode` 区分随附归档 `bundled`、内置实现 `builtin` 和需另备原生依赖的 `external`。仅最后一种可按需传 `DN2CPP_NATIVEAOT_PAL_DIR`。它与导出时的 `--external-runtime-pack` 分属两个阶段。显式 `--crypto-backend openssl` 还要求可执行文件旁有匹配摘要的 `libSystem.Security.Cryptography.Native.OpenSsl.so`，以及目标环境可用的 OpenSSL 和 `/proc`。参见 [Linux 构建说明](../src/WindAOT/templates/build-linux.md)。

静态检查可核对目标和导入清单。部署前还要在目标环境实际触发动态加载、全球化和网络调用。交付时保留工程生成的资源、许可和第三方声明。
