# 编译器依赖分析

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。宿主编译器复用 [.NET NativeAOT ILC 的依赖图框架](../internal/ILCompiler.DependencyAnalysisFramework/ORIGIN.md)。目标仍是 C++11，应用运行时不需要安装 ILC。排查原生库的选择、链接或部署问题时，可直接看[从托管调用到原生链接](#从托管调用到原生链接)。

## 接入范围

微软的 [ILC 架构说明](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/docs/design/coreclr/botr/ilc-architecture.md) 将依赖分析和最终机器码生成分开。WindAOT 使用同一套节点标记、条件边存储和增量动态依赖遍历算法。

| 部件 | 在 WindAOT 中的处理 |
| --- | --- |
| 依赖图 | 直接编译微软的框架源码。新增入口支持多轮发现依赖，保留前一轮未满足的条件。 |
| IL 扫描 | ILDiet 和转译器共同引用 [WindAOT.IL](../src/WindAOT.IL/ILDecoder.cs)，直接使用微软 [ILC 类型系统的读取器和操作码表](../internal/ILCompiler.TypeSystem/ORIGIN.md)。分支活性、可识别的反射、装箱、数组和调用指令产生依赖。 |
| 类型 | 区分类型身份、反射所需的成员和可以参与分派的实例。名称查询本身不会创建对象。 |
| 虚调用和接口调用 | 已使用的槽位与实际构造的接收者共同决定实现。先按程序集和类型定义匹配，再按封闭类型检查继承、变体及默认接口方法。 |
| 泛型虚方法 | 保留真实的接收者、覆盖方法、方法参数和反射身份。经过布局、签名及泛型上下文检查后才共享代码。 |
| 运行时 | 入口、模块初始化器、原生回调、后端分配和运行库主动调用都可能引入根。类型初始化、异常、GC 和互操作沿用 dn2cpp 的运行时约定。 |

ILDiet 和转译器从同一份 [WindAOT.IL 反射分析程序集](../src/WindAOT.IL/Reflection/) 读取方法摘要、保留描述、动态依赖、特性开关与类型转发信息。[反射类型名](../src/WindAOT.IL/Reflection/ReflectionTypeName.cs) 使用微软 [ILC 类型名解析器](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/Common/TypeSystem/Common/Utilities/CustomAttributeTypeNameParser.cs) 采用的 `System.Reflection.Metadata.TypeName`。类型名解析保留嵌套层级、泛型实参各自的程序集、转义字符和数组秩。两端再分别按输入模块解析，避免在编译器进程加载应用代码。

没有直接移植整个 [ILScanner](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/ILScanner.cs)。它的 [IL 导入器](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/IL/ILImporter.Scanner.cs) 依赖微软的类型系统、方法入口、泛型字典和运行时辅助函数。将这些符号直接交给 C++ 后端会丢失 dn2cpp 对装箱入口、原生签名和运行时布局的约束。

## 分派依赖如何生效

1. [依赖图](../src/Dn2Cpp.Transpiler/Compilation.DispatchGraph.cs) 收到构造、装箱或运行时提供的接收者后，标记其类型身份。
2. 动态依赖遍历本轮新出现的接收者，更新可用的基类和接口定义。多个槽位共用一次遍历。
3. 槽位已被使用且对应类型族出现时，条件边激活。普通类虚方法和不涉及变体的接口按封闭类型查找。泛型类虚方法仍需考虑运行时模板。无论先发现调用还是先发现实例，都要检查匹配的另一方。
4. [具体实现解析](../src/Dn2Cpp.Transpiler/Compilation.Reachability.cs) 负责覆盖关系、显式接口实现、数组适配、歧义和未保留方法的异常行为。接口形状尚未确定时扩大候选范围，以免漏掉合法调用。

对单参数变体接口，值类型实参只匹配同一封闭类型。普通引用类型的协变查找会检查实参的基类链。逆变、嵌套变体和委托仍由解析器在引用类型候选中检查。数组还可能通过协变或 `SZArrayEnumerable<object>` 适配器满足集合接口。类型层次尚未确定时，索引把它留在额外的候选集合中。多个条件指向同一接收者时按构造顺序合并去重。

若请求的协变接口实参本身是数组，先查找数组实参及可提供该形态的数组适配器。解析器再判断数组秩、嵌套协变和带符号整数、无符号整数及枚举的元素兼容性。逆变方向仍要考虑接受 `object` 的实现。[ArrayArguments](../evaluation/ArrayArguments/Program.cs) 同时检查普通方法与泛型虚方法。

[方法扫描节点](../src/Dn2Cpp.Transpiler/Compilation.ScanGraph.cs) 在入口、初始化器或运行时提出需求时进入图。扫描过程中发现的后继通过静态依赖边进入队列。针对封闭方法实参相同的用户泛型方法，扫描器会检查签名、局部变量、控制流、反射摘要和指令操作数。只有能证明依赖集合与外层类型无关的简单方法才会引用已有扫描结果。每个封闭方法仍单独处理声明类型、初始化器和反射身份。包含调用点特有状态、异常处理、外层泛型依赖或无法判定的代码继续逐个扫描。

该流程参考 [EEType 的条件依赖](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/EETypeNode.cs#L335-L565) 和 [GVMDependenciesNode](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/Common/Compiler/DependencyAnalysis/GVMDependenciesNode.cs)。微软的[运行时查找](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/nativeaot/System.Private.TypeLoader/src/Internal/Runtime/TypeLoader/TypeLoaderEnvironment.ConstructedGenericMethodsLookup.cs#L289-L339)可以同时返回代码和字典。WindAOT 通过现有的泛型上下文表和转发函数提供所需信息。虚调用缺少传递上下文的安全途径时保留独立实现。该版本的 [ILC 类型系统](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/Common/Compiler/CompilerTypeSystemContext.cs#L293-L322) 也明确区分引用类型共享与通用规范化。不同值类型的大小、对齐和返回值约定仍需分别处理。

### 可共用的泛型虚方法工厂

大型泛型虚方法族中，一些密封类的重写方法只把第一个参数传给构造器。分片生成时，编译器比较同一方法定义上的实际方法实参、显式参数、返回类型和完整的生成实现。只有未读取接收者、没有额外泛型上下文且满足引用参数调用约定的入口可以合并。已经被直接调用或取址的入口保持原签名。反射方法、声明类型和类型的静态状态各自保留。

[GvmFactories](../evaluation/GvmFactories/Program.cs) 使用 32 种外层类型和 32 种方法实参。取址的一组保留 32 个独立入口，其余 31 组各用一个实现。返回接收者及按外层类型分配的两个对照组都应保留各自的目标。回归脚本从实际导出结果核对每条逻辑方法的成员记录和代码入口。

## 读报告

需要查对单个定义、封闭实例、分派目标或反射记录时，使用 [ILC 逐项差分](ILC-COMPARISON.md) 的 `--closure`。它会另外记录裁剪前后的定义令牌、扫描来源与共享体。完整导出还会写出实际反射表行。

`--check --report <新目录>` 会生成 `s0-dependencies.tsv`，同一组计数也保存在 `summary.json` 的 `dependencies` 中。正常导出可加 `--verbose` 查看生成阶段的计数。

| 字段 | 含义 |
| --- | --- |
| `modelTypes`、`constructedTypes` | 模型中的类型和实际登记的接收者，后者包括装箱和运行时提供的接收者 |
| `scanRoots`、`scanDependencies` | 在扫描栈外提出的扫描需求和在扫描其他方法时发现的后继需求。根包括规划和运行时入口 |
| `importedBodies`、`sharedScans` | 实际执行 IL 分析和复用已有结果的次数。保留策略升级时可能重新分析同一方法 |
| `reachableIlMethods`、`scannedMethods` | 有 IL 的可达方法与扫描过的方法。泛型规划会尝试候选实现，最终可能只保留其中一部分 |
| `activeSlots`、`waitingSlots` | 已有候选接收者的槽位与仍在等待的槽位 |
| `genericVirtualDensePairs` | 已登记泛型虚调用数乘以接收者总数，仅作为全量遍历的比较基准 |
| `genericVirtualCandidates`、`genericVirtualCases` | 进入精确解析器的次数和已匹配的分派项。候选可能被重试或因类型不符而排除 |
| `provisionalLookups` | 因接口形状不完整而扩大查找范围的次数 |

[DispatchReachability](../evaluation/DispatchReachability/Program.cs) 覆盖仅查询类型名、未调用的槽位、延后创建的接收者、变体接口、默认接口实现、结构体装箱和模块初始化器。[CheckWind.ps1](../evaluation/CheckWind.ps1) 分别检查开启和关闭 ILDiet 时应出现与应排除的方法。运行验证参见[回归说明](WIND.md)。

`s0-dispatch.tsv` 按程序集、类型定义和调用种类列出最终的候选数量。`definitionPairs` 表示把同一泛型定义下的所有实参放在一起匹配，`indexedPairs` 表示经过接收者索引后的候选数。两者都按最终集合计算。可用 [DispatchFamilies](../evaluation/DispatchFamilies/Program.cs) 验证显式接口实现、协变、逆变、嵌套接口与数组。

静态分析无法推断任意外部输入指定的类型和方法。遇到此类调用应检查 `reflection-unrecognized.tsv`、显式反射根及应用的实际运行路径。候选数下降本身无法证明运行语义正确。

对于非泛型类型里可检查全部写入点的只读静态反射缓存，分析器从类型初始化器收集可能写入的类型与成员。初始化器可能递归调用读取方，所以首次写入之前的空值也是合法结果。字段地址外泄、写入范围不明或依赖动态输入时，分析器保留未识别的诊断。[ReflectionCaches](../evaluation/ReflectionCaches/Program.cs) 覆盖了这些分支以及字段本身的成员保留注解。

两端共用 [Type 参数传播](../evaluation/ReflectionFlows/README.md) 逻辑。只有可达调用才传递成员要求。已知方法上的 [自定义特性](../evaluation/MethodAttributes/README.md) 还要区分读取描述和创建实例。只有后者需要相应的构造器和命名参数赋值方法。

按指定类型读取程序集特性时，已知的程序集只检查自身。若接收者来自无法静态还原的程序集序列，编译器会在已加载的应用程序集中寻找匹配该筛选类型的特性，保留未知接收者诊断。框架内部的重载转发不会扩大调用方已确定的范围。`IsDefined` 等元数据查询不会单独触发实例化。

[AssemblyAttributes](../evaluation/AssemblyAttributes/Program.cs) 检查跨程序集的特性构造、命名字段、属性和按名称查找的构造器。特性参数上的 `DynamicallyAccessedMembers` 约束可以来自 `Type` 或类型名称字符串。未限定的名称从特性所附着的模块开始解析。运行 [Test-AssemblyAttributeDiet.ps1](../evaluation/Test-AssemblyAttributeDiet.ps1) 时传入 `-Tool <ILDiet.dll> -WindTool <windaot.dll> -Out <新目录>`，可以检查裁剪前后的原始定义及实际进入编译器的构造器。

泛型查询 `GetCustomAttribute<T>()` 和 `GetCustomAttributes<T>()` 可以在没有显式 `typeof(T)` 指令时指定框架特性。编译器按查询对象、筛选类型和构造器的程序集身份选择记录。程序集上的批量读取使用程序集注册表，返回实际筛选类型的数组。[BindingSignatures](../evaluation/BindingSignatures/Program.cs) 在同一程序中检查类库静态初始化、多个同类型特性、方法特性和重载签名。

当 `Activator.CreateInstance` 直接使用单实参的 `MakeGenericType` 结果时，两个前端可沿已知调用方传播 `Type`。实参可取自传入的类型本身、数组元素、已知位置的泛型实参，或者泛型接口一致的第一个实参。已知目标的 `Func<Type,T>` 调用和 `ConcurrentDictionary<Type,T>.GetOrAdd` 工厂回调也能提供参数来源。未解析的委托、存在冲突的接口以及运行时才提供的类型仍可能需要显式根。

[FactoryArguments](../evaluation/FactoryArguments/Program.cs) 从六组具体输入生成封闭工厂，验证类型身份、虚调用和缓存复用。[CheckWind.ps1](../evaluation/CheckWind.ps1) 在启用和关闭 ILDiet 时检查实际选择的无参构造器，并排除无关重载和用户自定义的同名缓存 API。

非密封基类的构造器可以用 `this.GetType()` 查询派生类是否重写了某个方法。如果类型经过直接调用或已识别的缓存回调传给 `Type.GetMethod`，分析器会把名称和绑定标志已知的查询与实际构造的接收者关联起来。只有查询需求时，保留方法描述即可。[ReceiverLookups](../evaluation/ReceiverLookups/Library/Readers.cs) 检查继承、重写、带 `out` 的参数、空查询结果及缓存命中。分析器仍报告无法确定全部输入的调用位置。按运行时输入选择名称或调用查询结果时，还需验证相应的成员和可执行入口。

在 `aggressive` 模式下，普通非泛型类上的部分实例方法查询可跳过没有匹配声明的层级。生成器按起始类型、名称和绑定标志登记查询，保留同名重载和声明类型的元数据。查找时仍由运行库匹配参数类型、处理虚槽和歧义。该登记只适用于相同查询，不能用于枚举整个类型。[裁剪检查](../evaluation/ReceiverLookups/Program.cs) 会验证空结果、其他名称、大小写选项、静态查找及其他接收者。

对于同步方法，常量分支分析会检查所有受保护区间、处理器和筛选器。只有全部异常区域都没有可达指令时，生成器才可以省略整套异常处理结构。若任一区域可达，处理器与跳转仍按原有边界校验。[DeadExceptionRegions](../evaluation/DeadExceptionRegions/Program.cs) 覆盖嵌套处理、筛选器、跨区域退出和迭代器异常清理。

对一维零起点数组的接口调用，编译器按签名、规范化包装类型、构造器和实际调用表达式判断是否能复用转发函数。共享函数从数组的类型记录读取精确的包装类型。对象数组的通用回退、取过地址的槽和热更新基表保留独立入口。见 [ArrayThunks](../evaluation/ArrayThunks/Program.cs) 和 [PointerArrays](../evaluation/PointerArrays/Program.cs)。

### 方法作为参数传递

传入直接调用的 `MethodInfo` 或 `MethodBase` 可以经过多个中间函数再执行。两个前端分别在调用方的原始上下文解析查找表达式，在接收方观察 `Invoke` 或 `CreateDelegate`。只有明确的执行或绑定需求才沿实参回传。循环转发、分支合流、只读取方法名以及封闭泛型的区别可用 [ForwardedMethods](../evaluation/ForwardedMethods/Program.cs) 复核。

无法确认的虚调用目标、动态产生的成员和其他未知输入仍可能需要显式保留。观察到一条已知输入不会消除原来的未知来源诊断。

### 自定义特性的参数描述

读取 `CustomAttributeData.NamedArguments` 时，编译器为已保留的特性记录命名字段、属性和访问器描述。生成代码根据实际声明类型及字段或属性的定义令牌获取 `MemberInfo`，继承成员还保留读取时的特性类型。参数的实际编码类型决定装箱和数组元素的解释。构造参数和命名参数按需分别建立，读取描述不会单独使特性构造函数和属性 setter 可执行。

生成端复用 CoreLib 的 [CustomAttributeNamedArgument](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/Reflection/CustomAttributeNamedArgument.cs) 和 `Array.AsReadOnly<T>`。字段先于属性，派生类型先于其基类，遵循 [CoreLib 读取特性记录的顺序](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/System.Private.CoreLib/src/System/Reflection/RuntimeCustomAttributeData.cs#L246-L267)。覆盖范围限于编译器能够保留并解码的特性。缺少已请求的成员描述时会报告异常。

[NamedAttributes](../evaluation/NamedAttributes/Program.cs) 和 [NamedOnly](../evaluation/NamedOnly/Program.cs) 校验继承、泛型、只读数组、托管重写和反射调用。[AttributeEnums](../evaluation/AttributeEnums/Program.cs) 检查从参数类型枚举字段，[AttributeReadRace](../evaluation/AttributeReadRace/Program.cs) 检查两个参数列表的并发初始化及 GC 后的读取。

从元数据布局 v13 起，[特性记录](../runtime/core/dn2cpp_core.h)保留六列，末列的 `arguments(bool named)` 回调按需读取构造参数或命名参数。

## 生成数据与二进制

同一个编译单元内，反射签名可以复用已生成的只读结构。池键包括查询用途、种类、类型句柄、值、名称和有序的子节点。单子节点直接引用已有结构，多个子节点保留原顺序。未解析的类型和声明上下文中的占位符仍单独存放。运行 [BindingSignatures](../evaluation/BindingSignatures/Program.cs) 时，回归脚本检查静态引用是否在同一文件内先定义后使用。

生成方法体时，连续的简单临时变量按类型合并声明。每组最多检查 32 项，遇到构造析构、复杂指针或数组声明时分组结束。赋值仍在原来的 IL 操作位置。多级指针、限定符和分组边界可用 [TemporaryDeclarations](../evaluation/TemporaryDeclarations/Program.cs) 独立检查。

压缩反射记录保留类和构造器的逻辑区间，同一编译单元的记录可以指向同一份指针表。被裁掉的虚方法仍能通过虚表找到对应的声明类型、槽位、方法名和保留提示。相同的诊断记录可以共用一段索引。索引由目标 C++ 编译器按本机整数布局生成。

在分片导出时，同一编译单元内的方法表和构造表分别连续存放。每张逻辑表仍有独立的起始偏移，内容相同的两行也保留各自的地址。一个块达到 64 KiB 后，下一张表从新块开始，单张表不会被切断。运行库只为登记过的成员区间缓存反射调用计划。辅助方法、热更新基表和本机格式的记录仍用原来的路径。

静态映像的紧凑记录使用字段掩码来表示哪些列有值。相同掩码只存一份，记录中写入 ULEB128 编码的索引。读取时先核对索引范围，再按行的字段定义解码。运行时追加的局部记录仍带独立的掩码和指针表，不依赖映像的索引。可以用 [CheckMetadata.ps1](../evaluation/CheckMetadata.ps1) 在 `GenericOwners` 的导出结果中核对掩码、块边界、构造器归属和版本标记。

方法声明查找和继承关系检查会经过变长记录。顺序枚举时使用游标前进，保留当前行的局部视图。这样不必为每次下标访问重新遍历前面的记录，也不会把临时解码地址用作方法句柄。[ReflectionBaseMethods](../evaluation/ReflectionBaseMethods/Program.cs) 覆盖隐藏成员、泛型基类、泛型虚方法及继承特性。

同一编译单元内，只有全部槽位的函数和整段诊断记录都一致时才共用虚表。每个地址只登记一条诊断区间。类型身份、静态字段和方法入口保持独立。热更新基表仍按类型保留。[VirtualTables](../evaluation/VirtualTables/Program.cs) 既检查可共享的继承槽位，也检查函数相同但被裁掉的覆盖方法来自不同类型的情况。

`ToString`、`GetHashCode` 和 `Equals` 的实际函数入口放在只读表中。三项全空时省去这张表。非空时只在当前编译单元内按完整入口组合复用，避免跨文件引用私有的拆箱函数。终结器、类型对象和泛型上下文仍属于各自的类型。入口检查定义在头文件内，便于编译器内联。装箱基本类型的格式化等较大的回退逻辑保留在运行库中。

[ObjectOverrides](../evaluation/ObjectOverrides/Program.cs) 测试继承、部分覆盖、空接收者、结构体装箱、委托和反射调用。给样例程序传入 `--stress` 可重复执行 33,554,432 轮调用并核对校验值。

反射使用的泛型虚方法表按方法标记排序。每个表项保留声明类型、方法标记、精确泛型实参和接收类型对应的目标方法。分派函数和被裁剪目标单独记录。这里使用可静态初始化的 C++11 聚合，委托独有的接口槽和绑定信息仍留在委托表中。

当前[生成器](../src/Dn2Cpp.Transpiler/CppEmitter.MetadataEncoding.cs)引用布局符号 `dn2cpp_metadata_row_layout_v18`，由[原生运行库](../runtime/core/dn2cpp_metadata.cpp)提供。链接器报告缺少 `dn2cpp_metadata_row_layout_v…` 时，请检查导出源码、头文件和静态库是否配套。升级布局后要重新转译 IL，在新的构建目录里编译，并同步重建 `DN2CPP_RUNTIME_EXPORT` 指向的运行库和导出文件。

普通接口表仍通过接口类型和槽数组完成分派。反射查询和委托需要的实现身份单独存储，按声明类型、方法标记、名称和保留提示建立索引。只有整段记录连同空槽都相同才复用。数组等需要直接方法句柄的路径保留原记录。可用 [InterfaceColdProbe](../evaluation/InterfaceColdProbe/Program.cs) 检查显式实现、默认接口方法、装箱、变体和委托的 `Method`。更新编译器时应同步更新导出工程中的运行库。复用外部运行库的测试也要重新构建匹配版本。

委托比较时需要知道接口槽对应的类槽。转换器按接收者保留原有接口顺序，共享相同的槽数组和映射区间。运行库按实际类型指针查找，未注册名称的类型也可以参与。[独立槽映射回归](../evaluation/InterfaceImplementationSlots/main.cpp) 检查空表、重复接收者、未映射的槽和 `System.Object` 特例。用 C++11 编译器编译该文件，包含目录指定为 `runtime/core` 即可单独运行。

在 Windows 上，可以运行 `python evaluation/measure-pe.py app.exe --map program.map` 查看各节文件大小、虚拟大小和重定位数量。没有配套的 MSVC 映射文件时可省略 `--map`。工具按同一子节的下一个不同地址估计数据跨度，跨度可能包括对齐填充。同址符号只计一次。比较编译耗时时还要检查生成文件与编译日志，链接器可能已经合并了源码中的重复函数。

有配套映射文件时可加 `--code` 细分 `.text`。工具按目标文件和函数符号估算方法、数组包装、反射访问、动态初始化和运行库的占用。同址的不同类别单列在 `mixedAliases`。结果仅保留分类汇总。用 `python evaluation/test_measure_pe_code.py` 检查同址符号、子节边界和错误地址的处理。

## 从托管调用到原生链接

[工具包](../src/WindAOT/WindAOT.csproj)将运行库源码、CMake 模块和 `third_party/` 收入 `windaot-runtime.zip`。开发版也可从 `windaot-runtime/` 目录读取。[导出器](../src/WindAOT/ProjectFiles.cs)保留第三方源码和许可，普通工程把许可另放在 `runfiles/licenses/`。要确定某个应用实际使用的库，请结合以下文件查看。

| 导出文件 | 如何解读 |
| --- | --- |
| `windaot.json` | 核对目标 ABI、运行时包、全球化、密码与 HTTP 传输选择。改变托管实现时需要重新导出。 |
| `generated/generated-unused-libraries.txt` | 列出可省略的原生库。空文件表示没有可省略项。缺少文件时，CMake 保留各库的默认选择。 |
| `generated/linux-pal-imports.txt` | Linux 工程用它核对需要的系统、全球化及密码接口。[PAL 选择规则](../runtime/cmake/dn2cpp_linux_pal.cmake)结合目标包和符号检查决定静态库依赖。 |

[转译器](../src/Dn2Cpp.Transpiler/Compilation.cs)检查托管适配后仍需直接调用的入口。`CompressionNative_*` 对应 zlib，`Brotli*` 对应 Brotli，`ZSTD_*` 和 `ZDICT_*` 对应 Zstandard。遇到无法分类的压缩入口时保留三者。外部原生宿主、额外链接输入或内联 C++ 都可能带来 IL 图之外的依赖，[生成工程](../src/WindAOT/templates/CMakeLists.txt)在这些情况下跳过自动裁剪。另加原生代码时，可用 `-DDN2CPP_USE_ZLIB=ON` 等[构建选项](OPTIONS.md#原生构建与部署)显式保留依赖。

便携 HTTP 传输使用 curl 和 nghttp2。仅当 curl 支持 HTTPS 时才嵌入 CA 证书包。即使关闭 curl，便携密码实现或托管 TLS 适配器仍可能需要 Mbed TLS。各项选择和验证范围见[托管证书链与 TLS](MANAGED-TLS.md)。[Highway](../third_party/highway/README.dn2cpp.md) 只提供头文件，由 `DN2CPP_USE_HIGHWAY` 控制。

Linux 上，默认策略可按需链接 `libSystem.Security.Cryptography.Native.OpenSsl.a`，目标系统仍需提供兼容的 OpenSSL。显式选择 `--crypto-backend openssl` 时，还需在可执行文件旁部署与导出记录匹配的 `libSystem.Security.Cryptography.Native.OpenSsl.so`。使用系统 ICU 时，[排序接口](../runtime/core/intrinsics/dn2cpp_icu_locale.cpp)按已加载的 `libicuuc.so.N` 查找同一主版本的 `libicui18n.so.N`，即使 C 符号没有版本后缀也要保持两库配套。

### GC 与预编译运行库

导出的应用必须启用 GC。两套 Boehm GC 源码都随工具分发。[构建规则](../runtime/cmake/dn2cpp_gc.cmake)默认选择 Unity 分支，开发对照可用 `-DDN2CPP_GC_BACKEND=upstream`。watchOS 和 Windows 8.x 应用包依赖 Unity 分支的线程暂停实现。[原生探针](../evaluation/UnityGCArchitecture/README.md)在 MSVC x86 和 x64 上分别验证了两套收集器的原子操作字长和增量回收。其他目标的实测范围见[平台矩阵](PLATFORMS.md)。

在支持 `DN2CPP_RUNTIME_EXPORT` 的目标上，导入库必须与应用的 GC 选择一致。curl、zlib、Brotli 和 Zstandard 的 `AUTO` 继承导入库的实际构建结果。显式 `ON` 或 `OFF` 与导入库冲突时，CMake 会报错。[配置回归](../evaluation/check_runtime_export.py)覆盖新旧导出及缓存复用。最终链接和部署还需在目标环境核对，尤其要实际执行通过 `NativeLibrary`、延迟 P/Invoke 或 ICU 探测加载共享库的路径。
