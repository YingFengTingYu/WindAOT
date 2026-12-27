# 构建 Windows 原生程序

以下命令从 legacy 分支根目录执行。转换机需要 .NET 10 运行时和支持 net10.0 的 SDK，原生构建机需要 CMake、Windows SDK 和相应位宽的 C++ 工具链。示例使用仓库内的 [Smoke](../tests/Smoke/Program.cs)。

## 转换和运行

```powershell
dotnet build WindAOT.slnx -c Release
$tool = 'src/WindAOT/bin/Release/net10.0/WindAOT.dll'
$dll = 'tests/Smoke/bin/Release/net10.0/Smoke.dll'
dotnet $dll
dotnet $tool $dll --platform windows --target x64 --check
dotnet $tool $dll --platform windows --target x64 -o artifacts/windows-x64
cmake -S artifacts/windows-x64 -B artifacts/build-x64 -A x64
cmake --build artifacts/build-x64 --config Release --target program
& ./artifacts/build-x64/Release/program.exe
```

使用自定义程序时，保留其相邻的依赖程序集。可重复传入 `-r` 添加搜索目录。程序读取的文件需要放在其实际使用的位置。只运行可信输入。

## 在一份压缩包中导出两种位宽

```powershell
dotnet $tool $dll --windows-project artifacts/Smoke.zip
Expand-Archive artifacts/Smoke.zip artifacts/Smoke
cmake -S artifacts/Smoke -B artifacts/Smoke/build-x64 -A x64
cmake --build artifacts/Smoke/build-x64 --config Release --target app
cmake -S artifacts/Smoke -B artifacts/Smoke/build-x86 -A Win32
cmake --build artifacts/Smoke/build-x86 --config Release --target app
& ./artifacts/Smoke/build-x64/bin/Release/Smoke.exe
& ./artifacts/Smoke/build-x86/bin/Release/Smoke.exe
```

原生程序的后两行分别报告指针宽度和字节序。x64 输出 `8`、`True`，x86 输出 `4`、`True`。附带资源时可在生成压缩包的命令中添加 `--content ./assets`，传入已有的目录。请为每次转换选择新的输出路径。

## 工程布局

- `program.cpp` 定义入口、类型表、静态数据与共享状态。`program.hpp` 提供公共声明，`unit_*.cpp` 包含各方法体。默认每 1,000 个方法一组。对小项目可传 `--unit-size 0`。CMake 在支持时为方法单元启用预编译头。
- Windows 可执行程序还会提取 PE 资源目录中以数字标识的图标、图标组、版本和应用清单（RT_ICON、RT_GROUP_ICON、RT_VERSION、RT_MANIFEST），保留资源语言。存在这些数据时会生成 `application.res`。它随 CMake 项目链接，分发 EXE 时不需要另带。用 MSVC 手工链接时传入这个文件，已有进程清单时加 `/MANIFEST:NO`。用 MinGW-w64 手工链接时先用匹配位宽的 `windres -J res -O coff -i application.res -o application.res.obj` 转成目标文件。这个步骤只处理列出的资源，不迁移自定义命名资源、程序签名或任意 PE 节。
- `WINDAOT_GUI` 默认沿用输入程序集的 GUI 属性。向 CMake 传 `-DWINDAOT_GUI=OFF` 可以生成控制台程序。Windows 入口使用 UTF-16 参数，支持含空格和中文的路径。
- MSVC 使用静态 CRT。MinGW-w64 请使用支持 C++11 线程库的编译器。生成的 CMake 工程负责系统库和 Unicode 入口。若手工分文件编译，须对所有单元使用一致的编译选项，入口单元不应复用方法单元的预编译头。

### 实时观察诊断版

启用 `WINDAOT_DIAGNOSTICS` 构建后，在子进程的环境中设置 `WINDAOT_PROFILE=1` 就能在退出时获取计数。若清单含 `liveProfile: true`，可再设置 `WINDAOT_WATCH`，值为逗号分隔的 `windaot.json` 中 `methods` 数组下标，从 0 开始，总长度小于 2,048 个 ASCII 字符。每次进入选中的方法时，标准错误输出一行 `[WindAOT-live] 编号`。重定向时需及时读取标准错误流。测试实现见 [LiveProfile.cs](../tests/Verify/LiveProfile.cs)。这只用于观察执行，默认 CMake 构建不包含调用计数代码。

### 用 MinGW-w64 复核 C++11

以下示例在 Linux 或 WSL 上从单个目标的生成目录构建。需要 CMake、Ninja、MinGW-w64 POSIX 线程版 G++ 和对应位宽的 `windres`。可把源码目录放在 Linux 文件系统中以减少编译期间的跨文件系统访问。选用双架构工程时，`source` 分别指向解压后的 `x64` 或 `x86` 子目录。

```bash
source=./x64
target=x86_64-w64-mingw32
build=./build-mingw-x64
cmake -S "$source" -B "$build" -G Ninja \
    -DCMAKE_SYSTEM_NAME=Windows -DCMAKE_BUILD_TYPE=Release \
    -DCMAKE_CXX_COMPILER="$target-g++-posix" -DCMAKE_RC_COMPILER="$target-windres" \
    -DCMAKE_CXX_FLAGS_RELEASE="-O2 -DNDEBUG -pedantic-errors -ffunction-sections -fdata-sections" \
    -DCMAKE_EXE_LINKER_FLAGS="-Wl,--gc-sections" -DCMAKE_EXPORT_COMPILE_COMMANDS=ON \
    -DWINDAOT_DIAGNOSTICS=ON -DWINDAOT_GC_STATS=OFF
cmake --build "$build" --target program --parallel 2
grep -q -- '-std=c++11' "$build/compile_commands.json"
```

x86 编译器前缀使用 `i686-w64-mingw32`。更改架构、编译器、公共头或运行库版本后请使用独立的构建目录。参见[源码与 PE 核对方法](testing.md)及[功能验证](windows-checks.md)。
