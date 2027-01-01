# 合并主线后的 Windows x64 基础回归

本次只检查集成后的正确性。2027 年 1 月 1 日的[性能数据](README.md)仍对应各自的改动和对照，本次没有重测性能。

## 检查范围

- 验证代码为 `5ff17b255ec44e4ab3a205866321e22353649044`，树为 `99a62f04b6e4e0dba8e6239c8284346683b9e23a`。两个父提交分别是性能分支 `2f71d1ba` 和主线 `2a16da0a`。共同基线为 `e1075bea`。
- 主线新增 31 个提交，修改 72 个路径。性能分支修改 256 个路径。只在单边改动的路径都与相应父提交一致。Git 自动合并了三个共同修改的文件，逐段检查了运行时 CMake 中 Bionic 的 GC、Zstd 和 32 位时间配置，项目导出中的 musl 与 Bionic 工具链，以及生成模板的 libc 探测和 ARM 浮点 ABI 分支。统一 BCL 版本锁与主线相同。
- Windows 11 10.0.26300 x64，.NET SDK 11.0.101、.NET 11.0.1、MSVC 19.52.37032、CMake 4.3.1、Ninja 1.13.2。全程 Release，MSBuild 和 Ninja 每次一个构建任务，WindAOT `--jobs 1`，SDK 设置 `IlcSingleThreaded=true`，各项目串行执行。
- WindAOT 托管工具构建无警告、无错误。[TargetProfiles](../../../TargetProfiles/Program.cs) 验证 Windows、Android 和 Linux 配置，包括 18 种 musl 架构、4 种 Linux Bionic 架构和无效组合。这里检查目标解析，没有运行 Linux、Android 或 Apple 程序。
- 使用[统一 BCL 生产工具](../../../../tools/Bcl/README.md)生成并校验 win-x64 源码版包，共 2 层、184 个文件、181 个托管实现程序集。逐个核对导出清单中的提交、输入摘要、CoreLib、包清单和 C++11 AOT 配置。每个目标都实际编译并链接 Windows x64 原生 EXE。每个 EXE 以 `DN2CPP_GC_INCREMENTAL=0`、`1` 各运行一次，使用 `DN2CPP_GC_STATS=1` 从运行时日志确认实际 GC 模式。

## 实测结果

表中数字是进程退出码。[BclAbi](../../../BclAbi/Program.cs) 要求 0。三个原始 SmokeTests 使用 [Windows 运行器](../../../NativeAotSmokeTests/windows/README.md)，以 SDK NativeAOT 作为直接对照，保持官方成功码 100。每个项目都从固定的 dotnet/runtime 源码包读取，执行后再次检查源文件摘要。详细摘要、GC 模式和退出码见[实测记录](integration.json)。

| 用例 | CoreCLR | SDK NativeAOT | WindAOT 整堆 | WindAOT 增量 | 核对内容 |
| --- | ---: | ---: | ---: | ---: | --- |
| BclAbi | 0 | 未运行 | 0 | 0 | 输出与 CoreCLR 相同，指针 8 B、CLong 4 B、NFloat 8 B、小端，结构体布局和数值检查通过 |
| FrameworkStrings/Baseline | 100 | 100 | 100 | 100 | 两个异常的消息与 SDK 相同，WindAOT 的完整输出与 CoreCLR 相同 |
| DynamicGenerics/DynamicGenerics | 60 | 100 | 100 | 100 | 两种 AOT 均通过 77/77 项，已核对原始 rd.xml 的摘要和实际传参 |
| UnitTests/UnitTests | 1 | 100 | 100 | 100 | 两种 AOT 均通过 9/9 组，包括线程、泛型、接口、去虚拟化、栈跟踪和方法排序 |

实际编译时，SDK ILC 的响应文件包含 `--targetos:win`、`--targetarch:x64`、`-O` 和 `--parallelism:1`。UnitTests 保留项目的 `runtime-async=on`，SDK 使用 `--order:order.txt` 和 `--stacktracedata:lines`。WindAOT 生成清单记录了同一份五个符号的排序文件及行号设置。这三个项目使用 `--reflection-discovery retained --reflection-members roots`，Ninja 在 Release 下实际编译生成单元和运行时，链接 Unity GC，使用 MSVC 的 `/O2`。

普通 CoreCLR 在两项原始 NativeAOT 工程中未达到官方成功码。DynamicGenerics 的 TypeOf 初始化出现 BadImageFormatException，共 17 项成功、60 项失败。UnitTests 有 5 组成功，BasicThreading、Generics、StackTraces 和 Ordering 失败。两个退出码均与[此前的 CoreCLR 记录](smoke.csv)一致。这些结果单独保留。FrameworkStrings 的 SDK 镜像列出的清单资源与另外两个实现不同，原始断言均通过。

## 验证边界

本次只运行上述基础与关键官方回归，没有运行性能压力测试、游戏、渲染或全量官方套件。此前记录的服务器 GC、体积门槛、重抛栈帧等问题未在本次重测。
