# 托管堆与垃圾回收

WindAOT 生成非移动的标记清扫回收器。[Heap.cs](../src/WindAOT/Runtime/Heap.cs) 负责对象、根帧、标记和释放。[WindowsThreads.cs](../src/WindAOT/Runtime/WindowsThreads.cs) 管理线程根和进出托管堆的互斥锁。[DesktopHandles.cs](../src/WindAOT/Runtime/DesktopHandles.cs) 在 Windows 上处理句柄、依赖关系、弱引用和终结器。

## 运行诊断

Windows 默认开启小对象复用，portable 默认关闭。GC 统计和内部根范围筛选均需显式开启。直接编译时，给所有翻译单元和预编译头传入同名宏，例如 GCC 的 `-DWINDAOT_GC_STATS=1` 或 MSVC 的 `/DWINDAOT_SMALL_POOL=0`。不要混用配置不同的编译产物。

| CMake 选项 | Verify 参数 | 作用 |
| --- | --- | --- |
| `WINDAOT_GC_STATS` | `--gc-stats` | 程序入口退出前在标准错误流报告一次 JSON。关闭时预处理移除计数、时钟和报告代码 |
| `WINDAOT_SMALL_POOL` | `--small-pool`、`--no-small-pool` | 复用小对象分配块，ASan 构建强制关闭 |
| `WINDAOT_INTERIOR_RANGE` | `--interior-range` | 跳过所有地址都在托管堆边界外的内部根批次 |

在 Windows 单目标控制台工程的源码目录中，可以用以下命令单独建立统计版。GUI 工程需重定向标准错误流，也可以在配置时设置 `-DWINDAOT_GUI=OFF`。

```powershell
cmake -S . -B build-stats -A x64 -DWINDAOT_GC_STATS=ON
cmake --build build-stats --config Release
.\build-stats\Release\program.exe 2> gc.log
$prefix = '[WindAOT-gc] '
$line = Get-Content gc.log | Where-Object { $_.StartsWith($prefix) }
$gc = $line.Substring($prefix.Length) | ConvertFrom-Json
$gc | Select-Object allocations, allocated_bytes, collections, max_pause_ns, peak_live_bytes
```

统计从进程中的首次托管操作开始，含启动分配。Windows 正常结束时先等待前台线程，再在持有堆锁时输出。未处理的入口异常也走报告路径。退出时额外执行的 `collect()` 或 `sweep()` 不计入结果。原生崩溃、工作线程中止和外部强制结束无法保证有报告。静态库没有自动报告入口。

### 版本 1 的字段

字节数按 `sizeof(Object) + payload` 记账。程序自己的 `shape`、原生附件、C++ 容器、系统分配器开销和进程工作集各有不同口径，需要另行测量。时间取自 `std::chrono::steady_clock`，以整数纳秒报告，实际分辨率由平台决定。

| 字段 | 读法 |
| --- | --- |
| `object_header_bytes`、`allocations`、`allocated_bytes`、`freed_objects` | 对象头大小、成功创建的托管对象数、累计分配字节和逻辑回收对象数。复用块也算一次托管分配 |
| `heap_bytes`、`peak_heap_bytes`、`peak_live_bytes` | 报告时尚未回收的对象总量、任意时刻的最高值、每次清扫后存活量的最高值。未发生回收时最后一项为零 |
| `collections`、`pause_ns`、`max_pause_ns`、`pause_histogram` | 回收次数、累计暂停、最大暂停和分布。包含显式回收、阈值触发、压力模式和分配失败重试 |
| `roots_ns`、`trace_ns`、`sweep_ns` | 根扫描、传递标记和清扫的总耗时，三项之和等于 `pause_ns`。Windows 包含终结器入队及弱引用处理。执行终结器可能释放堆锁或递归回收，这段执行时间单独排除 |
| `frames`、`root_slots`、`marked_objects` | 历次扫描过的根帧、槽位和实际取出处理的已标记对象。多次回收可重复计入同一对象 |
| `interior_roots`、`interior_batches`、`interior_skipped_batches` | 非空内部根、排序批数、非空堆上跳过全堆遍历的批数。包含栈地址和重复地址 |
| `interior_scanned_objects`、`interior_hits`、`interior_ns` | 实际遍历的对象数、通过内部根新增标记的对象数、处理批次耗时。每个完整批次访问全堆，含已标记对象。耗时已包含在 `roots_ns` 中 |
| `pool_limit_bytes`、`pool_cached_bytes`、`peak_pool_cached_bytes`、`pool_reuses` | 启用的缓存上限、报告时缓存量、缓存峰值和复用次数。关闭时均为零。缓存量与托管堆存活量分开 |
| `post_gc_pool_bytes_sum` | 各次清扫结束时的缓存字节数之和。回收次数非零时，除以 `collections` 得到平均留存量 |
| `heap_lock_acquires`、`heap_lock_wait_ns`、`max_heap_lock_wait_ns`、`heap_lock_wait_histogram` | Windows 成功取得堆锁的次数、累计获取耗时、最大值和分布。包含无竞争加锁、调度延迟及计时成本。各线程耗时可能重叠 |
| `heap_lock_yields` | 检查点发现等待者并主动释放堆锁的次数。portable 模式的所有堆锁计数为零 |

两个直方图各有 27 桶，桶内为独立样本数。索引 0 的上界为 `histogram_first_ns`（125 ns）。索引 1 至 25 的上界逐次翻倍，含上界。索引 26 收纳超过 4,194,304,000 ns 的样本。累计计数首次达到 `ceil(0.99 × 样本数)` 的桶可以给出 P99 所在区间，最后一桶用实测最大值作上界。没有样本时不报百分位。

## 对照与安全边界

正式计时使用关闭统计、调用跟踪和 `WINDAOT_GC_STRESS` 的 Release 版。先对同一份输入比较返回值和状态摘要，再在相同编译器、优化选项、位宽和线程条件下交替串行运行。将冷启动、稳态和采样版分开。四组分别使用全关、仅开缓存、仅开内部根筛选和两者都开。检查每 tick 中位数和 P99 时也要记录进程峰值内存。

### 小对象复用

[SmallPool.cs](../src/WindAOT/Runtime/SmallPool.cs) 按有效负载的确切字节数分 257 个槽，覆盖 0 至 256 字节。缓存只保留已清扫对象的内存块，合计上限 524,288 字节，含对象头。空闲链表节点直接放在原对象头的位置。每个块独立来自 `calloc`，无需分割、补齐或跨页定位。大对象和超过上限的块立即退还系统。固定槽表另占 257 个指针和一个 `size_t`。

清扫先销毁 Windows 附件、释放数组形状并结束对象生命周期。复用时清零全部有效负载，用 placement new 重新初始化头部。缓存不进入根集合，不改变 `live_bytes` 和回收阈值。`calloc` 失败时释放缓存、执行回收、释放本轮刚回收的缓存块，然后重试一次。再次失败沿用预分配的内存不足异常。portable 退出、`windaot_reset()` 和 Windows 进程退出都会清空池。

### 内部指针

每批最多 256 个非空地址，排序后以负载起点查找第一个候选。合法范围包含尾后地址，覆盖空切片和零字节对象。启用筛选后，分配时扩展托管负载的最小和最大地址范围，空堆时重置。清扫后暂存的旧边界只会多做扫描。批次可能同时含低地址的静态数据和高地址的栈数据，因此用排序后的第一个不低于堆下界的地址判断是否需要遍历。没有改变根的注册、批量容量或命中后的精确检查。

### 根与堆锁

[MethodEmitter.cs](../src/WindAOT/MethodEmitter.cs) 按方法注册参数、局部变量和临时槽位。[ReferenceSlots.cs](../src/WindAOT/ReferenceSlots.cs) 复用求值栈上由表达式初始化的临时对象引用。一条 IL 指令弹出实参后仍可能分配、调用或让出堆锁，因此只在整条指令生成完毕后清空已消费的槽。`dup` 和类型转换仍在用的同名槽保持有效。跨块跳转先完成目标参数的并行复制，再释放原槽。

局部变量、结构体、托管内部指针、异常保存槽和块参数仍独立注册。跳到异常处理代码时，失效的临时槽可能保留到重用或方法返回。[测试](../tests/Handles/TemporaryRoots.cs) 在调用、分支、初始化器和内部指针的使用过程中强制回收，并单独用弱引用检查最后一次使用后的释放。JIT 也可能延长局部对象的生命周期，该项按目标自己的回收策略检查。

Windows 由 `ManagedExecution` 持有堆锁，原生等待期间保留帧并释放锁，每 128 次线程检查点检查一次等待者。锁也保护线程根、句柄表和部分原子操作的实现。要判断是否需要调整让出策略，先看多线程工作负载的获取次数、等待分布、主动让出次数和前后台线程完成情况。单线程上的大量分配本身无法证明锁竞争。

## 如何复测

从仓库根目录执行。测试驱动按启用的选项在 `artifacts/verify-v1` 下分目录输出。`--gc-stats` 检查直方图、分阶段计时、缓存计数和异常退出，保留原程序输出比对。`--stress` 会在每次托管分配前强制回收，适合查找失效引用。

```powershell
dotnet build tests/Verify -c Release
$verify = 'tests/Verify/bin/Release/net10.0/Verify.dll'
$checks = '--gc-stats', '--small-pool', '--interior-range', '--stress'
dotnet $verify --projects Smoke,Buffers,Physics --targets x64,x86 @checks
dotnet $verify --windows --projects Workers,Handles,SocketFlow --targets x64,x86 @checks
dotnet $verify --wsl --projects Buffers --targets ppc32,ppc64 @checks
dotnet $verify --wsl --projects Buffers --targets x64 --sanitize @checks
```

工具链和 `--sysroot` 用法见[跨架构验证说明](testing.md)。Windows 的 `Handles --pressure` 还会先分配一个超过当前阈值的数组，再连续两次报告少量原生内存压力。WindAOT 先判断堆是否已到达阈值，避免无符号减法下溢。第一次报告触发回收，存活量重新计量后第二次无需回收。这个测试只检查 WindAOT 的调度策略，.NET 会自行判断回收收益。[Microsoft 对内存压力的说明](https://learn.microsoft.com/en-us/dotnet/api/system.gc.addmemorypressure?view=net-10.0)

[原生探针](../tests/Heap/Probe.cpp) 可以检查内部状态，包括 0 至 33 字节的尾后根、跨越堆两侧的无效候选、每个缓存槽清零、零长度对象重复复用、缓存上限和重置。它直接包含一次未分块的 `program.cpp`，单独编译探针即可。示例使用 Linux x64 的 GCC。

```sh
dotnet src/WindAOT/bin/Release/net10.0/WindAOT.dll tests/Buffers/bin/Release/net10.0/Buffers.dll --target x64 -o artifacts/heap-check
g++ -std=c++11 -pedantic-errors -fno-exceptions -fno-rtti -O1 -Iartifacts/heap-check \
    -DWINDAOT_GC_STATS=1 -DWINDAOT_INTERIOR_RANGE=1 -DWINDAOT_SMALL_POOL=1 \
    -DWA_PROBE_WRAP=1 -fno-builtin-calloc -fno-builtin-free -Wl,--wrap=calloc,--wrap=free \
    tests/Heap/Probe.cpp -o artifacts/heap-check/probe
artifacts/heap-check/probe
```

`WA_PROBE_WRAP` 使用 GNU 链接器包装函数，检查超限块和全部缓存块是否真正归还，分别模拟第一次分配失败、连同重试一起失败。它还验证没有形状信息的普通对象跳过 `free(nullptr)`，矩形数组独立释放形状缓冲区。用 `Physics` 的导出库工程替换包含路径并增加 `-DWA_PROBE_PHYSICS=1`，可反复检查托管异常后的 `windaot_reset()`。

Windows 使用 `--unit-size 0` 生成的工程，链接相同的系统库。探针会构造两张有依赖关系的弱表，让值反向引用键，检查仅由强句柄保活、释放句柄、清除弱引用和复用同一大小的地址。它还会在终结器内再次回收，检查对象复活后再失去最后一个根时，原生附件恰好析构一次。

[GCC](https://gcc.gnu.org/onlinedocs/cpp/Common-Predefined-Macros.html)、[MSVC](https://learn.microsoft.com/en-us/cpp/sanitizers/asan-building?view=msvc-170) 定义 `__SANITIZE_ADDRESS__` 或 [Clang](https://clang.llvm.org/docs/AddressSanitizer.html#conditional-compilation-with-has-feature-address-sanitizer) 报告 `__has_feature(address_sanitizer)` 时，缓存强制关闭。ASan 可直接检查每次底层释放，统计中的 `pool_limit_bytes` 应为 0。下列命令还会读取 ASan 的地址状态，核对失去最后一个根的对象是否真的不可访问。单独启用 UBSan 时可以检查复用路径。

```sh
g++ -std=c++11 -pedantic-errors -fno-exceptions -fno-rtti -O1 -Iartifacts/heap-check \
    -DWINDAOT_GC_STATS=1 -DWINDAOT_INTERIOR_RANGE=1 -DWINDAOT_SMALL_POOL=1 \
    -DWA_PROBE_ASAN=1 -fsanitize=address,undefined -fno-sanitize-recover=all -fno-omit-frame-pointer \
    tests/Heap/Probe.cpp -o artifacts/heap-check/probe-asan
ASAN_OPTIONS=detect_leaks=1 artifacts/heap-check/probe-asan
```

## BDWGC 可行性

当前保留内置回收器。以下按 [BDWGC 8.2.8 源码](https://github.com/bdwgc/bdwgc/tree/v8.2.8) 评估接入成本，没有引入该依赖或测量它的性能。建议先在独立实验分支验证单线程 portable，再决定是否扩展到 Windows。

| 范围 | 需要完成的工作 |
| --- | --- |
| 对象布局与分配 | 若将 `heap` 和每个 `next` 都作为可扫描引用，链表会保活整个托管堆。需要替换遍历链和释放策略，处理原生附件持有的托管引用。只有确认整个块不含需追踪的指针时才可考虑 `GC_malloc_atomic`，还要自行保证清零。[分配约定](https://github.com/bdwgc/bdwgc/blob/v8.2.8/README.md#L225-L245) |
| 非对齐引用 | WindAOT 可按字节偏移读取字段，紧凑顺序布局和结构体数组需检查每个引用位置。BDWGC 的类型位图按机器字描述，不能直接表示任意字节偏移。可验证对齐后的描述符或为特殊布局设计标记过程。[类型位图](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc_typed.h#L30-L81)、[自定义标记](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc_mark.h#L122-L147) |
| 内部指针 | 初始化时确认支持内部地址，并检查 `DONT_ADD_BYTE_AT_END` 与尾后地址规则。复测空数组、贴近页边界的大数组、切片和仅由内部指针保活的对象。[内部地址约定](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc.h#L175-L188) |
| 线程与外部根 | 主线程先 `GC_INIT`。Windows 线程可使用封装的创建函数，第三方回调线程要核对显式注册。只在本线程成功注册且最后一次退出时注销。还要覆盖 TLS、原生容器、COM、回调和句柄表中的强根，保留现有堆锁保护的共享状态。[线程注册](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc.h#L1414-L1468)、[额外根](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc_mark.h#L273-L285) |
| 弱引用 | `GC_general_register_disappearing_link` 与 `GC_register_long_link` 相对终结器的清除时机不同。目标槽不能被当作强引用，还需处理地址对齐、读取时同步、目标替换与注销。[弱引用接口](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc.h#L1137-L1205) |
| 依赖句柄 | 现有 `ConditionalWeakTable` 在表和键分别可达时才标记值，并反复追踪到不再新增标记。只清空弱键无法处理值反向引用键或多表依赖链。需要证明接入点能完成这一步及后续传递标记，且遵守分配锁约束。[标记位及锁要求](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc_mark.h#L253-L277) |
| 终结器与资源 | 可评估按需执行终结器，再由持有堆锁的安全位置分派。验证 `SafeHandle` 显式释放、抑制终结、终结器内再次分配、对象复活及原生附件只析构一次。还需明确库重置时的释放契约。[终结器调度](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/gc.h#L190-L218) |
| x86 与大端 | 32 位单独测量地址空间余量、保守误保活和累计计数宽度。Linux PowerPC 两种位宽均有配置分支，仍须分别编译运行并检查字对齐、位图和栈底识别。大端验证限于 portable。[PowerPC 配置](https://github.com/bdwgc/bdwgc/blob/v8.2.8/include/private/gcconfig.h#L1151-L1183) |

替换实验应固定 WindAOT 版本、输入、生成方法、根帧策略、互斥策略和优化参数。记录 BDWGC 版本、构建和链接方式、额外依赖、线程配置及产物大小。按同一状态摘要对齐短命分配、带存活集和内部指针的压力样例、无渲染回放。分开报告总耗时、分配量、内存峰值、回收次数、停顿与锁等待。不同编译器或不同执行模型之间的差距不能单独归因于回收器。
