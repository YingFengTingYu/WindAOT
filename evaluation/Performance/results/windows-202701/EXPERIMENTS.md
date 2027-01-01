# Windows x64 逐项实验

[首轮基线](BASELINE.md)记录选点、源码版本、机型和测量边界。本页使用各项改动自己的同期对照。固定输入，交替启动独立进程，预热在计时区外。保留慢样本。不同时间批次的温度、缓存和频率会变化，不跨批次相减或累加百分比。

- “变化”是两个中位数之比减一。“配对中位数”是每轮同一输入新旧耗时之比的中位数减一。负值表示降低。用例名链接到原始 CSV，同目录同名 JSON 保存输入、答案、选项和程序摘要。
- GC 0 关闭增量收集，1 开启增量收集。分配列是计时线程请求的字节数。前后相同时只显示一次。峰值为完整进程的工作集高水位。
- [编译器摘要](compiler-files.csv)包含实验用 DLL、模板和 C++ 运行时文件集。实验标签对应测量时的工作树，版本字符串只指向构建时的父提交。多个实验会复用相同 CLI。本轮以逐项结果收尾，没有重测最终组合版本。

## 真实游戏

在 Flipside 的 1、6、9、13、15 号赛道各测单人和分屏。各赛道及模式先取中位数，再按等权几何平均汇总。P95 是游戏原有的逐帧统计。一个进程内先后执行两种模式，峰值只计一次。每个变体先跑原始 2,660 帧回放。物理、CPU 绘制分开计时。

| 实验 | 逻辑 ms/帧 | 变化 | 配对中位数 | 较快对数 | 逻辑 P95 | 绘制 | 峰值 | EXE Δ B |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [baseline → res](runs/flipside-framepass.csv) | 1.2082 → 1.2044 | -0.31% | -0.40% | 33/60 | -0.50% | -0.28% | +0.03% | -443,904 |
| [res → leaf](runs/flipside-framepass.csv) | 1.2044 → 0.7738 | -35.76% | -35.95% | 60/60 | -36.13% | -27.50% | -0.13% | -74,240 |
| [leaf → bigmul](runs/flipside-mathprefix.csv) | 0.7813 → 0.7591 | -2.85% | -2.48% | 95/120 | -2.42% | -0.67% | +0.22% | -512 |
| [slot → compact](runs/flipside-combine.csv) | 0.7670 → 0.7551 | -1.55% | -1.59% | 57/80 | -1.23% | -0.00% | +0.30% | -843,264 |
| [compact → wider](runs/flipside-combine.csv) | 0.7551 → 0.7488 | -0.84% | -0.99% | 52/80 | -1.08% | +0.45% | +0.22% | +62,976 |
| [slot → guarded](runs/flipside-combine.csv) | 0.7670 → 0.7647 | -0.30% | -0.15% | 42/80 | +0.16% | -0.77% | +0.14% | -512 |
| [bigmul → tls](runs/flipside-mathtls.csv) | 0.7657 → 0.7596 | -0.80% | -0.58% | 36/60 | -0.81% | -0.78% | -0.02% | +0 |

- res 在确认只有已知来源的 ResourceManager 后收窄框架资源，见 722e304d 和 79dc0609。主要收益是体积。
- leaf 对普通值类型上无调用、无可观察异常的标量叶方法省去影子栈写入，见 1bd21c12。检查算术、间接读取、除零、类型初始化、栈捕获等路径继续保留帧。第一次采样中定点乘法、构造和范围检查占比高。[复测采样](profiles.json)仍能看到乘法开销。
- bigmul 对 MSVC x64 使用内联宽乘并保留空指针检查，见 a7bc5df6。第一次 [mulpass](runs/flipside-mulpass.csv) 末段和编译短暂重叠，保留原数据供审计，采用独立的 12 轮 mathprefix。另一次 [mathtls](runs/flipside-mathtls.csv) 同向。tls 的额外改动在两种模式和赛道间不稳定，舍弃。
- compact 复用现有位置记录保存重复类型名前缀，见 02c16ebf。顺序还原的 22,989 个帧名中有 21,265 个使用 1,919 个前缀，前后序列 SHA-256 均为 `5c665c68c43e3e4777685cc06ff0e8917f721f684b8e1bc88bee925b689a870f`。用 [check_shadow_names.py](../../check_shadow_names.py) 传入同一应用的两个导出目录可重算。保留 PDB、隐藏帧、诊断帧原路径。增加一个指针的 shadow 版本未保留。wider 放宽 AggressiveInlining 的 IL 长度上限后增加了 62,976 字节，部分赛道变慢，舍弃。
- guarded 测量在 Windows 桌面 x64 Unity GC 上使用更多线程本地尺寸类的影响。此处未观察到稳定的游戏逻辑加速。

MoleWorld 田地采样中集合查找占 1,972 / 3,703。keyfix 将调用标量 EqualityComparer 的小型结构方法放入共享头文件，让本机编译器内联，见 bc730b7f。原有比较器、相等判断和禁止内联标记保持有效。任务检查是另一条路径。

| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [fields](runs/simchoices0.csv) | sitefix → keyfix | 0 | 1,019.32 → 957.33 ms | -6.08% | -6.20% | 9/10 | 25.10 → 25.12 | 289,023,040 → 289,018,610 |
| [quests](runs/simchoices0.csv) | sitefix → keyfix | 0 | 41.69 → 41.93 ms | +0.57% | +0.35% | 4/10 | 21.75 → 21.73 | 51,226,000 |
| [fields](runs/simchoices1.csv) | sitefix → keyfix | 1 | 1,034.25 → 983.11 ms | -4.94% | -5.35% | 8/10 | 26.41 → 26.33 | 289,010,586 → 289,012,981 |
| [quests](runs/simchoices1.csv) | sitefix → keyfix | 1 | 44.20 → 44.25 ms | +0.12% | +1.32% | 3/10 | 22.89 → 22.84 | 51,226,000 |

## 运行时与生成代码

- atomic 只改变 32 位 Interlocked.Add 的代码生成，用无符号运算实现溢出回绕，见 f5e9f3be。monitor 为对照。find 在 MSVC 上对连续整数正向查找使用标准库，保留未命中、窗口和异常行为，见 54f4fb12。
- sitefix 为固定目标的循环类型检查分别缓存一条成功类型和一条失败类型，见 3d61a547、b6209aea 和 a2643abb。缓存只保存元数据，不保存托管对象。动态接口回调和不能证明目标不变的站点仍走原路径。将目标改为内联参数后兼容 C++11 中的压缩类型信息表。nosite 为引入缓存前的 67fc33ab。
- sbbit 延后清理 StringBuilder 尚未可见的缓冲尾部，在格式化器借用、缩短和浅复制前补齐。容量和待清理标记共用原字段，见 65dab200。提交版还在浅复制时串行化尾部初始化。sbtail 额外增加对象大小的方案未保留。

| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [interlocked](runs/trialruntime.csv) | depfix → atomic | 1 | 179.79 → 110.26 ms | -38.67% | -38.92% | 10/10 | 10.30 → 10.30 | 48 |
| [monitor](runs/trialruntime.csv) | depfix → atomic | 1 | 103.85 → 101.79 ms | -1.98% | -1.32% | 9/10 | 10.30 → 10.30 | 24 |
| [indexof](runs/trialruntime.csv) | depfix → find | 1 | 146.89 → 30.61 ms | -79.16% | -79.04% | 10/10 | 10.31 → 10.32 | 456 |
| [addarray](runs/trialruntime.csv) | depfix → find | 1 | 131.37 → 130.80 ms | -0.44% | +0.18% | 5/10 | 15.64 → 15.64 | 576,480,008 |
| [isinst](runs/fixpublic.csv) | nosite → sitefix | 1 | 149.48 → 54.35 ms | -63.64% | -63.47% | 12/12 | 10.33 → 10.31 | 24 |
| [covariance](runs/fixpublic.csv) | nosite → sitefix | 1 | 90.28 → 32.23 ms | -64.30% | -64.19% | 12/12 | 10.32 → 10.31 | 120 |
| [interface](runs/fixpublic.csv) | nosite → sitefix | 1 | 35.57 → 35.42 ms | -0.43% | -0.32% | 8/12 | 10.40 → 10.40 | 24,496 |
| [virtual](runs/fixpublic.csv) | nosite → sitefix | 1 | 35.43 → 36.18 ms | +2.12% | +1.34% | 3/12 | 10.39 → 10.40 | 24,496 |
| [cast_same](runs/fixdist.csv) | nosite → sitefix | 1 | 38.85 → 12.47 ms | -67.91% | -68.14% | 12/12 | 10.25 → 10.26 | 8,256 |
| [cast_alternate](runs/fixdist.csv) | nosite → sitefix | 1 | 39.61 → 14.21 ms | -64.13% | -64.10% | 12/12 | 10.26 → 10.25 | 8,256 |
| [cast_cycle](runs/fixdist.csv) | nosite → sitefix | 1 | 40.02 → 31.99 ms | -20.06% | -20.05% | 12/12 | 10.25 → 10.27 | 8,288 |
| [cast_mixed](runs/fixdist.csv) | nosite → sitefix | 1 | 45.23 → 39.40 ms | -12.88% | -12.62% | 12/12 | 10.32 → 10.33 | 23,208 |
| [cast_short](runs/fixdist.csv) | nosite → sitefix | 1 | 42.01 → 30.86 ms | -26.54% | -26.38% | 12/12 | 10.26 → 10.27 | 488 |
| [append](runs/sbvariants0.csv) | depfix → sbbit | 0 | 160.20 → 138.86 ms | -13.32% | -14.00% | 10/10 | 16.43 → 16.45 | 1,442,561,608 |
| [builder_short](runs/sbset0.csv) | depfix → sbbit | 0 | 43.49 → 40.77 ms | -6.27% | -6.60% | 10/10 | 13.45 → 13.46 | 105,600,000 |
| [builder_format](runs/sbset0.csv) | depfix → sbbit | 0 | 96.14 → 93.45 ms | -2.79% | -2.81% | 8/10 | 13.45 → 13.46 | 204,298,776 |
| [append](runs/sbvariants1.csv) | depfix → sbbit | 1 | 179.02 → 157.50 ms | -12.02% | -12.09% | 10/10 | 24.65 → 24.51 | 1,442,561,608 |
| [builder_short](runs/sbset1.csv) | depfix → sbbit | 1 | 42.16 → 39.09 ms | -7.28% | -7.16% | 10/10 | 13.96 → 13.96 | 105,600,000 |
| [builder_format](runs/sbset1.csv) | depfix → sbbit | 1 | 95.93 → 92.95 ms | -3.11% | -2.56% | 10/10 | 14.09 → 14.09 | 204,298,776 |

### 没有采用的方案

- [单槽缓存](runs/probe_casts.csv)在交替类型上由 43.51 ms 增至 49.74 ms。[固定首个类型和双槽替换](runs/probe_first.csv)分别使四类型循环和短调用增加约 29% 和 15%。[按正负结果保留类型](runs/probe_slot.csv)在五种分布上均降低。最终判断用表中重新构建的 sitefix。
- [AppendFormat 直接执行托管实现](runs/builderbody.csv)在格式化测试中将分配量由 204,298,776 B 降至 165,143,206 B，但耗时从 92.32 ms 增至 96.24 ms。fmt2 能正确调用自定义 TryFormat，第一版 fmt 还不能解析编译器生成的帮助方法。此实验不纳入本次优化。原版和当前原有的字符串重载遇到此调用分支会走 ToString，保留 `-p:CompositeString=true` 作为独立复现。插值处理程序与并发浅复制使用独立检查。


## 分配、数组与分派

Medium 组按 1,024 B 有效载荷分配，dense 在 128 种长度间轮换，mixed 覆盖 40 到 4,096 B。四个工作线程的测试使用 CPU 掩码 15，表中线程分配量只包括驱动线程。每个工作线程的计数正确性另外由 AllocationBands 检查。所有性能样本均启用原有的 GC 记账。


| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [alloc_dense](runs/gcsizes0.csv) | depfix → gc96 | 0 | 107.30 → 98.49 ms | -8.21% | -8.90% | 10/10 | 13.46 → 14.93 | 687,549,968 |
| [alloc_mixed](runs/gcsizes0.csv) | depfix → gc96 | 0 | 111.94 → 106.55 ms | -4.81% | -2.80% | 9/10 | 16.84 → 16.84 | 716,800,064 |
| [alloc_medium](runs/gcsizes0.csv) | depfix → gc96 | 0 | 119.37 → 102.18 ms | -14.40% | -14.23% | 10/10 | 13.45 → 14.89 | 692,060,184 |
| [alloc_small](runs/gcsizes0.csv) | depfix → gc96 | 0 | 77.77 → 79.05 ms | +1.64% | +2.05% | 2/10 | 13.45 → 13.46 | 377,487,384 |
| [alloc_large](runs/gcsizes0.csv) | depfix → gc96 | 0 | 92.03 → 91.26 ms | -0.84% | -1.56% | 6/10 | 19.45 → 19.46 | 676,331,544 |
| [alloc_threads](runs/gcworkers0.csv) | depfix → gc96 | 0 | 242.60 → 178.25 ms | -26.53% | -26.66% | 10/10 | 14.95 → 14.99 | 1,600 |
| [newarray](runs/guardpass0.csv) | sitefix → guardfix | 0 | 143.40 → 125.32 ms | -12.61% | -12.26% | 12/12 | 13.49 → 14.93 | 825,600,008 |
| [binarytrees](runs/guardpass0.csv) | sitefix → guardfix | 0 | 182.80 → 184.02 ms | +0.67% | +0.52% | 4/12 | 27.53 → 27.54 | 357,564,584 |
| [addarray](runs/guardpass0.csv) | sitefix → guardfix | 0 | 124.06 → 126.31 ms | +1.81% | +1.29% | 4/12 | 13.61 → 13.60 | 576,480,008 |
| [append](runs/guardpass0.csv) | sitefix → guardfix | 0 | 159.15 → 170.68 ms | +7.25% | +4.98% | 0/12 | 16.43 → 19.74 | 1,442,561,608 |
| [alloc_dense](runs/gcsizes1.csv) | depfix → gc96 | 1 | 106.78 → 99.25 ms | -7.05% | -6.04% | 9/10 | 15.38 → 17.40 | 687,549,968 |
| [alloc_mixed](runs/gcsizes1.csv) | depfix → gc96 | 1 | 111.80 → 106.00 ms | -5.19% | -5.27% | 10/10 | 15.66 → 17.32 | 716,800,064 |
| [alloc_medium](runs/gcsizes1.csv) | depfix → gc96 | 1 | 117.58 → 103.86 ms | -11.67% | -12.35% | 10/10 | 14.30 → 14.96 | 692,060,184 |
| [alloc_small](runs/gcsizes1.csv) | depfix → gc96 | 1 | 78.63 → 77.48 ms | -1.47% | -1.18% | 7/10 | 13.83 → 13.84 | 377,487,384 |
| [alloc_large](runs/gcsizes1.csv) | depfix → gc96 | 1 | 93.80 → 94.87 ms | +1.14% | +1.59% | 3/10 | 17.88 → 17.90 | 676,331,544 |
| [alloc_threads](runs/gcworkers1.csv) | depfix → gc96 | 1 | 256.73 → 199.90 ms | -22.14% | -21.55% | 10/10 | 16.29 → 18.30 | 1,600 |
| [newarray](runs/guardpass1.csv) | sitefix → guardfix | 1 | 139.14 → 124.72 ms | -10.36% | -10.54% | 12/12 | 14.34 → 15.07 | 825,600,008 |
| [binarytrees](runs/guardpass1.csv) | sitefix → guardfix | 1 | 237.68 → 237.67 ms | -0.00% | -0.49% | 7/12 | 28.04 → 28.27 | 357,564,584 |
| [addarray](runs/guardpass1.csv) | sitefix → guardfix | 1 | 128.31 → 127.44 ms | -0.68% | -0.10% | 6/12 | 15.63 → 15.64 | 576,480,008 |
| [append](runs/guardpass1.csv) | sitefix → guardfix | 1 | 175.79 → 174.97 ms | -0.46% | -0.46% | 8/12 | 24.64 → 24.65 | 1,442,561,608 |

- depfix → gc96 只调整 Unity GC 的线程本地空闲列表。guardfix 在 sitefix 上限制到 Windows 桌面 x64 的标准粒度配置。原始设定为 25 个槽。96 个槽的线程记录多 1,136 B，且每线程可能缓存更多空闲内存。密集尺寸、1 KiB 和四线程分配有明显收益。整堆模式下 append 时间及峰值上升，不能将此方案视为普遍加速。
- 另测 [72 槽](runs/gcsizes1.csv) 和 [128 槽](runs/probe_gc1.csv)。72 槽的多线程收益较小，128 槽会使线程记录跨过小对象上限。8 个工作线程分配引用与非引用数组、退出并强制收集后验证存活对象，原有 Unity、自定义 48 槽和开发用 upstream 后端均用两种模式检查。
- bounds 试验将 MSVC x64 上所有数组索引比较改成一次无符号比较，仍保留完整异常路径。ifsink 将接口解析的慢路径移到另一函数，消除命中时的寄存器保存。两者均需要看独立应用的表现。


| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [matmult](runs/boundpub.csv) | policy → bounds | 1 | 210.33 → 204.40 ms | -2.82% | -2.48% | 12/12 | 10.45 → 10.43 | 80,412 |
| [addarray](runs/boundpub.csv) | policy → bounds | 1 | 128.40 → 129.61 ms | +0.95% | +0.21% | 5/12 | 15.66 → 15.64 | 576,480,008 |
| [indexof](runs/boundpub.csv) | policy → bounds | 1 | 29.88 → 29.45 ms | -1.44% | -0.74% | 9/12 | 10.34 → 10.32 | 456 |
| [newarray](runs/boundpub.csv) | policy → bounds | 1 | 142.30 → 139.34 ms | -2.07% | -0.74% | 10/12 | 14.36 → 14.36 | 825,600,008 |
| [interface](runs/boundpub.csv) | policy → bounds | 1 | 35.22 → 35.66 ms | +1.23% | +1.13% | 4/12 | 10.41 → 10.41 | 24,496 |
| [virtual](runs/boundpub.csv) | policy → bounds | 1 | 35.72 → 35.78 ms | +0.17% | +1.54% | 3/12 | 10.40 → 10.40 | 24,496 |
| [sparse](runs/boundlocal.csv) | policy → bounds | 1 | 629.35 → 621.76 ms | -1.21% | -0.92% | 8/10 | 10.39 → 10.38 | 80,132 |
| [fft](runs/boundlocal.csv) | policy → bounds | 1 | 449.78 → 431.22 ms | -4.13% | -3.12% | 7/10 | 10.45 → 10.44 | 131,136 |
| [lu](runs/boundlocal.csv) | policy → bounds | 1 | 546.04 → 560.86 ms | +2.71% | +2.81% | 1/10 | 10.60 → 10.59 | 168,448 |
| [sor](runs/boundlocal.csv) | policy → bounds | 1 | 517.48 → 516.51 ms | -0.19% | -0.01% | 5/10 | 10.39 → 10.39 | 84,016 |
| [spectral](runs/boundlocal.csv) | policy → bounds | 1 | 569.52 → 584.04 ms | +2.55% | +2.54% | 1/10 | 10.33 → 10.31 | 49,248 |
| [fannkuch](runs/boundlocal.csv) | policy → bounds | 1 | 462.83 → 434.92 ms | -6.03% | -6.29% | 10/10 | 10.26 → 10.25 | 168 |
| [fields](runs/ifpass0.csv) | sitefix → ifsink | 0 | 1,024.94 → 1,025.29 ms | +0.03% | -0.10% | 6/12 | 25.14 → 25.13 | 289,017,723 → 289,023,705 |
| [quests](runs/ifpass0.csv) | sitefix → ifsink | 0 | 41.23 → 40.91 ms | -0.76% | -1.32% | 7/12 | 21.75 → 21.76 | 51,226,000 |
| [fields](runs/ifpass1.csv) | sitefix → ifsink | 1 | 1,029.99 → 1,031.61 ms | +0.16% | -0.19% | 6/12 | 26.41 → 26.41 | 289,014,581 → 289,018,794 |
| [quests](runs/ifpass1.csv) | sitefix → ifsink | 1 | 43.35 → 43.59 ms | +0.57% | +0.72% | 4/12 | 22.88 → 22.90 | 51,226,000 |

## 产物体积

生成文件按字节计，源文件与头文件分列。只比较相同应用，见[尺寸记录](builds/sizes.json)。用于运行测试的构建时间受并行验证影响，编译收益只引用专门交错的独立构建统计。

| 负载 | 前 → 后 | .cpp B | .h B | EXE B |
| --- | --- | ---: | ---: | ---: |
| public | main → res | 6,917,995 → 5,172,398 (-25.23%) | 1,113,399 → 1,110,967 (-0.22%) | 2,633,728 → 2,104,320 (-20.10%) |
| game | baseline → res | 67,875,926 → 66,407,621 (-2.16%) | 13,706,093 → 13,703,421 (-0.02%) | 20,307,968 → 19,864,064 (-2.19%) |
| game | res → leaf | 66,407,621 → 66,407,621 (+0.00%) | 13,703,421 → 13,674,372 (-0.21%) | 19,864,064 → 19,789,824 (-0.37%) |
| public | prexml → policy | 5,172,795 → 4,924,131 (-4.81%) | 1,110,967 → 1,110,967 (+0.00%) | 2,106,368 → 2,036,736 (-3.31%) |
| game | prexml → onlysets | 66,408,318 → 65,852,717 (-0.84%) | 13,674,372 → 13,674,372 (+0.00%) | 19,787,776 → 19,626,496 (-0.82%) |
| sim | sitefix → onlysets | 27,258,319 → 27,258,319 (+0.00%) | 6,288,846 → 6,288,846 (+0.00%) | 5,868,032 → 5,868,544 (+0.01%) |
| game | slot → compact | 66,408,318 → 66,337,053 (-0.11%) | 13,674,372 → 13,554,332 (-0.88%) | 19,787,264 → 18,944,000 (-4.26%) |
| sim | sitefix → keyfix | 27,258,319 → 27,224,287 (-0.12%) | 6,288,846 → 6,319,956 (+0.49%) | 5,868,032 → 5,867,008 (-0.02%) |
| sim | sitefix → ifsink | 27,258,319 → 27,258,319 (+0.00%) | 6,288,846 → 6,288,846 (+0.00%) | 5,868,032 → 5,868,032 (+0.00%) |

61e21e8a 只在闭合的框架资源集访问下进一步精简。保留显式策略、直接清单读取、未知来源、应用资源与中性区域性回退。[逐项核对](builds/resources.json)确认公开项目由 8 项降至 3 项，Flipside 由 62 项降至 26 项，MoleWorld 全部 118 项的名称、长度、内容摘要一致。onlysets 和 policy 的差别在没有任何资源集的程序集上，后者额外保护文化回退。上述两次实际删除均只涉及仍保留资源集的程序集。MoleWorld 同时含其它运行时改动，表中的 512 B 差异不归因于资源精简。

## 构建

[4 轮交错干净构建](builds/builddep.json)使用公开测试 DLL 和 4 个任务。每轮首次构建后，进行 3 次无改动构建、重新配置和修改一个生成单元。leaf 到 deps2 的变化只用于说明依赖选择的收益。bb53ed6f、ca8ce202 和 106f61c9 完成自动选择及自定义链接保护，显式开关仍然优先。首次带外链、随后删除外链的配置曾错误保留全部库，修复后通过 15 项检查。

| 指标 | leaf | deps2 | 变化 |
| --- | ---: | ---: | ---: |
| 对象文件数 | 451.000 | 50.000 | -88.91% |
| 原生编译与链接 s | 39.567 | 13.384 | -66.17% |
| 配置与原生构建 s | 45.044 | 17.119 | -62.00% |
| 从 IL 到 EXE s | 52.983 | 25.556 | -51.77% |
| 无改动 ms | 285.950 | 214.700 | -24.92% |
| 修改一个单元 s | 2.188 | 2.075 | -5.16% |
| EXE B | 2,104,832.000 | 2,104,832.000 | +0.00% |

保留了 deps2 的一次 20.75 s 导出慢样本。重新配置后两边都没有重编对象，单文件修改只重编一个对象。974f33cc 在 [CMake 3.26](https://cmake.org/cmake/help/latest/release/3.26.html) 及以上按内容复制，较旧版本保留原命令。以下是独立的 [24 轮复制测试](builds/runfiles.json)，不等于整次构建。另验了目标缺失、同长度且较新的错误文件和新增文件。

| 内容 | 文件 / B | 中位数 | 变化 | 配对中位数 | 较快轮数 | 总重写次数 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 项目 | 18 / 279,501 | 106.89 → 20.74 ms | -80.60% | -80.69% | 24/24 | 432 → 0 |
| 加入游戏资源 | 23 / 33,198,867 | 223.64 → 55.88 ms | -75.01% | -74.87% | 24/24 | 552 → 0 |

## 编译器

每轮轮换工具顺序。导出时记录阶段时间、工作集峰值和墙钟时间。结束后在计时之外检查 ILDiet 计数、文件集合、每个文件的 SHA-256 和跨版本结果。仅在比较 windaot.json 时忽略版本字符串。comptrial 是公开输入的 1,421 项，compgame 是 Flipside 的 1,480 项。两组目录内容都保持一致。

| 导出批次 | 前 → 后 | 指标 | 中位数 | 变化 | 配对中位数 | 较低轮数 |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| [comptrial](builds/comptrial.json) | deps2 → model | 进程峰值 | 358.41 → 352.88 MiB | -1.54% | -1.38% | 8/8 |
| [comptrial](builds/comptrial.json) | model → layout | 类型元数据 | 1,009.00 → 714.50 ms | -29.19% | -29.04% | 8/8 |
| [comptrial](builds/comptrial.json) | model → layout | 导出总计 | 7,957.32 → 7,739.74 ms | -2.73% | -2.12% | 7/8 |
| [comptrial](builds/comptrial.json) | layout → writer | 导出总计 | 7,739.74 → 7,418.23 ms | -4.15% | -3.51% | 7/8 |
| [comptrial](builds/comptrial.json) | layout → writer | 总计减转译 | 977.24 → 789.52 ms | -19.21% | -20.90% | 8/8 |
| [compgame](builds/compgame.json) | deps2 → model | 进程峰值 | 1,488.00 → 1,443.17 MiB | -3.01% | -3.03% | 4/4 |
| [compgame](builds/compgame.json) | model → layout | 类型元数据 | 2,569.00 → 2,006.50 ms | -21.90% | -21.88% | 4/4 |
| [compgame](builds/compgame.json) | model → layout | 导出总计 | 29,404.98 → 28,344.78 ms | -3.61% | -3.64% | 3/4 |
| [compgame](builds/compgame.json) | layout → writer | 导出总计 | 28,344.78 → 28,252.17 ms | -0.33% | -0.95% | 3/4 |
| [compgame](builds/compgame.json) | layout → writer | 总计减转译 | 1,102.33 → 883.24 ms | -19.88% | -18.62% | 4/4 |

- 04a333b6 延迟创建 ILDiet 模型边列表，收益是峰值内存。模型形成矩阵仍得到 bare 10,005、policy 12,329。
- 118c024c 按模块和元数据句柄索引布局证据，减少重复查找。eef33aa9 并行写入独立目录文件，ZIP 流保留顺序。任务数 1 和 4、输入输出为 ZIP 或目录时均校验内容。总计减转译还包含启动和导出准备时间。Flipside 总时间差异很小，不据此声称大型项目整体导出显著提速。


## 交叉验证

75afb7ed 用带条件保护的 96 槽配置重新编译。tracepack 为已含新的字符串尾部处理和影子栈名称压缩的版本，guardtrace 仅增加此 GC 调整。guardpass 中 append 在 GC 0 下的 7% 回退没有在新版本重现。新数组的工作集峰值仍增加，线程本地列表及缓存对象需要内存，是否值得采用取决于负载。上面的 bounds 在 FFT、fannkuch 有改善，但 LU 和 spectral 同时退步，不采用。


| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [append](runs/guardcheck0.csv) | tracepack → guardtrace | 0 | 144.54 → 145.43 ms | +0.61% | +0.95% | 5/12 | 16.46 → 16.45 | 1,442,561,608 |
| [newarray](runs/guardcheck0.csv) | tracepack → guardtrace | 0 | 145.36 → 127.57 ms | -12.24% | -13.42% | 11/12 | 13.52 → 14.94 | 825,600,008 |
| [binarytrees](runs/guardcheck0.csv) | tracepack → guardtrace | 0 | 189.76 → 190.35 ms | +0.31% | +1.09% | 4/12 | 27.56 → 27.57 | 357,564,584 |
| [addarray](runs/guardcheck0.csv) | tracepack → guardtrace | 0 | 127.55 → 127.24 ms | -0.25% | +0.37% | 5/12 | 13.64 → 13.64 | 576,480,008 |
| [append](runs/guardcheck1.csv) | tracepack → guardtrace | 1 | 155.80 → 155.21 ms | -0.37% | -0.73% | 7/12 | 23.56 → 22.50 | 1,442,561,608 |
| [newarray](runs/guardcheck1.csv) | tracepack → guardtrace | 1 | 142.65 → 127.54 ms | -10.59% | -10.53% | 12/12 | 14.37 → 15.08 | 825,600,008 |
| [binarytrees](runs/guardcheck1.csv) | tracepack → guardtrace | 1 | 244.46 → 240.04 ms | -1.81% | -1.02% | 9/12 | 28.07 → 28.07 | 357,564,584 |
| [addarray](runs/guardcheck1.csv) | tracepack → guardtrace | 1 | 131.77 → 130.15 ms | -1.23% | -0.33% | 7/12 | 15.66 → 15.66 | 576,480,008 |

### 接口分派

iface 和 ifsink 测试同一项修改，前者与 tracepack 比较，后者与 sitefix 比较。接收者非空且命中接口提示时直接取槽。空对象、未命中、动态接口和失败处理仍在慢路径。独立的单实现、八实现和短循环实测如下。公开接口用例和 MoleWorld 没有相同幅度的改善。


| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [dispatch_same](runs/shapeif0.csv) | tracepack → iface | 0 | 61.94 → 54.73 ms | -11.64% | -11.86% | 10/10 | 9.77 → 9.77 | 8,632 |
| [dispatch_mixed](runs/shapeif0.csv) | tracepack → iface | 0 | 114.24 → 108.54 ms | -4.99% | -5.94% | 9/10 | 9.77 → 9.77 | 8,632 |
| [dispatch_short](runs/shapeif0.csv) | tracepack → iface | 0 | 74.60 → 70.71 ms | -5.20% | -5.32% | 9/10 | 9.77 → 9.77 | 504 |
| [interface](runs/ifpub0.csv) | tracepack → iface | 0 | 35.54 → 35.57 ms | +0.09% | -0.82% | 5/10 | 9.91 → 9.91 | 24,496 |
| [virtual](runs/ifpub0.csv) | tracepack → iface | 0 | 35.61 → 35.98 ms | +1.05% | +0.72% | 4/10 | 9.90 → 9.90 | 24,496 |
| [delegate](runs/ifpub0.csv) | tracepack → iface | 0 | 79.56 → 79.15 ms | -0.51% | -0.23% | 6/10 | 9.82 → 9.82 | 192 |
| [isinst](runs/ifpub0.csv) | tracepack → iface | 0 | 54.95 → 54.03 ms | -1.66% | -1.49% | 7/10 | 9.84 → 9.84 | 24 |
| [covariance](runs/ifpub0.csv) | tracepack → iface | 0 | 32.38 → 32.29 ms | -0.29% | +0.72% | 4/10 | 9.84 → 9.83 | 120 |
| [dispatch_same](runs/shapeif1.csv) | tracepack → iface | 1 | 62.35 → 54.77 ms | -12.16% | -12.60% | 10/10 | 10.27 → 10.27 | 8,632 |
| [dispatch_mixed](runs/shapeif1.csv) | tracepack → iface | 1 | 115.24 → 108.81 ms | -5.58% | -5.54% | 10/10 | 10.27 → 10.27 | 8,632 |
| [dispatch_short](runs/shapeif1.csv) | tracepack → iface | 1 | 74.86 → 70.85 ms | -5.36% | -4.97% | 9/10 | 10.27 → 10.27 | 504 |
| [interface](runs/ifpub1.csv) | tracepack → iface | 1 | 36.26 → 36.55 ms | +0.81% | +0.77% | 3/10 | 10.41 → 10.41 | 24,496 |
| [virtual](runs/ifpub1.csv) | tracepack → iface | 1 | 36.67 → 36.78 ms | +0.31% | -0.12% | 5/10 | 10.40 → 10.40 | 24,496 |
| [delegate](runs/ifpub1.csv) | tracepack → iface | 1 | 81.22 → 81.04 ms | -0.22% | -0.56% | 6/10 | 10.32 → 10.31 | 192 |
| [isinst](runs/ifpub1.csv) | tracepack → iface | 1 | 55.49 → 55.42 ms | -0.12% | +0.07% | 5/10 | 10.34 → 10.34 | 24 |
| [covariance](runs/ifpub1.csv) | tracepack → iface | 1 | 33.22 → 33.11 ms | -0.34% | -0.07% | 5/10 | 10.34 → 10.34 | 120 |

### 长文本

最初的 pages 原型让长字符串追加后再取整串更快，逐字符遍历却需要反复查找页，耗时接近三倍。复审还发现了浅复制与只读访问并发、重入格式化扩容后向旧跨度写入的风险。此原型不采用。


| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [builder_short](runs/shapeinitial.csv) | tracepack → pages | 1 | 38.37 → 41.67 ms | +8.60% | +8.81% | 0/8 | 13.97 → 13.98 | 105,600,000 |
| [builder_format](runs/shapeinitial.csv) | tracepack → pages | 1 | 92.23 → 95.22 ms | +3.24% | +2.48% | 1/8 | 14.08 → 14.10 | 204,298,776 |
| [builder_variable](runs/shapeinitial.csv) | tracepack → pages | 1 | 137.89 → 140.32 ms | +1.77% | +0.98% | 2/8 | 19.90 → 19.90 | 481,492,880 |
| [builder_literals](runs/shapeinitial.csv) | tracepack → pages | 1 | 140.72 → 141.59 ms | +0.62% | +0.63% | 2/8 | 19.89 → 19.90 | 481,492,880 |
| [builder_long](runs/shapeinitial.csv) | tracepack → pages | 1 | 95.90 → 53.88 ms | -43.82% | -43.21% | 8/8 | 20.82 → 21.46 | 1,043,548,262 → 445,474,662 |
| [builder_edit](runs/shapeinitial.csv) | tracepack → pages | 1 | 116.97 → 108.48 ms | -7.26% | -6.65% | 8/8 | 21.00 → 21.54 | 1,043,354,662 → 880,890,662 |
| [builder_reuse](runs/shapeinitial.csv) | tracepack → pages | 1 | 29.59 → 29.36 ms | -0.78% | -0.86% | 5/8 | 19.14 → 19.46 | 212,239,898 → 211,764,562 |
| [builder_index](runs/shapeinitial.csv) | tracepack → pages | 1 | 39.12 → 115.60 ms | +195.49% | +196.92% | 0/8 | 20.59 → 21.58 | 228,896,982 → 64,426,742 |

## 编译器累计分配

[观测器](../../CompilerAllocations)在独立的 CLI 进程内记录所有托管线程自启动以来累计分配的字节数。每个版本都加载相同观测器，时间含该成本。峰值是整个编译进程工作集。ipub 和 igame 先逐步叠加 ILDiet 队列压缩、无复制泛型参数和 IL 解码列表预估。第二批 vecpub 与 vecgame 以 tracepack 为起点，跳过队列实验，依次测试参数复用、延迟构建泛型限制错误消息、解码列表预估。两批之间有其他已合入分支的修改，只在批次内计算变化。每批每个输出文件和计数器均校验一致，详见 JSON。vecpub 首轮中三个新工具的墙钟时间高于 15 秒，第二轮起均在 8 秒内。未丢弃首轮，表中另列进程内的转译时间。


| 导出批次 | 前 → 后 | 指标 | 中位数 | 变化 | 配对中位数 | 较低轮数 |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| [ipub](builds/ipub.json) | policy → queue | 分配 | 1,177.68 → 1,177.17 MiB | -0.04% | -0.04% | 8/8 |
| [ipub](builds/ipub.json) | policy → queue | 峰值 | 352.95 → 352.66 MiB | -0.08% | -0.08% | 5/8 |
| [ipub](builds/ipub.json) | policy → queue | 转译 | 6,697.50 → 6,741.50 ms | +0.66% | +0.35% | 3/8 |
| [ipub](builds/ipub.json) | policy → queue | 导出 | 7,471.93 → 7,519.85 ms | +0.64% | +1.28% | 3/8 |
| [ipub](builds/ipub.json) | queue → sig | 分配 | 1,177.17 → 1,175.41 MiB | -0.15% | -0.15% | 8/8 |
| [ipub](builds/ipub.json) | queue → sig | 峰值 | 352.66 → 352.60 MiB | -0.02% | -0.00% | 5/8 |
| [ipub](builds/ipub.json) | queue → sig | 转译 | 6,741.50 → 6,750.50 ms | +0.13% | +0.63% | 1/8 |
| [ipub](builds/ipub.json) | queue → sig | 导出 | 7,519.85 → 7,540.07 ms | +0.27% | +0.73% | 2/8 |
| [ipub](builds/ipub.json) | sig → decoder | 分配 | 1,175.41 → 1,165.07 MiB | -0.88% | -0.88% | 8/8 |
| [ipub](builds/ipub.json) | sig → decoder | 峰值 | 352.60 → 353.12 MiB | +0.15% | +0.16% | 0/8 |
| [ipub](builds/ipub.json) | sig → decoder | 转译 | 6,750.50 → 6,768.00 ms | +0.26% | -0.24% | 4/8 |
| [ipub](builds/ipub.json) | sig → decoder | 导出 | 7,540.07 → 7,520.56 ms | -0.26% | -0.62% | 5/8 |
| [igame](builds/igame.json) | policy → queue | 分配 | 7,633.82 → 7,631.07 MiB | -0.04% | -0.04% | 3/4 |
| [igame](builds/igame.json) | policy → queue | 峰值 | 1,446.69 → 1,433.65 MiB | -0.90% | -0.58% | 4/4 |
| [igame](builds/igame.json) | policy → queue | 转译 | 27,635.00 → 27,651.50 ms | +0.06% | -0.40% | 2/4 |
| [igame](builds/igame.json) | policy → queue | 导出 | 28,495.64 → 28,532.51 ms | +0.13% | -0.40% | 2/4 |
| [igame](builds/igame.json) | queue → sig | 分配 | 7,631.07 → 7,612.09 MiB | -0.25% | -0.25% | 4/4 |
| [igame](builds/igame.json) | queue → sig | 峰值 | 1,433.65 → 1,440.61 MiB | +0.48% | +0.61% | 1/4 |
| [igame](builds/igame.json) | queue → sig | 转译 | 27,651.50 → 27,024.00 ms | -2.27% | -2.13% | 4/4 |
| [igame](builds/igame.json) | queue → sig | 导出 | 28,532.51 → 27,913.96 ms | -2.17% | -2.05% | 4/4 |
| [igame](builds/igame.json) | sig → decoder | 分配 | 7,612.09 → 7,463.36 MiB | -1.95% | -1.96% | 4/4 |
| [igame](builds/igame.json) | sig → decoder | 峰值 | 1,440.61 → 1,435.32 MiB | -0.37% | -0.55% | 4/4 |
| [igame](builds/igame.json) | sig → decoder | 转译 | 27,024.00 → 27,719.50 ms | +2.57% | +2.68% | 0/4 |
| [igame](builds/igame.json) | sig → decoder | 导出 | 27,913.96 → 28,595.19 ms | +2.44% | +2.61% | 0/4 |
| [vecpub](builds/vecpub.json) | tracepack → vector | 分配 | 1,177.73 → 1,175.98 MiB | -0.15% | -0.15% | 6/6 |
| [vecpub](builds/vecpub.json) | tracepack → vector | 峰值 | 353.06 → 353.04 MiB | -0.00% | -0.02% | 4/6 |
| [vecpub](builds/vecpub.json) | tracepack → vector | 转译 | 6,765.50 → 6,805.50 ms | +0.59% | -0.96% | 3/6 |
| [vecpub](builds/vecpub.json) | tracepack → vector | 导出 | 7,542.49 → 7,602.28 ms | +0.79% | -0.18% | 3/6 |
| [vecpub](builds/vecpub.json) | vector → limits | 分配 | 1,175.98 → 1,175.42 MiB | -0.05% | -0.05% | 6/6 |
| [vecpub](builds/vecpub.json) | vector → limits | 峰值 | 353.04 → 353.09 MiB | +0.01% | +0.02% | 1/6 |
| [vecpub](builds/vecpub.json) | vector → limits | 转译 | 6,805.50 → 6,784.50 ms | -0.31% | -0.50% | 4/6 |
| [vecpub](builds/vecpub.json) | vector → limits | 导出 | 7,602.28 → 7,529.39 ms | -0.96% | +0.32% | 2/6 |
| [vecpub](builds/vecpub.json) | limits → prefixil | 分配 | 1,175.42 → 1,165.01 MiB | -0.89% | -0.88% | 6/6 |
| [vecpub](builds/vecpub.json) | limits → prefixil | 峰值 | 353.09 → 354.42 MiB | +0.38% | +0.33% | 1/6 |
| [vecpub](builds/vecpub.json) | limits → prefixil | 转译 | 6,784.50 → 6,775.00 ms | -0.14% | -0.24% | 3/6 |
| [vecpub](builds/vecpub.json) | limits → prefixil | 导出 | 7,529.39 → 7,588.91 ms | +0.79% | +0.01% | 3/6 |
| [vecgame](builds/vecgame.json) | tracepack → vector | 分配 | 7,628.73 → 7,609.07 MiB | -0.26% | -0.26% | 6/6 |
| [vecgame](builds/vecgame.json) | tracepack → vector | 峰值 | 1,434.83 → 1,431.87 MiB | -0.21% | -0.28% | 5/6 |
| [vecgame](builds/vecgame.json) | tracepack → vector | 转译 | 27,548.00 → 27,274.50 ms | -0.99% | -0.12% | 3/6 |
| [vecgame](builds/vecgame.json) | tracepack → vector | 导出 | 28,420.69 → 28,139.52 ms | -0.99% | -0.26% | 3/6 |
| [vecgame](builds/vecgame.json) | vector → limits | 分配 | 7,609.07 → 7,605.58 MiB | -0.05% | -0.05% | 6/6 |
| [vecgame](builds/vecgame.json) | vector → limits | 峰值 | 1,431.87 → 1,439.69 MiB | +0.55% | +0.42% | 0/6 |
| [vecgame](builds/vecgame.json) | vector → limits | 转译 | 27,274.50 → 27,406.00 ms | +0.48% | +0.48% | 2/6 |
| [vecgame](builds/vecgame.json) | vector → limits | 导出 | 28,139.52 → 28,283.38 ms | +0.51% | +0.52% | 2/6 |
| [vecgame](builds/vecgame.json) | limits → prefixil | 分配 | 7,605.58 → 7,457.08 MiB | -1.95% | -1.95% | 6/6 |
| [vecgame](builds/vecgame.json) | limits → prefixil | 峰值 | 1,439.69 → 1,435.62 MiB | -0.28% | -0.14% | 4/6 |
| [vecgame](builds/vecgame.json) | limits → prefixil | 转译 | 27,406.00 → 27,452.00 ms | +0.17% | -0.08% | 3/6 |
| [vecgame](builds/vecgame.json) | limits → prefixil | 导出 | 28,283.38 → 28,315.10 ms | +0.11% | +0.02% | 3/6 |

[公开输入](builds/public-hist.json) 和 [Flipside](builds/game-hist.json) 的诊断构建按方法体 IL 字节数、实际指令条数和解码次数统计。使用这些计数重放 List 的容量倍增，只用于选取待测初值。Flipside 的 130,766 次解码平均每条指令 2.51 字节，按一半字节数加一、上限 512 预分配，估算扩容从 250,672 次降至 10,328 次。表内累计分配则直接来自于 CLI 进程的测量。


两批都显示泛型参数向量复用和 IL 解码器预留空间降低了累计分配。Flipside 第二批总计由 7,628.73 降至 7,457.08 MiB，时间由 28.42 s 到 28.32 s。第一批 decoder 相对 sig 的耗时上升了 2.4%，第二批 prefixil 相对 limits 基本持平，不能将少分配直接解释为加速。压缩队列和推迟构造错误消息的总体收益偏小，暂不采用。


## 大文本的分段存储

原始追加测试的 [CPU 采样](initial-profiles.json)中，memcpy、memset_repstos 和 memcpy_repmovs 合计占 872 / 2,161。即使已经推迟初始化未使用的尾部，tracepack 在公开追加测试中仍累计分配了 1,442,561,608 B。以下试验针对扩容时重复复制整个前缀的代价。

- chunks 在达到 8,000 个 UTF-16 码元的增长上限后按页分配，保留逻辑块的边界与原有预留容量。ToString 和 CopyTo 直接跨页复制。读取更早的字符、就地编辑、格式化回调或浅复制可重新合并为一个缓冲。长文本有改善，但短字符串变慢。
- strpage 另为有足够容量的字符串追加省去通用入口的重复检查。inlinepage 再将单个字符的快速读、写放入头文件。以下两批使用相同的 tracepack 作基准。
- literal 是独立的固定长度追加实验，基于 guardtrace。只在编译器已知长度且运行时输入、剩余容量和存储均匹配时内联拷贝。对可变字符串仍走常规路径。

| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [append](runs/appendv0.csv) | tracepack → chunks | 0 | 144.28 → 77.79 ms | -46.08% | -45.72% | 10/10 | 16.45 → 15.07 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/builderv0.csv) | tracepack → chunks | 0 | 38.24 → 41.43 ms | +8.35% | +8.41% | 0/10 | 13.46 → 13.48 | 105,600,000 |
| [builder_long](runs/builderv0.csv) | tracepack → chunks | 0 | 84.27 → 43.47 ms | -48.41% | -48.00% | 10/10 | 16.71 → 15.62 | 1,043,548,262 → 445,033,062 |
| [builder_index](runs/builderv0.csv) | tracepack → chunks | 0 | 35.03 → 34.98 ms | -0.14% | +0.94% | 4/10 | 14.76 → 14.51 | 228,896,982 → 178,747,542 |
| [builder_edit](runs/builderv0.csv) | tracepack → chunks | 0 | 105.41 → 86.58 ms | -17.86% | -17.97% | 10/10 | 16.71 → 14.86 | 1,043,354,662 → 860,993,062 |
| [append](runs/appendpair0.csv) | tracepack → strpage | 0 | 140.58 → 65.79 ms | -53.20% | -53.63% | 10/10 | 16.45 → 15.07 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/builderpair0.csv) | tracepack → strpage | 0 | 38.67 → 41.40 ms | +7.05% | +7.37% | 1/10 | 13.46 → 13.48 | 105,600,000 |
| [builder_variable](runs/builderpair0.csv) | tracepack → strpage | 0 | 135.23 → 127.01 ms | -6.08% | -6.17% | 8/10 | 14.92 → 14.93 | 481,492,880 |
| [append](runs/appendpair0.csv) | tracepack → inlinepage | 0 | 140.58 → 66.14 ms | -52.95% | -52.93% | 10/10 | 16.45 → 15.06 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 38.67 → 39.01 ms | +0.87% | +0.71% | 2/10 | 13.46 → 13.47 | 105,600,000 |
| [builder_format](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 93.06 → 93.20 ms | +0.15% | +0.14% | 5/10 | 13.47 → 13.47 | 204,298,776 |
| [builder_literals](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 135.97 → 122.83 ms | -9.66% | -10.15% | 10/10 | 14.91 → 14.92 | 481,492,880 |
| [builder_variable](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 135.23 → 126.85 ms | -6.20% | -7.00% | 10/10 | 14.92 → 14.92 | 481,492,880 |
| [builder_long](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 86.20 → 44.11 ms | -48.83% | -47.74% | 10/10 | 16.71 → 15.60 | 1,043,548,262 → 445,033,062 |
| [builder_edit](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 106.44 → 88.49 ms | -16.87% | -16.50% | 10/10 | 16.71 → 14.85 | 1,043,354,662 → 860,993,062 |
| [builder_reuse](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 26.92 → 27.42 ms | +1.87% | +0.55% | 5/10 | 15.56 → 14.59 | 212,239,898 → 212,011,946 |
| [builder_index](runs/builderpair0.csv) | tracepack → inlinepage | 0 | 35.13 → 35.26 ms | +0.37% | +0.23% | 5/10 | 14.75 → 14.85 | 228,896,982 → 178,747,542 |
| [append](runs/lits0.csv) | guardtrace → literal | 0 | 143.08 → 130.78 ms | -8.60% | -9.25% | 12/12 | 16.45 → 16.45 | 1,442,561,608 |
| [builder_short](runs/literals0.csv) | guardtrace → literal | 0 | 38.48 → 36.92 ms | -4.05% | -3.52% | 11/12 | 13.47 → 13.46 | 105,600,000 |
| [builder_variable](runs/literals0.csv) | guardtrace → literal | 0 | 131.00 → 131.55 ms | +0.42% | +0.06% | 6/12 | 14.94 → 14.93 | 481,492,880 |
| [builder_literals](runs/literals0.csv) | guardtrace → literal | 0 | 133.81 → 85.92 ms | -35.79% | -35.61% | 12/12 | 14.95 → 14.93 | 481,492,880 |
| [builder_long](runs/literals0.csv) | guardtrace → literal | 0 | 83.45 → 83.47 ms | +0.02% | +0.21% | 6/12 | 16.71 → 16.70 | 1,043,548,262 |
| [append](runs/appendv1.csv) | tracepack → chunks | 1 | 155.13 → 87.97 ms | -43.29% | -43.87% | 10/10 | 23.34 → 23.82 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/builderv1.csv) | tracepack → chunks | 1 | 38.56 → 41.76 ms | +8.29% | +6.75% | 0/10 | 13.96 → 13.98 | 105,600,000 |
| [builder_long](runs/builderv1.csv) | tracepack → chunks | 1 | 96.89 → 54.12 ms | -44.14% | -44.41% | 10/10 | 20.82 → 21.13 | 1,043,548,262 → 445,033,062 |
| [builder_index](runs/builderv1.csv) | tracepack → chunks | 1 | 39.75 → 40.75 ms | +2.51% | +3.05% | 0/10 | 20.47 → 21.30 | 228,896,982 → 178,747,542 |
| [builder_edit](runs/builderv1.csv) | tracepack → chunks | 1 | 117.12 → 110.39 ms | -5.74% | -5.49% | 10/10 | 21.00 → 23.85 | 1,043,354,662 → 860,993,062 |
| [append](runs/appendpair1.csv) | tracepack → strpage | 1 | 157.44 → 86.70 ms | -44.93% | -45.44% | 10/10 | 23.39 → 23.79 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/builderpair1.csv) | tracepack → strpage | 1 | 39.10 → 41.54 ms | +6.24% | +7.14% | 0/10 | 13.96 → 13.98 | 105,600,000 |
| [builder_variable](runs/builderpair1.csv) | tracepack → strpage | 1 | 138.62 → 128.84 ms | -7.05% | -6.17% | 8/10 | 19.89 → 19.91 | 481,492,880 |
| [append](runs/appendpair1.csv) | tracepack → inlinepage | 1 | 157.44 → 86.94 ms | -44.78% | -45.15% | 10/10 | 23.39 → 23.79 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 39.10 → 39.57 ms | +1.21% | +1.40% | 3/10 | 13.96 → 13.97 | 105,600,000 |
| [builder_format](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 93.00 → 93.50 ms | +0.53% | +0.99% | 3/10 | 14.54 → 14.54 | 204,298,776 |
| [builder_literals](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 139.61 → 129.07 ms | -7.55% | -10.32% | 10/10 | 19.89 → 19.90 | 481,492,880 |
| [builder_variable](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 138.62 → 129.04 ms | -6.91% | -6.05% | 9/10 | 19.89 → 19.90 | 481,492,880 |
| [builder_long](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 95.98 → 53.48 ms | -44.28% | -44.65% | 10/10 | 20.82 → 21.12 | 1,043,548,262 → 445,033,062 |
| [builder_edit](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 117.37 → 106.48 ms | -9.28% | -8.88% | 9/10 | 21.00 → 21.18 | 1,043,354,662 → 860,993,062 |
| [builder_reuse](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 29.31 → 29.64 ms | +1.11% | +0.82% | 4/10 | 19.14 → 20.44 | 212,239,898 → 212,011,946 |
| [builder_index](runs/builderpair1.csv) | tracepack → inlinepage | 1 | 39.51 → 40.91 ms | +3.56% | +4.10% | 1/10 | 20.36 → 21.89 | 228,896,982 → 178,747,542 |
| [append](runs/lits1.csv) | guardtrace → literal | 1 | 155.35 → 141.70 ms | -8.79% | -7.43% | 12/12 | 23.12 → 23.11 | 1,442,561,608 |
| [builder_short](runs/literals1.csv) | guardtrace → literal | 1 | 38.58 → 36.98 ms | -4.13% | -3.19% | 11/12 | 13.98 → 13.97 | 105,600,000 |
| [builder_variable](runs/literals1.csv) | guardtrace → literal | 1 | 136.44 → 135.10 ms | -0.98% | +0.26% | 5/12 | 19.96 → 19.94 | 481,492,880 |
| [builder_literals](runs/literals1.csv) | guardtrace → literal | 1 | 137.16 → 91.72 ms | -33.13% | -32.97% | 12/12 | 19.95 → 19.95 | 481,492,880 |
| [builder_long](runs/literals1.csv) | guardtrace → literal | 1 | 96.52 → 95.15 ms | -1.42% | -0.86% | 9/12 | 20.57 → 20.56 | 1,043,548,262 |

以上属于候选测量。复审还发现从页转为平面缓冲时，克隆可能在释放旧页链前使用新缓冲追加。后续版本的批量读取优先使用已发布的平面缓冲，另有未初始化对象的空追加检查。

## 反射分析、方法体与签名

[Flipside 的分配采样](builds/heapgame.json)来自单独的 dotnet-trace GCAllocationTick 运行。按堆栈归属估算，SummaryValue 的构造函数占约 490 MiB，BuildBodyDeps 约 271 MiB，ILDecoder.DecodeCore 约 359 MiB。堆栈是采样值，包含下级调用的统计不能相加。表格来自单独的进程计数器，不在跟踪器中计时。

g0 对应 c1dc3ece。每一步累计，defer 延迟创建 13 类反射证据列表并避免在合并中创建空列表。merge 在只有单个非集合项时避免构造访问集合，缓存命中时不再构造新的结果。snap 精确分配已解析方法的操作数和局部变量快照，并按需创建令牌索引。flow 再叠加前述泛型向量复用与 IL 列表初始容量调整。每种输入各五轮，轮换工具顺序，重新计算目录内容和计数器。公开输入首轮五个进程耗时都超过 15 秒，后面都在 8 秒内，保留全部样本。

| 导出批次 | 前 → 后 | 指标 | 中位数 | 变化 | 配对中位数 | 较低轮数 |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| [sumpublic](builds/sumpublic.json) | g0 → defer | 分配 | 1,177.70 → 1,176.02 MiB | -0.14% | -0.14% | 5/5 |
| [sumpublic](builds/sumpublic.json) | g0 → defer | 峰值 | 353.12 → 353.26 MiB | +0.04% | +0.04% | 2/5 |
| [sumpublic](builds/sumpublic.json) | g0 → defer | ILDiet | 3,990.00 → 3,913.00 ms | -1.93% | -1.02% | 4/5 |
| [sumpublic](builds/sumpublic.json) | g0 → defer | 导出 | 7,585.32 → 7,471.29 ms | -1.50% | -2.45% | 4/5 |
| [sumpublic](builds/sumpublic.json) | defer → merge | 分配 | 1,176.02 → 1,175.49 MiB | -0.05% | -0.05% | 5/5 |
| [sumpublic](builds/sumpublic.json) | defer → merge | 峰值 | 353.26 → 352.97 MiB | -0.08% | +0.07% | 2/5 |
| [sumpublic](builds/sumpublic.json) | defer → merge | ILDiet | 3,913.00 → 3,963.00 ms | +1.28% | +0.78% | 2/5 |
| [sumpublic](builds/sumpublic.json) | defer → merge | 导出 | 7,471.29 → 7,523.42 ms | +0.70% | +0.70% | 1/5 |
| [sumpublic](builds/sumpublic.json) | merge → snap | 分配 | 1,175.49 → 1,169.22 MiB | -0.53% | -0.53% | 5/5 |
| [sumpublic](builds/sumpublic.json) | merge → snap | 峰值 | 352.97 → 352.57 MiB | -0.11% | -0.10% | 4/5 |
| [sumpublic](builds/sumpublic.json) | merge → snap | ILDiet | 3,963.00 → 4,004.00 ms | +1.03% | +1.03% | 2/5 |
| [sumpublic](builds/sumpublic.json) | merge → snap | 导出 | 7,523.42 → 7,660.39 ms | +1.82% | +0.84% | 1/5 |
| [sumpublic](builds/sumpublic.json) | snap → flow | 分配 | 1,169.22 → 1,157.12 MiB | -1.03% | -1.03% | 5/5 |
| [sumpublic](builds/sumpublic.json) | snap → flow | 峰值 | 352.57 → 352.29 MiB | -0.08% | -0.42% | 5/5 |
| [sumpublic](builds/sumpublic.json) | snap → flow | ILDiet | 4,004.00 → 3,993.00 ms | -0.27% | -0.87% | 3/5 |
| [sumpublic](builds/sumpublic.json) | snap → flow | 导出 | 7,660.39 → 7,618.35 ms | -0.55% | -0.45% | 3/5 |
| [sumpublic](builds/sumpublic.json) | g0 → flow | 分配 | 1,177.70 → 1,157.12 MiB | -1.75% | -1.75% | 5/5 |
| [sumpublic](builds/sumpublic.json) | g0 → flow | 峰值 | 353.12 → 352.29 MiB | -0.24% | -0.20% | 5/5 |
| [sumpublic](builds/sumpublic.json) | g0 → flow | ILDiet | 3,990.00 → 3,993.00 ms | +0.08% | -0.20% | 3/5 |
| [sumpublic](builds/sumpublic.json) | g0 → flow | 导出 | 7,585.32 → 7,618.35 ms | +0.44% | -0.53% | 3/5 |
| [sumgame](builds/sumgame.json) | g0 → defer | 分配 | 7,628.17 → 7,248.85 MiB | -4.97% | -4.97% | 5/5 |
| [sumgame](builds/sumgame.json) | g0 → defer | 峰值 | 1,437.05 → 1,436.93 MiB | -0.01% | -0.29% | 3/5 |
| [sumgame](builds/sumgame.json) | g0 → defer | ILDiet | 16,220.00 → 15,568.00 ms | -4.02% | -4.02% | 4/5 |
| [sumgame](builds/sumgame.json) | g0 → defer | 导出 | 28,774.11 → 28,090.07 ms | -2.38% | -2.32% | 4/5 |
| [sumgame](builds/sumgame.json) | defer → merge | 分配 | 7,248.85 → 7,165.52 MiB | -1.15% | -1.14% | 5/5 |
| [sumgame](builds/sumgame.json) | defer → merge | 峰值 | 1,436.93 → 1,431.84 MiB | -0.35% | -0.31% | 3/5 |
| [sumgame](builds/sumgame.json) | defer → merge | ILDiet | 15,568.00 → 15,834.00 ms | +1.71% | +1.62% | 2/5 |
| [sumgame](builds/sumgame.json) | defer → merge | 导出 | 28,090.07 → 28,530.85 ms | +1.57% | +1.23% | 1/5 |
| [sumgame](builds/sumgame.json) | merge → snap | 分配 | 7,165.52 → 7,102.19 MiB | -0.88% | -0.88% | 5/5 |
| [sumgame](builds/sumgame.json) | merge → snap | 峰值 | 1,431.84 → 1,457.76 MiB | +1.81% | +1.46% | 1/5 |
| [sumgame](builds/sumgame.json) | merge → snap | ILDiet | 15,834.00 → 15,750.00 ms | -0.53% | -0.53% | 3/5 |
| [sumgame](builds/sumgame.json) | merge → snap | 导出 | 28,530.85 → 27,893.32 ms | -2.23% | -2.02% | 5/5 |
| [sumgame](builds/sumgame.json) | snap → flow | 分配 | 7,102.19 → 6,934.21 MiB | -2.37% | -2.37% | 5/5 |
| [sumgame](builds/sumgame.json) | snap → flow | 峰值 | 1,457.76 → 1,457.19 MiB | -0.04% | -0.11% | 3/5 |
| [sumgame](builds/sumgame.json) | snap → flow | ILDiet | 15,750.00 → 15,547.00 ms | -1.29% | -0.73% | 4/5 |
| [sumgame](builds/sumgame.json) | snap → flow | 导出 | 27,893.32 → 27,881.00 ms | -0.04% | +0.45% | 2/5 |
| [sumgame](builds/sumgame.json) | g0 → flow | 分配 | 7,628.17 → 6,934.21 MiB | -9.10% | -9.11% | 5/5 |
| [sumgame](builds/sumgame.json) | g0 → flow | 峰值 | 1,437.05 → 1,457.19 MiB | +1.40% | +1.13% | 0/5 |
| [sumgame](builds/sumgame.json) | g0 → flow | ILDiet | 16,220.00 → 15,547.00 ms | -4.15% | -4.08% | 4/5 |
| [sumgame](builds/sumgame.json) | g0 → flow | 导出 | 28,774.11 → 27,881.00 ms | -3.10% | -3.16% | 5/5 |

Flipside 的组合导出中位数降低了 3.10%，累计分配降低了 9.10%，峰值工作集增加了 1.40%。其中 merge 的导出时间增加了 1.57%，snap 增加峰值的同时缩短了导出时间。公开输入的变化主要是分配量，整体耗时没有改善。组合对照不能代替对这些单项取舍的验证。

## Windows 构建链

### 延迟加载导入库

使用 ByRefArrays 的同一份托管输入、原生库和自定义入口。入口先直接导入 None，再调用托管入口。每个版本独立构建一次，随后交替运行八轮配置和构建，每次启动宿主检查返回值 100。对比 g0 与 delayfix，使用 MSVC、Ninja、Release 和四个构建任务。见 [测量脚本](../../delay_compare.py) 与 [原始记录](delay.json)。

| 任务 | 之前 → 之后 | 变化 | 配对中位数 | 较低轮数 |
| --- | ---: | ---: | ---: | ---: |
| 重新配置 | 746.43 → 699.21 ms | -6.33% | -5.14% | 8/8 |
| 重复构建 | 556.85 → 142.59 ms | -74.39% | -74.30% | 8/8 |
| 两步合计 | 1,304.69 → 845.18 ms | -35.22% | -34.94% | 8/8 |

原先八轮都重写钩子源文件和导入库，各重编一个对象并重新链接。改后八轮均为零。检查记录中的三列布尔值分别是钩子源、导入库、EXE 是否更新。编辑导入符号、添加大小写不同的模块别名、替换资产清单或 DLL、删除导入库和最后一次无修改构建都符合依赖关系。每步都在两个 GC 模式下启动宿主。另用 Ninja Multi-Config 在同一构建树分别生成 Debug 和 Release 的 lib 与 exp 文件，Release 完整链接后两种 GC 模式均返回 100。

### MSVC 运行时预编译头

g0 与 rtpch2 共用公开基准的冻结输入、四个构建任务、关闭 curl。运行时按桌面 MSVC C++ 的头文件顺序选择编译单元。每次干净构建多一个预编译头对象，配置、编译、空构建、单个生成源的编辑分别计时。命令用 build_compare.py 和 --no-curl。

| 导出批次 | 前 → 后 | 指标 | 中位数 | 变化 | 配对中位数 | 较低轮数 |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| [pchtrial](builds/pchtrial.json) | g0 → rtpch2 | 导出 | 7,635.00 → 7,792.50 ms | +2.06% | +2.21% | 1/5 |
| [pchtrial](builds/pchtrial.json) | g0 → rtpch2 | 配置 | 3,938.60 → 3,851.40 ms | -2.21% | -2.70% | 3/5 |
| [pchtrial](builds/pchtrial.json) | g0 → rtpch2 | 编译 | 13,805.40 → 11,485.90 ms | -16.80% | -16.82% | 5/5 |
| [pchtrial](builds/pchtrial.json) | g0 → rtpch2 | 重复构建 | 127.90 → 131.40 ms | +2.74% | -0.08% | 3/5 |
| [pchtrial](builds/pchtrial.json) | g0 → rtpch2 | 单文件增量 | 2,071.10 → 2,097.40 ms | +1.27% | +2.25% | 0/5 |

五轮编译均缩短，EXE 从 2,036,224 增至 2,037,248 字节。重新配置后的构建没有重编或重新链接，触碰一个生成源均重编一个对象。rtpch2 首次导出为 18.47 秒，保留在统计中。预编译头改变的是原生构建，导出耗时的波动不算收益。WindowsMarshalling 依次开启、关闭、再开启 DN2CPP_PCH，两种 GC 下均与 CoreCLR 输出一致。

## 分段存储复测与放弃原因

g0 是同期连续缓冲。safepage 将分页历史放在独立对象中，向读取方发布连续缓冲后才释放页链，并在原生回写前恢复可写连续布局。safelit 再加入固定长度追加。12 轮交错，每组都保留 CoreCLR 与 SDK NativeAOT。表格按相同输入与相同 GC 比较。

| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [append](runs/appdone0.csv) | g0 → safepage | 0 | 138.97 → 66.87 ms | -51.89% | -52.38% | 12/12 | 16.45 → 15.07 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/blddone0.csv) | g0 → safepage | 0 | 37.40 → 39.15 ms | +4.69% | +4.31% | 0/12 | 13.47 → 13.47 | 105,600,000 |
| [builder_format](runs/blddone0.csv) | g0 → safepage | 0 | 88.90 → 91.67 ms | +3.12% | +2.77% | 1/12 | 13.48 → 13.48 | 204,298,776 |
| [builder_literals](runs/blddone0.csv) | g0 → safepage | 0 | 130.08 → 119.03 ms | -8.50% | -8.04% | 12/12 | 14.94 → 14.95 | 481,492,880 |
| [builder_variable](runs/blddone0.csv) | g0 → safepage | 0 | 127.10 → 121.04 ms | -4.77% | -4.65% | 12/12 | 14.94 → 14.95 | 481,492,880 |
| [builder_long](runs/blddone0.csv) | g0 → safepage | 0 | 82.80 → 40.76 ms | -50.77% | -50.70% | 12/12 | 16.71 → 15.61 | 1,043,548,262 → 445,033,062 |
| [builder_edit](runs/blddone0.csv) | g0 → safepage | 0 | 103.17 → 89.24 ms | -13.50% | -13.07% | 12/12 | 16.71 → 14.85 | 1,043,354,662 → 860,993,062 |
| [builder_reuse](runs/blddone0.csv) | g0 → safepage | 0 | 25.38 → 26.55 ms | +4.60% | +4.49% | 3/12 | 15.55 → 14.59 | 212,239,898 → 212,011,946 |
| [builder_index](runs/blddone0.csv) | g0 → safepage | 0 | 33.84 → 42.04 ms | +24.26% | +24.00% | 0/12 | 14.75 → 14.36 | 228,896,982 → 178,747,542 |
| [append](runs/appdone0.csv) | g0 → safelit | 0 | 138.97 → 68.13 ms | -50.98% | -50.93% | 12/12 | 16.45 → 15.07 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/blddone0.csv) | g0 → safelit | 0 | 37.40 → 38.41 ms | +2.71% | +2.01% | 3/12 | 13.47 → 13.49 | 105,600,000 |
| [builder_format](runs/blddone0.csv) | g0 → safelit | 0 | 88.90 → 91.95 ms | +3.43% | +2.89% | 0/12 | 13.48 → 13.49 | 204,298,776 |
| [builder_literals](runs/blddone0.csv) | g0 → safelit | 0 | 130.08 → 84.15 ms | -35.31% | -35.50% | 12/12 | 14.94 → 14.96 | 481,492,880 |
| [builder_variable](runs/blddone0.csv) | g0 → safelit | 0 | 127.10 → 122.32 ms | -3.76% | -3.83% | 12/12 | 14.94 → 14.96 | 481,492,880 |
| [builder_long](runs/blddone0.csv) | g0 → safelit | 0 | 82.80 → 41.95 ms | -49.34% | -49.48% | 12/12 | 16.71 → 15.62 | 1,043,548,262 → 445,033,062 |
| [builder_edit](runs/blddone0.csv) | g0 → safelit | 0 | 103.17 → 89.65 ms | -13.11% | -12.86% | 12/12 | 16.71 → 14.86 | 1,043,354,662 → 860,993,062 |
| [builder_reuse](runs/blddone0.csv) | g0 → safelit | 0 | 25.38 → 26.63 ms | +4.91% | +5.16% | 2/12 | 15.55 → 14.61 | 212,239,898 → 212,011,946 |
| [builder_index](runs/blddone0.csv) | g0 → safelit | 0 | 33.84 → 41.87 ms | +23.74% | +22.59% | 0/12 | 14.75 → 14.72 | 228,896,982 → 178,747,542 |
| [append](runs/appdone1.csv) | g0 → safepage | 1 | 154.22 → 85.12 ms | -44.81% | -44.75% | 12/12 | 23.12 → 23.81 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/blddone1.csv) | g0 → safepage | 1 | 38.66 → 40.50 ms | +4.74% | +4.93% | 1/12 | 13.98 → 13.98 | 105,600,000 |
| [builder_format](runs/blddone1.csv) | g0 → safepage | 1 | 91.43 → 95.12 ms | +4.04% | +4.13% | 0/12 | 14.11 → 14.55 | 204,298,776 |
| [builder_literals](runs/blddone1.csv) | g0 → safepage | 1 | 137.03 → 127.64 ms | -6.85% | -6.83% | 12/12 | 19.95 → 19.96 | 481,492,880 |
| [builder_variable](runs/blddone1.csv) | g0 → safepage | 1 | 134.81 → 128.36 ms | -4.78% | -4.46% | 12/12 | 19.95 → 19.96 | 481,492,880 |
| [builder_long](runs/blddone1.csv) | g0 → safepage | 1 | 93.52 → 51.83 ms | -44.58% | -44.70% | 12/12 | 20.70 → 21.12 | 1,043,548,262 → 445,033,062 |
| [builder_edit](runs/blddone1.csv) | g0 → safepage | 1 | 115.58 → 104.49 ms | -9.60% | -9.79% | 12/12 | 20.88 → 20.96 | 1,043,354,662 → 860,993,062 |
| [builder_reuse](runs/blddone1.csv) | g0 → safepage | 1 | 29.03 → 29.07 ms | +0.14% | +0.40% | 4/12 | 19.13 → 20.45 | 212,239,898 → 212,011,946 |
| [builder_index](runs/blddone1.csv) | g0 → safepage | 1 | 38.82 → 47.90 ms | +23.39% | +22.97% | 0/12 | 20.69 → 21.96 | 228,896,982 → 178,747,542 |
| [append](runs/appdone1.csv) | g0 → safelit | 1 | 154.22 → 86.41 ms | -43.97% | -43.96% | 12/12 | 23.12 → 23.81 | 1,442,561,608 → 469,491,208 |
| [builder_short](runs/blddone1.csv) | g0 → safelit | 1 | 38.66 → 39.96 ms | +3.36% | +2.69% | 1/12 | 13.98 → 14.00 | 105,600,000 |
| [builder_format](runs/blddone1.csv) | g0 → safelit | 1 | 91.43 → 94.53 ms | +3.39% | +3.93% | 0/12 | 14.11 → 14.58 | 204,298,776 |
| [builder_literals](runs/blddone1.csv) | g0 → safelit | 1 | 137.03 → 90.77 ms | -33.76% | -34.07% | 12/12 | 19.95 → 19.98 | 481,492,880 |
| [builder_variable](runs/blddone1.csv) | g0 → safelit | 1 | 134.81 → 129.72 ms | -3.77% | -4.20% | 11/12 | 19.95 → 19.98 | 481,492,880 |
| [builder_long](runs/blddone1.csv) | g0 → safelit | 1 | 93.52 → 52.49 ms | -43.87% | -44.74% | 12/12 | 20.70 → 21.14 | 1,043,548,262 → 445,033,062 |
| [builder_edit](runs/blddone1.csv) | g0 → safelit | 1 | 115.58 → 104.85 ms | -9.29% | -10.49% | 12/12 | 20.88 → 20.68 | 1,043,354,662 → 860,993,062 |
| [builder_reuse](runs/blddone1.csv) | g0 → safelit | 1 | 29.03 → 29.71 ms | +2.33% | +3.19% | 1/12 | 19.13 → 20.46 | 212,239,898 → 212,011,946 |
| [builder_index](runs/blddone1.csv) | g0 → safelit | 1 | 38.82 → 47.20 ms | +21.60% | +19.72% | 0/12 | 20.69 → 21.97 | 228,896,982 → 178,747,542 |

**放弃分页方案**。safepage 的公开追加累计分配从 1,442,561,608 降到 469,491,208 字节，长文本时间约减半，但逐字索引从 33.84 变为 42.04 ms，增量 GC 下从 38.82 变为 47.90 ms，短文本和格式化也变慢。safelit 仍有该问题。这两个候选都没有进入运行时。

[SegmentedText](../../../SegmentedText) 的 MarshalText=true 配置覆盖并发读取、浅复制、再入格式化、强制 GC、索引、截断和 Windows 原生写回。容量需要在同一运行时比较。在 8,000 + 8,000 容量的例子中，CoreCLR 回写后保留 8,000，SDK NativeAOT 宽字符输出保留 16,000，窄字符空输出保留 9,601。因此先比较同样历史下有无预先索引写入的容量，校验内容及后续追加，再恢复预留容量计算跨运行时摘要。g0 与两版候选在两种 GC 下均通过 81 项，摘要均为 2505959291687759623。

## 框架资源压缩

按原序逐个对比逻辑名称、原长和解码后的全部字节，包括尾零。公开输入共有 3 个资源，压缩其中 1 个，资源数据 212,084 → 108,678 B。MoleWorld 共有 118 个资源，压缩其中 7 个，数据 1,497,317 → 1,234,904 B。资源读取探针有 100 个，压缩其中 6 个，数据 804,884 → 564,626 B。资源按需展开的两种策略都通过了 200,636 字节的 CoreLib 完整流及并发读取校验。

- respack 首次访问时缓存展开数据。缺少程序级总预算，缓存会常驻，且不能在协作收集的等待区内分配。
- packcas 设置 512 KiB 程序级上限，在锁外分配后发布。反射流直接解码到返回数组。公开基准 EXE 从 2,036,224 降到 1,933,312 B，生成 C++ 从 4,924,131 降到 4,588,776 B。
- 资源专项的 SDK NativeAOT 11.0.1 控制镜像没有这个 CoreLib 资源。manifest 返回缺少流，resmanager 报 MissingManifestResourceException。这里保留镜像摘要和原因，只用 CoreCLR 提供计时及结果校验。正式公开测试和游戏对照不受影响。首读在预热中，manifest 计 1,200 次开流、取长度及首字节，resmanager 计 10,000 次字符串查询。

| 负载 | 前 → 后 | GC | 时间中位数 | 变化 | 配对中位数 | 较快轮数 | 峰值 MiB | 分配 B |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| [manifest](runs/readperf0.csv) | g0 → respack | 0 | 24.44 → 24.54 ms | +0.40% | +0.81% | 3/12 | 14.20 → 14.07 | 240,868,800 |
| [resmanager](runs/readperf0.csv) | g0 → respack | 0 | 48.03 → 48.10 ms | +0.14% | +0.29% | 6/12 | 10.64 → 10.81 | 680,024 |
| [manifest](runs/readperf0.csv) | g0 → packcas | 0 | 24.44 → 318.35 ms | +1202.38% | +1205.84% | 0/12 | 14.20 → 14.10 | 240,868,800 |
| [resmanager](runs/readperf0.csv) | g0 → packcas | 0 | 48.03 → 47.78 ms | -0.52% | +0.09% | 6/12 | 10.64 → 10.83 | 680,024 |
| [manifest](runs/readperf1.csv) | g0 → respack | 1 | 28.26 → 28.36 ms | +0.34% | +0.09% | 5/12 | 19.34 → 19.20 | 240,868,800 |
| [resmanager](runs/readperf1.csv) | g0 → respack | 1 | 47.53 → 47.91 ms | +0.80% | +0.63% | 4/12 | 11.13 → 11.31 | 680,024 |
| [manifest](runs/readperf1.csv) | g0 → packcas | 1 | 28.26 → 324.28 ms | +1047.45% | +1037.18% | 0/12 | 19.34 → 19.24 | 240,868,800 |
| [resmanager](runs/readperf1.csv) | g0 → packcas | 1 | 47.53 → 47.30 ms | -0.48% | -0.47% | 9/12 | 11.13 → 11.33 | 680,024 |

**不采用这两个实现**。packcas 在两种模式下分别从 24.44 增至 318.35 ms、28.26 增至 324.28 ms，反复打开同一流会反复解码。respack 的热路径接近对照，仍有前述内存及同步问题。另观察到资源管理器的名称查找在这批测试中约需 48 ms，CoreCLR 约 0.58 ms。此差距包含不同流和资源实现的成本，尚未按独立改动验证收益。
