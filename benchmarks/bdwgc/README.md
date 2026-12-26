# 单线程 Micro 的 BDWGC 对照

只为 Windows x64 上冻结的 [Micro](../Micro/Program.cs) 生成本机测试程序，限 `alloc` 与 `live` 两项。正式 WindAOT 构建、转换器及发布包均不依赖本目录。这里固定 [BDWGC 8.2.8](https://github.com/bdwgc/bdwgc/releases/tag/v8.2.8) 的官方源码，使用其 [CMake 工程](https://github.com/bdwgc/bdwgc/blob/v8.2.8/CMakeLists.txt) 生成 MSVC Release 静态库。源码与原版权声明保留在本机产物目录，勿将实验程序作为正式版本分发。

从工作树根目录运行，需要 PowerShell 7.2 以上、.NET 10 运行时、能构建 net10.0 的 SDK 和带 C++ 桌面工作负载、CMake 的 Visual Studio。首次运行会下载并校验源码 ZIP。使用新的 `-Tag` 保存每轮结果。未提供 `-Tool` 时脚本从当前工作树构建一次 Release 工具。

```powershell
./benchmarks/bdwgc/Build.ps1 -Tag trial -Jobs 1
```

默认用仓库中的 `benchmarks/Micro/Program.cs`，固定 SHA-256 为 `7AA52507B8639A13256FC9A051C1FE2BF456153207BE5940BAD1159D587F1620`。脚本把它复制到 `artifacts/bdwgc/<Tag>/input`，创建只编译这一份应用源码的 net10.0、C# 14、Release 项目，关闭目录级构建配置、默认文件扫描和 PDB 输出。独立生成的 `input/out/Micro.dll` 由三组共用。清单记录 SDK、源码和项目摘要、实际模块 ID 与 DLL 摘要。不同 SDK 可能生成不同的 DLL，应分开测量。

已有首次实验冻结 DLL 时，可指定下面的相对路径。传入 `-Micro` 时，脚本只接受 SHA-256 为 `F1EC4AAAC94A8C93D1C061C2C308C911932C6AE1245E71C4992CE95F1ADD37C0`、模块 ID 为 `a66bebcd-b5b9-4914-afc1-0d094b4c6b92` 的原文件。若要复用某次构建的转换器，两条路径均可加 `-Tool`。

```powershell
./benchmarks/bdwgc/Build.ps1 -Tag frozen -Micro artifacts/r5/Micro/Micro.dll -Tool artifacts/bdwgc/trial/tool/WindAOT.dll
```

两条路径都核验程序集入口、类型和方法数、单翻译单元、19 个转译方法和 16 个内置调用的完整签名集合、显式收集调用、生成文件摘要与运行时替换点。每轮只调用一次转换器，原始生成目录保留在 `artifacts/bdwgc/<Tag>/original`。三个版本共用字节相同的 `program.cpp`，保留 WindAOT 对象头、根帧、线程检查及 Windows 堆锁。

| 清单名称 | 分配和收集 |
| --- | --- |
| WindBase | 内置 GC，关闭小对象复用和内部指针范围筛选 |
| WindPoolRange | 内置 GC，同时开启两项 |
| WindBDWGC | 单线程 BDWGC，关闭并行标记、线程局部分配和环境变量调参 |

实验副本在 `experiment`，仅调整生成的 `wind_rt.hpp` 和链接配置，并引入 [micro_gc.hpp](micro_gc.hpp)。首次进入托管代码时初始化 BDWGC，拒绝再次进入。全部托管对象均用会清零且扫描内容的 `GC_malloc`，`next`、`pending` 及全堆表头保持空值。BDWGC 自动决定收集时机，`live` 中的 `GC.Collect()` 和进程退出前的收集均调用 `GC_gcollect`。初始化时显式启用内部指针并核验实际版本与模式。接口语义见[上游 gc.h](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc.h)。

## 核验与计时

构建后自动执行 [Verify.ps1](Verify.ps1)，只运行功能核验。它通过 [Measure.ps1](../Measure.ps1) 的 `-VerifyOnly` 检查正式版摘要，另用统计版核验分配数、请求字节数、真实回收和显式收集。结果存于 `verification-时间戳`。仅在独占机器时另行计时。

```powershell
$r = 'artifacts/bdwgc/trial'
./benchmarks/Measure.ps1 -Manifest "$r/manifest.json" -Case alloc,live -Rounds 5 -OutputPath "$r/perf.json"
```

- `manifest.json` 只含关闭诊断和统计的 Release EXE。`stats.json` 单列开启统计的 Release EXE，普通计时会拒绝它。三组统计请用 `./benchmarks/bdwgc/Verify.ps1 -Root $r` 复核。主脚本的 `-GcStats` 需要内置 GC 特有的分阶段计数，BDWGC 没有等价字段。
- `evidence.json` 包含 16 次预热和 200 次样本，每批 4,096 次操作，含启动和打印分配。统计截止于退出收集之前，BDWGC 在初始化后取计数器差值，显式收集必须让周期编号增加。自动收集次数可由总次数减去显式次数得到。
- `allocated_bytes` 为对象头加有效载荷之和。`bdwgc_allocated_bytes` 是库计入对齐等成本后的字节数。`bdwgc_reclaimed_bytes_approx` 来自 `GC_get_prof_stats` 的近似回收量。`bdwgc_heap_bytes` 是报告时的堆容量。两项都不代表精确存活字节数。BDWGC 的 `pause_ns` 按收集开始和结束事件记录，部分延迟清扫成本会落在分配中。统计构建只用于解释现象。
- `alloc` 报告每次操作成本。`live` 包含存活集构造、显式收集、后续分配与内部指针读写校验，报告每批成本。保守扫描可能因栈上残留的地址保留对象，摘要通过只说明这份程序的观测值正确。

## 首次功能核验

在 WindAOT `2724c96`、MSVC 19.52.37032.0 和 CMake 4.3.1-msvc1 上，使用原始冻结 DLL 的三组正式版在 1,024、4,096 和 16,384 三种批量下的两项摘要均一致。前两档按主脚本常量核对，16,384 档从相同入口 DLL 取得 .NET 参考值，分别为 `3851142172` 和 `3301235355`。另验证错误 DLL 在生成前被拒绝，统计清单也被普通计时拒绝。

随后用 SDK 11.0.101 在两个不同路径下从固定源码构建，两份 DLL 的 SHA-256 均为 `8ED12F56D7542E7DF21BA899F107E93FD645205A17EB3F7782B16560807055DD`。同版 WindAOT 处理重建版和原冻结版时，生成的 `program.cpp` 完全相同。

下表为这次统计版每批 4,096 的单次运行记录。前两列数字在三组完全一致。BDWGC 的近似回收量应与该库报告的分配字节比较。保守扫描结果和库触发次数可能随进程地址布局而变化。

| 项目 | 对象数 | 请求字节 | 内置 GC 次数（两组相同） | BDWGC 总次数（其中显式） | BDWGC 计入的分配字节 | BDWGC 近似回收字节 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| alloc | 884,963 | 53,209,190 | 738 | 512（0） | 56,750,352 | 56,684,704 |
| live | 913,044 | 61,971,078 | 218 | 217（216） | 65,625,440 | 65,332,480 |

两种内置版本在 `live` 均记录 216 次内部指针命中。WindPoolRange 在两项中分别复用 883,471 和 904,279 个块。BDWGC 报告时的堆容量分别是 131,072 和 684,032 字节。以上数据用于核对工作量和收集行为，速度需由单独的正式版测量。

此试验没有实现 WindAOT 多线程注册、原生资源析构、弱引用、依赖句柄、终结器、跨原生边界的根管理，也没有验证 x86 或大端平台。结论只适用于上述单线程样本，不能据此外推游戏回放或建议替换生产 GC。
