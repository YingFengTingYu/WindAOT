# Windows x64 性能实测与未完成事项

后续合入主线 `2a16da0a` 后的[基础与 NativeAOT 回归](INTEGRATION.md)使用合并版本做了正确性检查。以下性能数字仍以各自的原始实验为准。

2027 年 1 月 1 日，基于创建分支时的 main `e1075bea`，本轮最后一项代码改动为 `22a5ae67`。本轮按要求在进行中的回归完成后收尾。**数字来自各项改动的同期对照，不能相加，也没有测量分支最终组合相对 main 的总收益。**

- [首轮基线](BASELINE.md)列出机器、工具链、输入和 CoreCLR、SDK NativeAOT、WindAOT 三方数据。首轮使用 6 轮固定工作量，覆盖 13 个公开用例、10 个仓库内核、MoleWorld 和 Flipside。公开用例直接调用固定版本的 dotnet/performance 与 BenchmarkDotNet 方法体。初测中 WindAOT 数组分配、字符串追加和整数查找比 SDK NativeAOT 分别耗时 6.55、3.52 和 2.84 倍。
- [逐项实验](EXPERIMENTS.md)包含分配、工作集、生成源码、EXE、编译、导出、配对胜负和慢样本说明。[复现说明](../../README.md)列出离线检查方法。已核对 8 份冻结输入、69 组对照中 11,884 行计时记录及 244 个构建与导出样本。[工具摘要](compiler-files.csv)标识实验二进制及运行时源码。部分候选仅用于分析。
- 统一使用本机 Windows x64 Release。各引擎的代码生成、GC 记账和构建起点有差异。Flipside 初测保留 CoreCLR 默认分层设置，仅用于选点。后续对照在各自批次内比较。下表 GC 1 为增量模式，GC 0 为整堆模式。耗时取中位数，Flipside 帧耗时按赛道和模式的中位数做等权几何平均。

## 分支上保留的改动

| 改动与具体负载 | 优化前 | 优化后 | 观察 |
| --- | ---: | ---: | --- |
| [Flipside 标量叶方法栈记录](runs/flipside-framepass.csv) · `1bd21c12` | 1.2044 ms/帧 | 0.7738 ms/帧 | 逻辑耗时 −35.76%，60/60 对更快，P95 −36.13% |
| [Flipside 宽乘](runs/flipside-mathprefix.csv) · `a7bc5df6` | 0.7813 ms/帧 | 0.7591 ms/帧 | −2.85%，95/120 对更快 |
| [MoleWorld 田地模拟](runs/simchoices1.csv) · `bc730b7f` | 1,034.25 ms | 983.11 ms | GC 1 −4.94%，[GC 0](runs/simchoices0.csv) −6.08%，任务检查持平 |
| [整数查找](runs/trialruntime.csv) · `54f4fb12` | 146.89 ms | 30.61 ms | −79.16%，10/10 轮更快 |
| [循环类型检查](runs/fixpublic.csv) · `3d61a547`、`b6209aea` | 149.48 ms | 54.35 ms | −63.64%，12/12 轮更快 |
| [32 位原子加](runs/trialruntime.csv) · `f5e9f3be` | 179.79 ms | 110.26 ms | −38.67%，10/10 轮更快 |
| [数组分配](runs/guardcheck1.csv) · `75afb7ed` | 142.65 ms | 127.54 ms | GC 1 −10.59%，进程峰值 14.37 → 15.08 MiB |
| [接口提示命中](runs/shapeif1.csv) · `a4ec72fd` | 62.35 ms | 54.77 ms | 单实现 −12.16%，混合和短调用约 −5%，公开接口与游戏基本持平 |
| [短字面量追加](runs/lits1.csv) · `22a5ae67` | 155.35 ms | 141.70 ms | GC 1 −8.79%，[GC 0](runs/lits0.csv) −8.60%，共 24/24 对更快，分配量不变 |
| [Flipside 导出时累计托管分配](builds/sumgame.json) · `f6f736c9` | 7,628.17 MiB | 7,248.85 MiB | 减少 379.32 MiB，导出 28.774 → 28.090 s，峰值持平 |
| [公开输入配置与原生构建](builds/builddep.json) · `bb53ed6f` 及依赖保护 | 45.044 s | 17.119 s | −62.00%，对象文件从 451 减至 50，仅省略不可达的库 |
| [MSVC 运行时预编译头](builds/pchtrial.json) · `aebd3221` | 13.805 s | 11.486 s | 编译 −16.80%，单文件增量慢约 26 ms，EXE 增加 1 KiB |
| [延迟加载宿主重新配置与构建](delay.json) · `7fc4d57c` | 1.305 s | 0.845 s | −35.22%，8 次无修改重链全部消除 |
| [公开输入框架资源可达性](builds/sizes.json) · `722e304d` | 6,917,995 B | 5,172,398 B | 生成 .cpp −25.23%，EXE 从 2,633,728 降至 2,104,320 B |
| [Flipside 栈帧名称复用](runs/flipside-combine.csv) · `02c16ebf` | 19,787,264 B | 18,944,000 B | EXE −4.26%，还原后的 22,989 个帧名顺序及摘要相同 |

另保留了签名向量复用、IL 解码列表预估和按需构建证据集合等改动。前两项减少累计分配，耗时变化不稳定。编译器组合实验中的 `merge`、`snap`、`flow` 和 `memo` 没有整套纳入，不能把组合样本的改善记到已提交版本上。

## 正确性与限制

- [官方 NativeAOT 回归](smoke.csv)按实验版本和项目计 59 组，源码均未改动。55 组在两种 GC 模式均达到预期退出码。SDK NativeAOT 是官方项目的直接控制，部分项目要求 AOT，另列 CoreCLR 退出码。接口改动覆盖 DynamicGenerics、UnitTests。短字面量的性能数据取自独立连续缓冲版本 `literal`，PInvoke、FrameworkStrings/Baseline、UnitTests 及 81 项长文本校验运行于包含同一追加逻辑的组合实验 `safelit`，提交只取独立追加逻辑。
- 另 4 组在基线也失败。Exceptions 在基线和 `snap` 均因服务器 GC 前提不满足返回 42。HardwareIntrinsics/X64Baseline 在基线和 `bigmul` 均因程序体积超出官方范围而返回 1，未完成 SIMD 检查。SDK NativeAOT 四组均返回 100。保留原断言。
- [本地输出摘要](checks.csv)的 81 组中有 72 组两种 GC 均与 CoreCLR 一致。余下 9 组含中止或不同输出，空值表示没有可比较的日志。涉及 [ExceptionDispatchInfo 重抛丢失原始帧](dispatch.csv)（基线和 `g0` 均可复现）、复合格式化选择 ToString 与 TryFormat 的差异、早期候选失败和 ArrayGcChecks 的分配记账差异。普通栈帧和行号已另行检查。不能把这些记录计作全部通过。
- 放弃通用数组边界改写、单槽类型缓存、放宽内联和托管 AppendFormat 等有回退或收益不稳的方案。分页 StringBuilder 虽改善长追加，逐字索引却慢约 22% 至 24%。压缩资源按次解码使重复开流从 24.44 升至 318.35 ms，常驻缓存方案又有内存和同步风险。两者均未采用。仅该补充资源探针因 SDK NativeAOT 缺少对应资源，使用 CoreCLR 校验和计时，详见[资源对照](runs/readperf0.json)。
- Flipside 使用 2,660 帧原始回放，末态 `239D3D68`，性能测量覆盖 1、6、9、13、15 号赛道单人和分屏。只计 CPU 逻辑和绘制列表。MoleWorld 使用实际模拟及存档检查，保留断言。

## 本轮未完成

按收尾要求没有再启动最终组合版本的 Windows 全量回归、三引擎重测或全 15 赛道验证。完整图形、音频及交互流程未覆盖。上述服务器 GC、官方体积门槛、重抛栈帧、复合格式化和分配记账差异仍待独立处理。Linux 和 Apple 未运行，也未用缺少原始记录的旧 Linux 数字推算收益。
