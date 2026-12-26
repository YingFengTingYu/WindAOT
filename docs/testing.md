# 如何验证生成结果

> 这份历史说明省略了外部样例。当前可复现的步骤见 [legacy 文档](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。

所有命令从 WindAOT 根目录执行。测试驱动和转换器都用 C# 实现，验证阶段还会启动 .NET、原生编译器和目标程序。只应对自己信任的输入运行验证。

## 开发时按功能验证

日常优先测试 Windows x64。下例只构建转换器、验证驱动和所改功能的两个输入项目。用 `--no-diagnostics` 覆盖发布版内联路径。定位异常时可删掉此选项，诊断版和无诊断版的输出各自保存。测试 `SocketFlow` 时还要先构建 `tests/Loopback`。

```powershell
dotnet build tests/Verify -c Release -p:BuildTestInputs=false
dotnet build tests/JsonData -c Release
dotnet build tests/Streams -c Release
dotnet tests/Verify/bin/Release/net10.0/Verify.dll --windows --targets x64 --projects JsonData,Streams --no-diagnostics --stress
```

完整功能验收可参考 [Windows x64 用例](windows-checks.md)。重要功能或版本收尾时，再执行相应的跨架构矩阵。

## 0.2.0-preview.5 验证范围

| 配置 | 测试组合 | 说明 |
| --- | ---: | --- |
| portable，Windows MSVC | 26 | x64 和 x86 各 13 个程序 |
| portable，Linux GCC 13 严格 C++11 | 91 | x64 直接运行，另六个目标使用 QEMU 用户态模拟 |
| portable，WASI SDK 35 严格 C++11 | 13 | wasm32 模块在 Wasmtime 上运行 |
| portable，Linux x64，ASan 和 UBSan | 13 | 开启 GC 压力模式 |
| windows，Windows MSVC | 28 | x64 和 x86 各 14 个项目 |

以上共 171 个程序与目标组合，均使用 GC 压力模式。大端测试使用 Linux PowerPC 和 PowerPC64 ABI。另行检查了两组 ELF 文件头，Smoke 在 qemu-ppc 上的最后两行是 `4` 和 `False`。小端 PowerPC64 和 WebAssembly 的构建命令、工具版本及结果见[补充目标](portable-targets.md)。测试没有覆盖浏览器、游戏主机或嵌入式实机。

## 检查生成源码

构建解决方案后，传入普通输出目录、单目标源码 ZIP 或 `--windows-project` 生成的双目标 ZIP。检查过程直接读取源码和清单，无需加载游戏 DLL 或调用原生编译器。

```powershell
$verify = "tests/Verify/bin/Release/net10.0/Verify.dll"
dotnet $verify --audit-sources artifacts/hello
dotnet $verify --audit-sources artifacts/MyGame.zip
```

命令输出 JSON。每个目标应有相等的 `Methods`、`Declarations` 和 `Definitions`。检查器会核对生成文件的 SHA-256、翻译单元数、每个方法唯一的声明与定义及其 C++ 签名。双架构工程还会核对 ZIP 中的文件清单、输入模块标识和目标平台。校验值可以用来发现文件损坏，来源可信度需要另行确认。这项检查只核对文件与清单的一致性。方法行为由下述编译和运行对照测试覆盖。

### 检查 Windows EXE

```powershell
dotnet $verify --audit-image .\artifacts\MyGame\x64 .\artifacts\MyGame\build-x64\bin\Release\MyGame.exe
```

第一个参数是含有 `windaot.json` 的 Windows 单目标源码目录，第二个参数是构建好的可执行文件。可用于默认关闭诊断的 CMake 产物。命令不会运行 EXE。它验证 PE 机器类型、位数、窗口或控制台子系统和 CLR 数据目录，列出常规导入表，检查其中的 .NET 运行库引用。如果工程有 `application.res`，还会按资源种类、编号、语言和内容比较链接结果。

## 本机快速验证

需要 .NET 10 运行时、.NET 10 或 11 SDK。在 Windows 上安装 Visual Studio 的 x86/x64 C++ 工具和 Windows SDK。驱动通过 vswhere 寻找 MSVC。在 x64 Linux 上需要 g++。

```powershell
dotnet build WindAOT.slnx -c Release
dotnet run --project tests/Verify -c Release --no-build -- --targets x64 --stress
```

默认包含九个程序和一组转换失败测试。Windows 省略 `--targets` 会同时验证 x64 和 x86。`--stress` 让目标运行时在每次托管分配前执行 GC，以便及早发现失效引用。省略该参数可以使用正常回收阈值。`--projects Abi,Buffers` 可以单独复测字节序和内存读写。

每个独立程序都先由宿主 .NET 运行，再由 WindAOT 转换、编译并执行。驱动要求两次均正常退出，并在统一换行后逐字比较标准输出。Smoke 的后两行根据目标指针位宽和字节序指定预期值。Physics 使用 C++ 宿主直接检查返回码、数值、错误和重置行为。

| 项目 | 重点 |
| --- | --- |
| Smoke | 循环、中文输出、目标指针宽度和字节序 |
| Core | 静态初始化、紧凑布局、泛型字段、递归、引用保活、参数覆盖、内联与回退、异常副作用 |
| Dispatch | 跨程序集、虚方法、接口、受约束调用、委托、装箱、空的托管指针实参 |
| Buffers | 协变数组、切片、可写及只读 Span 枚举、重叠区间字节序转换、泛型比较器、内部指针、ASCII、UTF-8 和两种字节序的 UTF-16 |
| Abi | 带原生整数的紧凑结构体、非对齐读写、双端序读写失败路径、字段偏移 |
| Collections | 列表、迭代、字符串和格式化 |
| Maps | 字典、冲突与扩容、可空值和装箱 |
| Numeric | 196 组 32 位整数组合、121 组 64 位整数组合、19 个浮点边界值 |
| Wide | Int128、UInt128、六种 Math.BigMul、跨字移位、有符号除余异常、Half、BigInteger、Stack、未对齐读写和双端序转换 |
| Physics | 静态库双向调用，含原生指针、ref、托管异常和状态重置 |
| Reject | 不可达调用、错误定位、错误 ABI、带引用的数据布局、重复生成、用户文件保护 |

Abi 对 `Pack = 1` 的 Packet 同时验证运行结果和 `windaot.json`。32 位下四个字段的偏移为 0、1、5、13，总长 15 字节。64 位下偏移为 0、1、9、17，总长 19 字节。用例故意让 64 位字段位于非对齐地址。

## Windows 平台回归

preview.5 还将当时的 14 个 Windows 项目和 `Dispatch` 分别在 x64、x86 的无诊断配置上复测，全部通过。此项与上面的 171 组分开统计。preview.6 另增加了 `Concurrent`，验证队列快照、并行循环、异常和取消。

`AsyncFlow` 对照检查计时器启动、暂停、继续、重新开始和复位，等待前及等待中的任务取消，超过 32 位有符号毫秒数的可取消延时，12 层嵌套等待和 40 次连续任务提交。使用 `--projects AsyncFlow` 可以只运行这个项目。

```powershell
dotnet build WindAOT.slnx -c Release
dotnet tests/Verify/bin/Release/net10.0/Verify.dll --windows --targets x64,x86 --stress
```

覆盖 Win32 导入、非托管调用约定、COM、泛型协变与分块链接、引用和句柄、后台线程、延续、取消与带超时等待、文件、压缩、JSON 对象更新、转义及流写入、反射读写、区域设置和种子随机数。`Workers` 除了锁、线程和回收，还会在入口返回后检查前台线程是否完成，并反复在后台线程被唤醒时制造一个未处理的异常，要求错误信息和进程退出码 134 一致。`SocketFlow` 使用本地回环服务。可用 `--projects WinInterop,Workers,Platform` 选择子集。

`Workers` 还会单独生成一份不带 `--trace-il` 和 `WINDAOT_DIAGNOSTICS` 的程序。验证器确认循环内的短方法已使用内联辅助函数，再运行三次双线程用例。一种循环包含这个内联调用，另一种只读取 `Volatile` 标记。两者都必须在进入 `Join` 之前读到另一线程的写入，以免等待时释放堆锁掩盖循环中遗漏的线程检查。

## 可选的真实程序集和 .NET 11

## 从 Windows 运行 Linux 交叉验证

默认 WSL 发行版中需有相应的工具链、目标静态库和 QEMU 用户态模拟器。下面的 `$tests` 和 `$verify` 沿用上一节的变量。没有可选项目时可删除 `--projects $tests`，也可以从 `$tests` 里删去对应的项目名。如果直接在 x64 Linux 上运行驱动，删除 `--wsl`。

```powershell
dotnet $verify --wsl --stress --projects $tests --targets x64,x86,ppc32,arm32,arm64,ppc64
dotnet $verify --wsl --stress --projects $tests --targets x64 --sanitize
```

使用 WSL 时，验证器在 Linux 的 `/tmp` 下创建独立的临时输出文件，链接完成后将二进制复制到测试目录，最后清理临时文件。这个过程避免链接器逐项改写 Windows 挂载目录中的大文件。

可以在命令末尾添加 `--sysroot /绝对路径/工具链根目录`，让驱动从独立目录的 `usr/bin` 和 `usr/lib/x86_64-linux-gnu` 读取编译器和库。该路径在 Linux 内部解析。使用 sysroot 时，x64 编译器名称为 `x86_64-linux-gnu-g++`。普通系统安装可直接用 `g++`。

| 目标 | 编译器 | 执行方式 |
| --- | --- | --- |
| x64 | g++ | Linux x86-64 |
| x86 | i686-linux-gnu-g++ | qemu-i386 |
| ppc32 | powerpc-linux-gnu-g++ | qemu-ppc |
| arm32 | arm-linux-gnueabihf-g++ | qemu-arm |
| arm64 | aarch64-linux-gnu-g++ | qemu-aarch64 |
| ppc64 | powerpc64-linux-gnu-g++ | qemu-ppc64 |
| ppc64le | powerpc64le-linux-gnu-g++ | qemu-ppc64le |
| wasm32 | WASI SDK clang++ | wasmtime run |

GCC 使用 `-std=c++11 -pedantic-errors -fno-exceptions -fno-rtti -ffp-contract=off`，交叉目标使用静态链接。`--sanitize` 仅用于 Linux x64，开启 AddressSanitizer 和 UndefinedBehaviorSanitizer。Windows MSVC 使用 `/std:c++14 /permissive- /GR- /EHs-c-`，C++11 标准兼容性由 GCC 验证。

测试目录位于 `artifacts/verify-v1/{host,wsl,asan}/配置/目标/项目`。生成的 `program.cpp`、`wind_rt.hpp`、清单及程序均保留，可独立检查。测试代码位于 [tests/Verify](../tests/Verify)。

## 旧版程序集输入

[Compat](../tests/Compat/Compat.csproj) 复用 Core 的源码，需要 .NET Framework 4.8 和 .NET Standard 2.1 的引用程序集。这是一项可选的代码生成检查。

```powershell
dotnet build tests/Compat -c Release
$tool = "src/WindAOT/bin/Release/net10.0/WindAOT.dll"
foreach ($tf in "net48","netstandard2.1","net10.0") {
    $ext = if ($tf -eq "net48") { "exe" } else { "dll" }
    dotnet $tool "tests/Compat/bin/Release/$tf/Compat.$ext" --entry Probes.Program::Main --target ppc32 -o "artifacts/compat/$tf"
}
Get-FileHash artifacts/compat/*/program.cpp,artifacts/compat/*/wind_rt.hpp
```

本轮三种输入生成的 `program.cpp` 和 `wind_rt.hpp` 分别逐字节一致，并与已执行的 ppc32 Core 示例一致。该结果只说明这里使用的 IL 和 API 在这几种输入下兼容。
