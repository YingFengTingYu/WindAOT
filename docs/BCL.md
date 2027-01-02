# 基础类库与运行库的分工

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，面向较早的平台。转换器从[目标运行时包](WIND.md#选择目标-bcl)读取包括 `System.Private.CoreLib`、集合、LINQ 和 `System.Text.Json` 在内的可达 IL。当前源码默认使用[锁定的 .NET 11.0.1 实现](../src/WindAOT/Targets/net11.0.lock.json)。目标工程使用 C++11 运行库。

同一个 Windows RID 可以对应桌面、UWP、Store 或 Phone 应用分区。[Windows 打包应用能力矩阵](WINDOWS-APP-BCL.md)分别列出框架实现、PAL 分派、SDK 限制、后端选择及可以复核的运行证据。

## 选择实现

先确认方法来自哪个程序集、声明类型和签名，再追踪原始 IL 需要的运行库服务。能通过既有类型系统和原生调用执行的方法，优先保留原 IL。分配和 GC、线程切换、类型句柄、互操作以及查询进程状态等操作需要由运行库配合。使用特殊实现时，检查直接调用、虚调用、反射和委托能否得到一致的结果。

### 内存清零和元数据更新

保留微软 [UnmanagedMemoryStream](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/IO/UnmanagedMemoryStream.cs) 的长度、位置及边界检查。[SpanHelpers](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/SpanHelpers.ByteMemOps.cs#L417-L453) 清零较大的内存区域时，缺省使用 C++11 的 `std::memset` 实现该私有导入。[StreamGaps](../evaluation/StreamGaps/Program.cs) 检查不同对齐和空隙长度的扩展、写单字节和写多字节，逐个核对实际内容及前后哨兵。

原生镜像无法应用 CoreCLR 的元数据更新。转换器保留 [MetadataUpdater.IsSupported](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/System.Private.CoreLib/src/System/Reflection/Metadata/MetadataUpdater.cs) 的初始化和读取逻辑，平台能力查询返回 false。[MetadataUpdates](../evaluation/MetadataUpdates/Program.cs) 同时调用直接入口、委托和反射。

两项导入都要匹配框架身份、原始签名、可见性、入口和调用约定。应用显式提供的绑定优先。可使用 [CoreClrImports](../evaluation/CoreClrImports/Program.cs) 对照实际 CoreLib 文件和不匹配的声明。

当前镜像不支持热重载，因此默认跳过 `JsonSerializerOptions.TrackOptionsInstance`。微软的[元数据更新处理器](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Text.Json/src/System/Text/Json/Serialization/JsonSerializerOptionsUpdateHandler.cs) 会在更新时遍历弱键表并清除反射缓存。省略登记会改变私有反射可观察到的表内容。在一个只测选项构造和复制的 Windows x64 用例里，恢复登记后每个实例多分配约 110 字节。这个测量不代表 JSON 序列化吞吐量。

### 数组枚举

一维零起点数组可以通过不同的 `IEnumerable<T>` 接口枚举。对能识别的数组分配和接口请求，编译器复用微软的 [SZArrayHelper.GetEnumerator<T>](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/System.Private.CoreLib/src/System/Array.CoreCLR.cs#L353-L370)。例如通过 `IEnumerable<object>` 读取 `string[]` 时，游标的泛型实参是 `object`。共享调用通过泛型字典取得对应的工厂，空数组使用该封闭类型的缓存。类型查询本身不要求生成枚举器。

普通 `Array.GetEnumerator()` 和非泛型 `IEnumerable` 复用 [CoreLib 的 ArrayEnumerator](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Array.Enumerators.cs#L11-L63)。多维和非零下界数组按展平后的偏移取值。接入点会核对框架方法签名和工厂 IL，无法识别的框架实现仍使用原有适配器。非泛型 `IList.Clear` 会将数组元素重置为默认值，泛型 `ICollection<T>.Clear` 仍会抛出异常。非泛型索引赋值与查找分别委托给 `Array.SetValue` 和 `Array.IndexOf(Array, object)`。

[ArrayCursors](../evaluation/ArrayCursors/Program.cs)、[ArrayEnumerationStates](../evaluation/ArrayEnumerationStates/Program.cs) 和 [ArrayListSemantics](../evaluation/ArrayListSemantics/Program.cs) 检查起止状态、克隆、列表写入与相等性。[ArrayEnumeratorIdentity](../evaluation/ArrayEnumeratorIdentity/Program.cs) 和 [ArrayCallbackIdentity](../evaluation/ArrayCallbackIdentity/Program.cs) 检查共享泛型、受约束调用、委托和反射入口。

[SignedEnumeration](../evaluation/SignedEnumeration/Program.cs) 覆盖数组特有的同宽整数规则。例如 `int[]` 可以通过 `IEnumerable<uint>` 读取。运行库只对相容的一维零起点数组查找请求类型对应的接口表，保留原数组的类型和存储。普通泛型集合不获得这种转换，`bool`、`char` 和浮点类型也不按整数宽度参与匹配。

[ReflectedSZ](../evaluation/ReflectedSZ/Program.cs) 检查实际泛型实参、委托、数组秩和错误接收者。[ReflectedVariants](../evaluation/ReflectedVariants/Program.cs) 还验证继承接口、嵌套协变和逆变。[ReflectedFactories](../evaluation/ReflectedFactories/Program.cs) 覆盖从常量类型和单个长度创建的数组。外部配置提供的类型、无法静态判定的间接调用和未识别的分配路径仍需单独验证。

### 数组的隐式装箱

`Array.GetValue` 和向兼容引用数组执行的 `Array.Copy`、`CopyTo` 可以装箱元素，即使方法中没有 `box` 指令。编译器要为这些值保留对象和接口分派入口。遇到泛型共享体时，已知的元素类型定义只匹配同一声明的实际构造类型。无法确定数组来源和动态工厂参数时，候选集合可能扩大。

[ArrayReadBoxes](../evaluation/ArrayReadBoxes/Program.cs) 检查默认值、结构体重写、多维数组、非零下界和异步方法。精确来源子集还检查同元素类型复制、仅写入以及拒绝装箱的 `ConstrainedCopy`，防止这些路径单独引入无关的接口实现。

### 线程身份

对带有托管 getter 的 CoreLib，转译器保留微软的 [Thread.IsThreadPoolThread](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/System.Private.CoreLib/src/System/Threading/Thread.CoreCLR.cs)，包括已停止线程的异常分支。运行库提供线程状态及线程池身份。这两项由目标线程维护。将普通线程设为后台线程不会改变它的线程池身份。

[ThreadPoolIdentity](../evaluation/TaskContracts/ThreadPoolIdentity.cs) 检查普通线程、线程池和跨线程读取。[ThreadCallbacks](../evaluation/ThreadCallbacks/Program.cs) 使用同一份原生库从主线程、工作线程及外部 C++ 线程回调。只有运行库能观察到线程退出时，才能更新保留下来的线程对象。宿主自行注册的原生线程和禁用 GC 的配置需要单独检查。

### 委托取消

`Task.Run(Action)`、`Task.Factory.StartNew`、`ContinueWith` 和显式启动的任务遵循 [Task 的取消判定](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task.cs#L2344-L2363)。委托抛出的 `OperationCanceledException` 必须携带该任务已请求取消的令牌。仅请求取消后正常返回仍算成功。

`Task.Run(Func<Task>)` 与泛型重载还要区分外层委托和返回的任务。外层直接抛出取消异常时，[代理任务会进入取消状态](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task.cs#L7092-L7097)。返回的任务如果已失败，则保留失败状态。[DelegateCancellation](../evaluation/TaskContracts/DelegateCancellation.cs) 同时检查异常对象、令牌和显式 `Unwrap()`。

### 取消回调和同步上下文

`CancellationToken.Register` 的两个布尔重载会保留运行时传入的 `useSynchronizationContext`。设为 true 且注册时存在托管同步上下文时，取消方经过捕获的 [SynchronizationContext.Send](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/CancellationTokenSource.cs#L730-L751) 调用回调。令牌在发布注册前已经取消时，注册线程直接执行回调。若上下文拒绝发送，回调不会被补执行。

[CancellationSend](../evaluation/CancellationSend/Program.cs) 覆盖状态参数、已取消、注销和异常身份。[CancellationSendRace](../evaluation/CancellationSendRace/Program.cs) 覆盖跨线程转送、释放与注销竞争、回调内部释放及 GC。这里沿用运行库自己的注册对象，未完整实现框架内部回调节点的反射身份、通用 `ExecutionContext`、`AsyncLocal<T>` 或所有异步注销情形。

`3bc25ad3` 及此前的导出会丢弃这个布尔参数。使用上述重载的项目应更新工具、重新转译和编译。只替换运行库无法恢复旧代码已丢失的参数。

### 应用目录

微软的 [AppContext.BaseDirectory](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/libraries/System.Private.CoreLib/src/System/AppContext.cs#L26-L73) 会先查询 `APP_CONTEXT_BASE_DIRECTORY`，并缓存缺省目录。转换器保留这个 getter 和数据字典。只有 [GetBaseDirectoryCore](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/libraries/System.Private.CoreLib/src/System/AppContext.AnyOS.cs#L18-L33) 需要读取目标进程映像的位置。没有这个私有方法的旧框架仍使用原有目录回退。

[AppContextStore](../evaluation/AppContextStore/Program.cs) 验证目录覆盖、空字符串、非字符串回退、清空、重复引用、反射和 GC。启动目录按各自的入口文件位置判断。

### 异步调度

[`ManualResetValueTaskSourceCore<T>`](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Sources/ManualResetValueTaskSourceCore.cs#L150-L166) 可以单独捕获同步上下文或任务调度器。转换器保留微软的 [ScheduleCapturedContext](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Sources/ManualResetValueTaskSourceCore.cs#L294-L330)，由它向目标上下文投递回调。

对于由 `IValueTaskSource` 或 `IValueTaskSource<T>` 支撑的等待，运行库按照微软的 [ValueTaskAwaiter](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Runtime/CompilerServices/ValueTaskAwaiter.cs) 和 [ConfiguredValueTaskAwaitable](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Runtime/CompilerServices/ConfiguredValueTaskAwaitable.cs) 直接把调度标志和回调交给源。回调允许在注册返回前运行。调用方通过 `GetResult` 取值，源可以随即回收或重置。显式转换为 `AsTask()` 时才由任务桥接收结果。

| 注册路径 | 默认或 `ConfigureAwait(true)` | `ConfigureAwait(false)` |
| --- | --- | --- |
| 手动调用 `OnCompleted` | 调度上下文及执行上下文 | 执行上下文 |
| 手动调用 `UnsafeOnCompleted` | 调度上下文 | 无 |
| 编译器生成的常规 `await` 挂起 | 调度上下文 | 无 |

[ValueTaskContexts](../evaluation/ValueTaskContexts/Program.cs)、[源注册用例](../evaluation/ValueTaskContexts/SourceAwaitTests.cs) 和 [SchedulerContexts](../evaluation/SchedulerContexts/Program.cs) 覆盖先注册、先完成、自定义调度器、异常、回调次数与取值次数。表中记录的是传递给源的请求。依赖 `AsyncLocal<T>`、`ExecutionContext.Capture` 或流动抑制的应用仍须单独验证。

在支持线程池且允许回调离开宿主线程的目标上，普通线程注册的 `Task` 等待可以由线程池接手。这也适用于由任务支撑的 `ValueTask`。只有没有绑定同步上下文或调度器的等待才走这条路径。等待方仍能在同步阻塞时自行取出回调，避免线程池满载时互相等待。[TaskAwaitProgress](../evaluation/TaskContracts/TaskAwaitProgress.cs) 仅轮询完成状态，确认回调不依赖调用方执行 `Wait`。

运行库会检查等待者捕获的上下文、调度器和宿主线程约束。允许就地运行时，完成任务的线程可以直接恢复等待者。指定 `RunContinuationsAsynchronously` 的任务通过队列恢复已登记的等待者。默认时钟上的 `Task.Delay` 和 `WaitAsync` 允许计时器独立到期。自定义消息循环仍须处理发给它的回调。[AwaitInlining](../evaluation/AwaitInlining/Program.cs) 和 [DelayDispatch](../evaluation/DelayDispatch/Program.cs) 分别检查这些行为。

线程池工作线程同步等待未完成的 `Task` 时，运行库参考 [Task 的阻塞通知](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/Tasks/Task.cs#L2962-L2998) 和 [PortableThreadPool 的补偿机制](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Threading/PortableThreadPool.Blocking.cs#L17-L75) 登记等待。全局队列有工作且没有可用线程时，运行库按等待数临时增加工作线程。等待结束后，多出的线程保留到线程池关闭，仍可处理本地回调。工作项出队并执行完毕后，运行库会清空队列节点持有的引用，避免保守式 GC 从空闲线程的旧栈内容继续追踪已经完成的任务。

工作线程也可能在原生调用或 `WaitOne` 中阻塞。运行库参考 [PortableThreadPool 的饥饿检测](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/PortableThreadPool.GateThread.cs#L133-L185)，在工作线程繁忙且全局队列仍有任务时按需启动监测线程。若一个 500 毫秒的观察周期内没有工作项出队，就允许备用线程取走一个工作项。优先复用已停放的线程。队列清空后监测线程休眠。这个策略不模拟微软线程池按 CPU 负载调整间隔的算法。

两种补偿共用上限。设初始工作线程数为 N。针对 `Task` 等待，WindAOT 最多立即增加 N 个线程，随后逐步增加，32 位目标最多再增加 16 个，64 位目标最多再增加 64 个。超过上限且解锁任务也排在同一线程池时，仍可能无法推进。[BlockingPool](../evaluation/BlockingPool/Program.cs) 覆盖混合等待、限时等待、嵌套任务和连续两轮仅等待事件的工作线程。

注册等待沿用 CoreLib 的 [PortableThreadPool.WaitThread](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/PortableThreadPool.WaitThread.cs) 和 [RegisteredWaitHandle](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/RegisteredWaitHandle.Portable.cs)。CoreLib 负责按组管理句柄、计算超时、捕获执行上下文和协调注销。WindAOT 为等待线程提供 `SafeWaitHandle` 的多对象等待，并把完成回调放入全局队列的高优先级部分。Windows x64 的 [RegisteredWaits](../evaluation/RegisteredWaits/Program.cs) 覆盖安全和非安全注册、重复通知、超时、信号量和注销。

共享库宿主卸载前需注销仍有效的等待，再调用 `dn2cpp_runtime_quiesce`。关闭时会提前结束只等待内部通知事件的空闲等待线程，仍有用户注册的等待不会被缩短。宿主应检查返回值，负值表示尚不能安全卸载。

### Windows 文件句柄

应用可以通过 `SafeFileHandle` 传入带 `FILE_FLAG_OVERLAPPED` 的本机句柄。微软的 [RandomAccess](https://github.com/dotnet/dotnet/blob/d203efbcc95e6e682202de9bfe890a1bfd20a3f9/src/runtime/src/libraries/System.Private.CoreLib/src/System/IO/RandomAccess.Windows.cs#L42-L103) 对这种句柄使用单独的等待事件。即使调用的是同步读写，也要保留原始的等待逻辑和完成通知。

`071962e7` 及此前使用旧回退的构建可能在没有写入时返回成功，或让异步调用一直等待。使用这些版本的项目应更新工具并重新生成、编译。当前实现恢复了同步读写、重叠结构创建、取消注册和完成通知的框架 IL。[WindowsOverlappedFiles](../evaluation/WindowsOverlappedFiles/Program.cs) 检查同步和重叠句柄上的实际内容、单段异步读写、预取消、文件尾和绑定完成端口后的同步读取。

托管路径的文件打开仍可能采用同步策略，`IsAsync` 可能与 .NET 不同。大文件复制、多段读写和进行中的取消需要另行验证。

## 读报告

运行 `--check --report <新目录>`。在 `s0-bodies.tsv` 中查看实际生成的 IL 方法体，在 `s0-boundaries.tsv` 中核对调用方和替代行为。`bounded-default` 表示该位置可能返回默认值。编译成功、运行退出码为零都不能证明副作用已经发生。涉及 I/O 时还应检查实际文件内容，涉及异步操作时还应检查回调次数与完成状态。

对比同一份 IL 开关 `--no-ildiet` 前后的结果，避免把预裁剪造成的差异误判成运行库问题。应用动态选择的成员还要核对 `reflection-unrecognized.tsv` 和实际输入。运行脚本与工具链见[开发回归](WIND.md#开发时的回归)。
