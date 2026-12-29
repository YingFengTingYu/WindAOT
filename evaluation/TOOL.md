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
