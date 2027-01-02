# WindAOT

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发。**本项目的目的仅是适配更老的平台**，让可达的 .NET IL 能在使用 C++11 工具链、32 位指针或大端字节序的目标上编译运行。

转换器、IL 裁剪器和原生运行库来自 dn2cpp。移植起点为 [上游提交 564fa476](https://github.com/takuma-komatsu/dn2cpp/tree/564fa476f8d61ed9456810187c5aa089b540f98d)。感谢 Takuma Komatsu 和上游贡献者。请保留 [MIT 许可证](LICENSE) 和随附的第三方许可。

## 从源码选择目标 BCL

源码版使用[统一目标包](tools/Bcl/README.md)。默认基线为 .NET 11.0.1。把完整的 `packs/` 随工具安装，或传 `--runtime-pack` 选择受控目录。独立维护的微软原包或自建实现可使用 `--external-runtime-pack` 和自己的清单。每个目标独立导出。Windows 和 Linux 默认 x64，Apple 默认 ARM64，Intel Mac 上的 macOS 和模拟器默认 x64。以下已发布工具包的说明仍适用于各自的版本。

证书链和流式 TLS 默认使用目标系统实现。需要选择其他后端时，请先核对[支持的策略和平台实测范围](docs/MANAGED-TLS.md)。

## 使用自举工具包

从 [GitHub Releases](https://github.com/YingFengTingYu/WindAOT/releases) 选择与运行编译器的主机匹配的 `selfhost` 包，下载同一版本的 `SHA256SUMS`。包中的编译器由 WindAOT 自身生成。转换随包示例时无需安装 .NET。要从 C# 源码构建自己的托管项目，仍需要相应的 .NET SDK。

| 主机 | 文件名后缀 | 使用说明 |
| --- | --- | --- |
| Windows x64 | `-win-x64-selfhost.zip` | [PowerShell、MSVC 和 MSBuild](evaluation/TOOL.md) |
| Linux x64 | `-linux-x64-selfhost.tar.gz` | [命令行与 CMake](evaluation/TOOL-linux.md) |

在 Windows 上用 `Get-FileHash -Algorithm SHA256`，在 Linux 上用 `sha256sum`，核对归档与清单中对应文件的哈希。将归档解压到空目录，保留转换器读取的 `framework/` 及其他随包文件。上表列出的是运行编译器的主机。生成应用时，可用 `--target` 选择目标架构，编译 C++ 时还需相应平台的工具链。

## 从源码试用

以下示例从仓库根目录构建 [Portability](evaluation/Portability/Program.cs)。为便于首次试用，工具只带当前目标的微软官方 CoreCLR 11.0.1 包。`pack.py` 需要 Python 3.11+，会先检查本地 NuGet 缓存。`--download` 允许将缺少的锁定文件下载到指定目录，离线时可以去掉。已有[完整目标包](tools/Bcl/README.md)时可跳过创建步骤，将 `WindAOTBclBundle` 指向其根目录。工具和 `packs/` 可一起移动。

Windows x64 需要 .NET 11 SDK、C++ 桌面工具链、CMake 和 Ninja。使用 PowerShell 7 运行以下命令。

```powershell
python -B tools/Bcl/pack.py create --target win-x64 --download artifacts/bcl/packages --out artifacts/example-bcl
dotnet build src/WindAOT -c Release -o artifacts/tool "-p:WindAOTBclBundle=$((Resolve-Path artifacts/example-bcl).ProviderPath)"
python -B tools/Bcl/pack.py verify artifacts/tool/packs
dotnet build evaluation/Portability -c Release -o artifacts/example
./artifacts/tool/windaot.exe ./artifacts/example/Portability.dll --check --report artifacts/check
./artifacts/tool/windaot.exe ./artifacts/example/Portability.dll --target x64 -o artifacts/cpp
pwsh -NoProfile -File artifacts/cpp/Build.ps1 -Arch x64 -Jobs 2
./artifacts/cpp/build-x64/bin/Portability.exe
```

在 Linux x64 或 WSL 安装 .NET 11 SDK、GCC、CMake 和 Ninja 后，可在仓库根目录运行同一个示例。已有 Linux 工具包时请参阅[解压与运行说明](evaluation/TOOL-linux.md)。

```sh
python3 -B tools/Bcl/pack.py create --target linux-x64 --download artifacts/bcl/packages --out artifacts/example-bcl
dotnet build src/WindAOT -c Release -o artifacts/tool "-p:WindAOTBclBundle=$PWD/artifacts/example-bcl"
python3 -B tools/Bcl/pack.py verify artifacts/tool/packs
dotnet build evaluation/Portability -c Release -o artifacts/example
./artifacts/tool/windaot ./artifacts/example/Portability.dll --target x64 -o artifacts/cpp
cmake -S artifacts/cpp -B artifacts/build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/build --target app --parallel 2
./artifacts/build/bin/Portability
```

首次试用请选用新的输出目录。转换工具在宿主机运行，生成的原生程序不依赖目标机安装 .NET。部署时请保留整个输出目录，包括资源和许可证。

在 Mac 上可从[Apple 构建指南](docs/APPLE.md)开始。普通 `net11.0` 应用直接使用 DLL，macOS、iOS、Mac Catalyst 和 tvOS 也支持通过原项目的 .NET 11 工作负载接入 AppKit 或 UIKit。visionOS 和 watchOS 使用普通 DLL 与原生宿主。两种入口均支持 WindAOT portable BCL、CMake 和 Xcode。该功能尚未发布。

## 适配范围

| 方向 | 关注点 |
| --- | --- |
| 较早的 C++ 工具链 | C++11 语法、无原生 128 位整数时的算术、可移植的浮点格式化 |
| 32 位目标 | 指针宽度、结构体布局、原生调用约定和系统接口 |
| 大端目标 | 静态初始化数据、窄整数取址、序列化和字节顺序 |
| macOS | ARM64、x64 的可执行文件、应用包、静态库与动态库 |
| iOS | ARM64 设备和 ARM64、x64 模拟器，支持应用包、设备 IPA 与原生库。历史 SDK 另有 [ARMv6、ARMv7 与 ARM64 真机验证](evaluation/Apple/LEGACY.md#ipad-mini-4-真机验证) |
| Mac Catalyst | ARM64、x64，支持普通程序集与 `net11.0-maccatalyst` 原项目 |
| tvOS | ARM64 设备和 ARM64、x64 模拟器，支持普通程序集与 `net11.0-tvos` 原项目 |
| visionOS | ARM64 设备与模拟器，使用 UIKit 宿主和各自的原生 PAL |
| watchOS | arm64、arm64_32（AArch64 ILP32）、历史 armv7k 设备，按 SDK 选择 ARM64、x64 或历史 i386 模拟器 |
| Android | 默认四种 ABI，r16b 可选七种。主线另有[实验性 riscv64](evaluation/AndroidRiscv64/README.md)，要求单独的 .NET 11 实现包与 API 35 工具链 |
| Linux musl（实验） | `--linux-libc musl`，x64、ARM64、ARM32、x86、RISC-V64、s390x、PPC64（ELFv2）、PPC64LE、LoongArch64、ARMv5/ARMv6 soft-float、MIPS64 N64 大小端、MIPS32 O32 大小端的五项核心运行测试已全部通过；需匹配的 musl 工具链与目标 BCL |

程序按入口分析可达方法，尽量沿用微软框架的原始 IL。动态反射、运行时构造的泛型、系统接口和平台相关 ABI 仍有覆盖限制。`--check` 通过后还需要实际构建和运行。MSVC 使用其可用的最低标准模式，严格 C++11 兼容性另用 GCC 验证。

- [命令行、诊断和跨平台构建](docs/WIND.md)
- [原生编译器发布、自举与打包](docs/WIND.md#原生编译器与托管版对照)
- [Windows 多架构验证](evaluation/CheckWindowsTargets.ps1) 与 [运行时回归](evaluation/CheckRuntime.ps1)
- [Windows 应用包、UWP、Store 和 Phone 验证](evaluation/WindowsApps/README.md)
- [Linux 同一份 IL 的三方对照](evaluation/check_linux.py) 与 [Linux 工具包验收](evaluation/check_linux_package.py)
- [Linux 交叉编译和 QEMU 运行验证](docs/WIND.md#linux-交叉编译与运行) 与 [20 个 Linux 目标的验证记录及限制](docs/LINUX-ARCHITECTURE-MATRIX.md)
- [Apple 原生构建与运行记录](evaluation/Apple/README.md)、[四个扩展平台与 Flipside 回放](evaluation/Apple/EXPANDED.md)、[PAL 与 TLS 验证](evaluation/ApplePal/README.md) 和 [AppKit、UIKit 与原生绑定](evaluation/AppleSdk/README.md)
- [Linux musl 目标配置和实际运行矩阵](evaluation/LinuxMusl/README.md)（独立于 glibc，不改变旧目标默认行为）
- [Android Studio 工程和 APK 验收](evaluation/AndroidProject/README.md) 与 [导入单个 SDK Activity](evaluation/AndroidActivity/README.md)
- [从现有 .NET Android 项目导出 Gradle 工程](evaluation/AndroidSdk/PROJECT.md) 与 [Java 回调和对象身份测试](evaluation/AndroidSdkPeer/README.md)（主线实验功能，晚于 0.3.0-preview.1）
- [Android 目标配置与窗口宿主](docs/ANDROID.md) 和 [绘制、触摸、输入法与后台恢复样例](evaluation/AndroidWindow/README.md)
- [上游 dn2cpp 项目](https://github.com/takuma-komatsu/dn2cpp)
- [旧版 WindAOT 0.2 系列](https://github.com/YingFengTingYu/WindAOT/tree/legacy)
