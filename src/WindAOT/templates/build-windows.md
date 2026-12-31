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

## 自定义原生入口

Windows x64 桌面控制台程序可在导出时指定 `--custom-native-main executable` 或
`--custom-native-main shared`。导出器直接读取程序集，需按项目的
`CustomNativeMain` 和 `NativeLib` 配置显式选择模式。生成的 `windaot.json`
用 `customNativeMain` 记录该选项。

- `executable` 对应 `CustomNativeMain=true` 且 `NativeLib` 为空。用
  `pwsh -NoProfile -File .\Build.ps1 -NativeMainLibrary C:\host\entry.lib`
  指定含 `wmain` 的静态库。也可在 CMake 配置时传入
  `-DWINDAOT_NATIVE_MAIN_LIBRARY:FILEPATH=C:/host/entry.lib`。使用与工程匹配的
  CPU 和 CRT，Release 默认使用 `/MT`。
- `shared` 对应 `CustomNativeMain=true` 且 `NativeLib=Shared`。
  正常构建得到 DLL，由原生程序加载，并在进程存续期间保留。

宿主通过 C 链接的 `int __managed__Main(int argc, wchar_t** argv)` 调用托管入口一次，
将程序名放入 `argv[0]`。托管 `Main(string[] args)` 收到后续参数。
原生宿主也可以先调用带有明确 `EntryPoint` 的 `UnmanagedCallersOnly` 方法。
首次进入时运行模块初始化，托管入口正常结束后将退出值返回给宿主。
