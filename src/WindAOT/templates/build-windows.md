## Windows

安装 Visual Studio 的 C++ 桌面开发组件、Windows SDK 和适用于 Windows 的 C++ CMake 工具。使用 x64 主机交叉编译 ARM64 时，还需安装对应版本的 MSVC ARM64/ARM64EC 生成工具。

在新的 PowerShell 进程运行下列命令。脚本从 `windaot.json` 读取导出时选定的 CPU。更换目标架构时先重新导出。也可以用 `-Arch x64`、`-Arch x86`、`-Arch arm32` 或 `-Arch arm64` 选择匹配的工具链。

```powershell
pwsh -NoProfile -File .\Build.ps1 -Jobs 2
```

实验性 `win-arm` 使用 Windows 10.0 ARMNT 小端 ABI。请在 VS 2022 v143 的 x64 到 ARM 开发者环境中使用含 ARM32 库的 SDK（例如 10.0.22621.0），保留编译器的默认 ARMv7 Thumb-2 和 VFPv3 设置。需要匹配的 `um/arm` 和 `ucrt/arm` 库。默认生成的 Win32 程序需要支持 ARM32 和所用 API 的系统，不能通过调整 PE 版本部署到 Windows RT 或 UWP。

默认使用 Release。显式传入 `-Configuration Debug` 可调试原生代码。
发布构建使用 `-Symbols keep` 或 `-Symbols separate` 都会让 MSVC 生成独立的 PDB。
调试文件位于构建目录内的 `symbols/<配置>`，不进入 `bin`。

脚本使用 Ninja。将 `build-<架构>/bin` 整个目录复制到目标设备上运行。每种架构应使用独立的构建目录。工具链默认使用静态 CRT。CMake 请求 C++11，MSVC 使用其可用的最低方言。

使用 Visual Studio 2026 生成器构建 ARM64 工程时，在支持该生成器的 CMake 中运行以下命令。

```powershell
cmake -S . -B vs-arm64 -G "Visual Studio 18 2026" -A ARM64 -T host=x64
cmake --build vs-arm64 --config Release --target app --parallel 2
```
