# WindAOT Windows x64

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

在本目录打开 PowerShell 7。包含 `windaot.dll` 的托管版需要 .NET 11 运行时。独立原生版直接启动 `windaot.exe`，请保留随包发布的 `framework/` 目录，其中的 DLL 供转换器读取。构建原生工程需要 Visual Studio 的 C++ 桌面开发组件、Windows SDK、CMake 和 Ninja。程序运行端不依赖 .NET。

```powershell
./windaot.exe --version
./windaot.exe ./example/Portability.dll --check --report ./check
./windaot.exe ./example/Portability.dll --target x64 --windows-project ./example.zip
Expand-Archive ./example.zip ./project
pwsh -NoProfile -File ./project/Build.ps1 -Arch x64 -Jobs 2
./project/build-x64/bin/Portability.exe
```

若要转换自己的应用，请替换入口 DLL，保持引用的库位于其旁边。另有文件资源时传入 `--content`。所有输出路径应为未占用的新路径。

```powershell
./windaot.exe D:/test/MyApp.dll -o ./MyAppCpp --target x64 --content D:/test/wind-assets
pwsh -NoProfile -File ./MyAppCpp/Build.ps1 -Arch x64 -Jobs 2
```

使用 x64 主机生成 x86 或 ARM64 应用时，把 `--target` 和 `-Arch` 一起换成 `x86` 或 `arm64`。ARM64 需要对应版本的 MSVC ARM64/ARM64EC 生成工具。部署时使用对应架构的整个 `bin` 目录。

导入 `WindAOT.targets` 可使用显式的 MSBuild 目标 `WindAOT`。用 `WindAOTOutput` 指定新目录，使用 `WindAOTTarget` 选择架构。普通 `Build` 只编译托管项目。

工具和原生工程包含不同的文件，不能混用多个版本的编译器、模板、预编译头或运行库。`SHA256SUMS` 可核对包内文件。

`--check` 只验证转换闭包。`summary.json` 中的 `defaultReturns`、`boundedImports` 以及 `reflection-unrecognized.tsv` 可以用来排查风险。要检查动态反射，可尝试 `--reflection-root "Namespace.Class, Assembly"` 或 `--reflection-trim-level conservative`。这些选项不能让任意运行时类型都具备已编译代码。

Windows 默认使用系统控制台编码。`--compact-console` 适用于愿意换取更小程序、仅需简单 UTF‑8 写入的场景。该模式支持的重载较少。

若要生成 Linux 工程，请在 Linux 或 WSL 中解压对应的 Linux 工具包，运行 `./windaot`，使用 `-o` 生成普通目录。更多选项见 `--help`，其余步骤见生成工程中的 `BUILD.md`。只编译可信输入。

生成的 Windows 工程默认以 Release 构建。`Build.ps1 -Symbols separate` 可将 PDB 单独保存到构建目录的 `symbols/Release` 下。调试原生代码可用 `-Configuration Debug`。

## 从 .NET Android 项目导出 Gradle 工程

在独立副本中构建可信的 `net11.0-android` 应用。除本工具外，这一步还需 Python 3.11+、.NET 11 SDK 和 Android 工作负载、JDK、Android SDK、NDK 和目标 RID 的 .NET 实现包。从解压目录运行以下示例，把项目路径改为自己的副本。捕获目录与导出目录都应选用副本之外的新路径。

~~~text
python -B tools/AndroidSdk/capture_project.py --project-copy D:/test/copy/App.csproj --rid android-x64 --windaot ./windaot.exe --android-project gradle-out sdk-inputs
~~~

脚本执行项目还原、生成 SDK 输入并调用 WindAOT。每次只处理一个 RID。Gradle 构建和签名步骤见导出目录的 `BUILD.md`。已安装的工作负载决定可用 RID。原版 .NET Android SDK 项目接入仍属实验功能，详见包内的 `tools/AndroidSdk/PROJECT.md`。普通 DLL 的 Gradle 工程、共享库和历史 ABI 走单独的[Android 导出流程](https://github.com/YingFengTingYu/WindAOT/blob/main/docs/ANDROID.md)。
