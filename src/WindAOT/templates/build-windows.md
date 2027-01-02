## Windows

安装 Visual Studio 的 C++ 桌面开发组件、Windows SDK 和适用于 Windows 的 C++ CMake 工具。使用 x64 主机交叉编译 ARM64 时，还需安装对应版本的 MSVC ARM64/ARM64EC 生成工具。

在新的 PowerShell 进程运行下列命令。脚本从 `windaot.json` 读取导出时选定的 CPU。更换目标架构时先重新导出。也可以用 `-Arch x64`、`-Arch x86`、`-Arch arm32` 或 `-Arch arm64` 选择匹配的工具链。

```powershell
pwsh -NoProfile -File .\Build.ps1 -Jobs 2
```

实验性 `win-arm` 使用 ARMNT 小端 ABI。桌面程序默认面向 Windows 8（6.2），可显式指定 `--min-os 6.3` 或 `--min-os 10.0`。请在 VS 2022 v143 的 x64 到 ARM 开发者环境中使用含 ARM32 库的 SDK（例如 10.0.22621.0），保留编译器的默认 ARMv7 Thumb-2 和 VFPv3 设置。需要匹配的 `um/arm` 和 `ucrt/arm` 库。实际运行仍要求系统提供所用 API 并允许该桌面程序启动。Windows RT 会检查桌面程序的签名级别。创建应用包时请使用独立的 `store` 或 `uwp` 模型。

普通桌面程序在 x86 和 x64 上默认面向 Windows 7（6.1），ARM32 默认 6.2，ARM64 默认 10.0。使用 `--min-os` 重新导出可调整版本，例如 `--target x86 --min-os 5.1` 或 `--target x64 --min-os 5.2`。XP 还需要兼容的编译器、运行库和系统 API。脚本和 CMake 会检查导出时选择的版本。

XP x86 以 SP3 为基线，XP Professional x64 以 SP2 为基线。XP 请使用默认的桌面 HTTP 传输，`--portable-http` 所用的 curl 要求 Vista 或更高版本。Vista 用 `--min-os 6.0`。这些目标默认优先选择 v141，显式选择 `--windows-toolset v141_xp` 时，Ninja 使用 v141 编译器系列，SDK 与 UCRT 分别选择。此选项不安装组件，也不隐式切换到 Windows 7.1A SDK。可将 `WINDAOT_V141_ROOT` 指向包含 `bin`、`include` 和 `lib` 的 MSVC 版本目录。

例如，使用 MSVC 14.16、`--windows-sdk 10.0.26100.0` 的头文件及 UM 库和 SDK 10.0.17763 的静态 UCRT。下面的目录应包含 `x86\libucrt.lib` 或 `x64\libucrt.lib`。新版静态 UCRT 可能直接导入 XP 没有的函数。

```powershell
$env:WINDAOT_LEGACY_UCRT_ROOT = 'C:\Program Files (x86)\Windows Kits\10\Lib\10.0.17763.0\ucrt'
.\Build.ps1 -Arch x86 -RuntimeLibrary MT -Jobs 2
```

`-UcrtLibraryDirectory` 可直接指定当前架构的 UCRT 库目录，优先于环境变量。`-CCompiler`、`-CxxCompiler` 和 `-Linker` 可分别指定兼容的编译器、链接器路径。请在匹配架构的开发者环境中提供所需的头文件与库。`-RuntimeLibrary MT` 使用静态 CRT（默认），`MD` 使用动态 CRT，后者需要目标系统已部署相容的运行库。切换架构、最低版本、工具链或 CRT 时请使用新的构建目录，并重建预编译运行时。

XP 上使用默认桌面 HTTP 传输。内置 libcurl 需要 Vista 及以上版本。构建后请检查 PE 报告的直接导入、延迟导入和未确认项，并在目标系统上连同原生依赖一起验证。PE 版本号不包含 SP 级别。

MSVC 19.16 在优化个别大型方法时可能长时间停留在同一源文件，或报告内部错误 C1001。定位出问题的生成文件后，可以只对该文件关闭优化。以下示例中的文件名需要按当前导出结果替换。

```powershell
.\Build.ps1 -UnoptimizedSource generated_b25.cpp -Jobs 1
```

此选项只接受当前桌面应用参与编译的生成文件名。它对选中的文件使用 `/Od` 并停用预编译头，其他源文件和运行时保留原编译选项。CMake 对应变量为 `WINDAOT_MSVC_UNOPTIMIZED_SOURCES`，多个文件用分号分隔。重新导出后文件编号可能变化，请重新核对。传入 `-UnoptimizedSource @()` 可清空同一构建目录中的设置。

Windows 7 的 x86 和 x64 工程未指定工具集时，如果当前环境为 v145，脚本优先选用已安装的 v143。v145 的静态标准库可能直接导入 Windows 8 才提供的 `GetSystemTimePreciseAsFileTime`。可将 `WINDAOT_V143_ROOT` 指向独立安装的版本目录（包含 `bin`、`include`、`lib`，如 `VC\Tools\MSVC\14.44.35207`）。切换工具集时请使用新的构建目录。显式指定的 `--windows-toolset` 优先。

若需要切换工具集，脚本优先搜索适用的 `WINDAOT_V141_ROOT` 或 `WINDAOT_V143_ROOT`。需要另找 SDK 时，先查开发者环境的 `WindowsSdkDir`，再查标准安装目录。可通过 `-GcBackend unity`（默认）或 `-GcBackend upstream`（开发对照）为新构建选择 GC 源码。此参数与运行时的增量回收开关 `DN2CPP_GC_INCREMENTAL=0/1` 分开。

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

## Windows 原生 DLL

对于没有 `Main` 的 `OutputType=Library`、`NativeLib=Shared` 项目，导出时使用
`--platform windows --target x64 --windows-library`。如需传递项目的运行时开关，
可在托管构建时启用 `GenerateRuntimeConfigurationFiles`，将生成的
`.runtimeconfig.json` 与程序集放在一起。导出器需要至少一个带明确
`EntryPoint` 的 `UnmanagedCallersOnly` 方法。构建命令仍为 `.\Build.ps1`。

从原生宿主通过 `LoadLibraryW` 和 `GetProcAddress` 调用相应的 C 接口。
第一次调用时，DLL 会固定自身并初始化运行时和托管模块。此后调用
`FreeLibrary` 不能卸载托管映像，进程结束时由系统回收资源。

以 `--min-os 5.2` 生成供 XP Professional x64 SP2 动态加载的 DLL 时，
请使用该 DLL 构建的运行时。可执行文件的预编译运行时与它的线程存储方式不同。
XP 不会为 `LoadLibraryW` 新加载的 DLL 分配静态 TLS。WindAOT 在此配置使用
动态 TLS 和显式模块初始化同步，并检查最终 DLL 的 TLS 目录。
自带的原生代码或静态库也要避免依赖静态 TLS。此配置关闭 MSVC 的
`/Zc:threadSafeInit`，原生代码中的动态局部静态初始化若有并发访问，
请用 `std::call_once` 等方式同步。
