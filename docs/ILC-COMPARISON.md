# 与 NativeAOT ILC 逐项比较

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。这里使用微软 ILC 做分析对照。目标程序继续使用 WindAOT 的 C++11 后端和运行库。

## 先选择要回答的问题

| 问题 | 证据 |
| --- | --- |
| 哪些 IL 方法被保留，谁引入了它们 | `methods.tsv` 的最终标志、`admissions.tsv`、`requests.tsv`、扫描图 |
| 多个泛型实例是否使用了同一份分析或代码 | `reuse.tsv`、`sharedImpl`、`entry`、`bodies.tsv`、ILC 的规范体与具体实例节点 |
| 一个共享候选为何回退、影响了多少个封闭实例 | `sharing.tsv` 中的 `users`、`reason` 和 `dependency` |
| 哪些类型可作为分派接收者 | `allocations.tsv`、`dispatch.tsv`、`sites.tsv`、ILC 的构造类型与虚槽位 |
| 元数据里是否有这个成员，能否调用 | 完整导出的 `members.tsv`、ILC 元数据日志、反射映射及独立调用用例 |
| 最终分配了多少原生代码 | MSTAT、链接映射、目标文件和实际发布的 PE |

同一个方法定义可以有许多封闭实例。引用类型实参还可能共用一个规范体。ILC 会在扫描以后继续优化，最终图里缺少独立方法体的原因可能是内联。不能根据最终符号差集直接删除依赖。

## 生成 WindAOT 数据

用可信的输入和新输出目录。较大的应用会生成数百 MiB 乃至数 GiB 的诊断数据，其中含程序集名、成员名和调用关系。保存在本机，避免随部署包分发。

```powershell
dotnet $tool $app --check --report $report --closure
dotnet $tool $app -o $project --closure
```

检查结果写入 `$report/closure`。完整结果位于 `$project/generated/closure`。两个阶段的类型集合、编译方法体和内部编号可能不同。编号只在各自的目录内有效。未使用 `--closure` 时不生成这些表。

- `modules.tsv` 给出实际加载的映像，包括 MVID 和 SHA-256。`definitions.tsv` 只通过元数据读取器解码声明，包含未执行的方法。签名标记指出未解析类型、修饰符等需要复核的情况。
- 启用 ILDiet 时，`tokens.tsv` 依据实际写出并重读的结果关联输入和输出 MVID、令牌与保留状态。类型、方法、字段、属性、事件分别记录。存根仍可有 RVA。排查时要同时看 `action`。可用 `--no-ildiet` 复核。
- `methods.tsv` 覆盖扫描候选、分派槽位和共享目标。只有 `reachable=1` 且 `hasIL=1` 的行计入逻辑可达 IL。`body` 标识这一轮成功编译的体。`entry` 为调用入口，`sharedImpl` 指向共享实现。转发函数仍可有自己的入口。ID 0 表示未提供对象，模块编号从 0 开始。
- `sharing.tsv` 按泛型共享候选统计。`users` 是参与选择的封闭方法数，`bound` 是采用该实现的数量，`hidden` 是其中需传入隐藏字典参数的数量。该表的 `id` 和 `dependency` 只在本表内关联。`reason=cascade` 时，沿 `dependency` 查找最先阻止共享的调用边，直到编号为 0。可能有多条原因链，修复第一条后仍需复测。
- `inactive-slots.tsv` 在确有未使用的类字典槽时生成。每行按封闭类型、槽种类和令牌记录已核查的方法数，涵盖读取该槽的方法和沿同一接收者传递调用的方法。`inactive-rejections.tsv` 记录无法证明某个槽不被使用的首个原因和相关方法。两张表均采用这一轮编译的令牌，不能跨裁剪配置直接按令牌合并。
- 启用反射裁剪的完整导出会写出 `reflection-roots.tsv`，用 `type` 和 `types.tsv` 的 `id` 关联。`root` 标出普通成员根，`selectedOwner` 标出被委托选中的方法的声明类型。一个类型可以同时属于两组。报告在不加入选中方法的条件下另算一次基类和接口闭包，分别记录仅因此保留成员或构造函数的类型。委托类型本身会在计算构造函数集合之后加入成员集。
- `measure-generated.py` 的 `reflection.rowsUnderSelectedOnlyOwners` 统计这些类型下实际生成的成员行。单独保留的字段、方法及运行时依赖可能仍需这些行。减少它们前还要验证经过 `Target.GetType()` 和 `Method.DeclaringType` 的查询以及其他动态反射路径。
- 对带 `--closure` 的导出工程运行 `python evaluation/measure-generated.py <工程目录>`，可在 `sharing.largestBlockers` 里看到按受影响实例数排序的原因。每个未共享用户只计一次。该数量不能直接换算成文件字节数或生成的函数数。单独检查转发入口及最终可执行文件时应使用完整导出结果。
- 有 `type-layout.tsv` 时，可追加 `--verify-type-tables`。工具逐行核对原符号是否唯一、行号是否连续、头文件和定义的数组长度是否一致，以及嵌入的类型对象是否指回本行。仅核对 C++ 的数组长度会漏掉末尾被自动补零的记录。此检查只覆盖生成阶段，链接后的地址和实际反射行为仍需另行验证。
- `context-layout.tsv` 记录进入连续存储的类字典。按 `symbol` 找到原字典后，通过 `table` 和 `start` 定位首槽，`count` 为槽数。`start` 以槽为单位，从 0 开始。比较两个版本时应先把表地址还原为原字典符号，再按顺序比较每个槽。表符号的减少不代表删除了对应的泛型实例。
- `admissions.tsv` 记录每次成功进入可达集合时的当前扫描方法、请求来源、编译器源代码行和阶段。来源行号属于所测版本。扫描栈外的请求有规划、反射、后端等多种来源。重复入图和扫描复用都不会产生新的方法身份。
- `slot-roots.tsv` 记录泛型虚槽位首次登记时的状态。`dispatch.tsv` 给出成功解析的静态目标和一个保留见证，`sites.tsv` 按槽位保存调用位置。接收者和槽位可以先后由不同调用方引入。普通接口变体和数组适配等存在多个候选的回退路径尚未逐条归因。静态目标不代表实测调用次数。
- `types.tsv` 把模型、构造候选和可用类型句柄分开。运行库自有的类型句柄也可以用。`members.tsv` 按实际成员记录输出，保留重用同一令牌的多条物理行。开放定义使用 `owner=0` 和 `ownerToken`。方法的 `direct` 和 `invoke` 分别表示目标和调用器列非空。接口上下文与诊断桩另有标志，不能据此保证某个调用成功。

## 校准官方编译器

用 Windows x64、PowerShell 7.2 以上、.NET SDK 11.0.101、11.0.1 运行时和 Python 3.11 以上。先按 [构建和回归说明](WIND.md) 用 `CompareNative.ps1` 生成公开基线，下面的 `$baseline` 指向该结果。保留其中的 `source`、`captured` 和 `comparison.json`。所用的 SDK 响应文件必须可信。

另备未修改的 [dotnet/runtime v11.0.1](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff) 检出和本机 NuGet 缓存里的 `runtime.win-x64.Microsoft.DotNet.ILCompiler` 11.0.1、`System.CommandLine` 2.0.12。脚本在独立目录用原项目编译主机分析器，复用官方 JIT 库，不会编译目标运行时。

```powershell
./evaluation/IlcObserver/Build-Observer.ps1 -RuntimeSource $runtime -Out $observer
./evaluation/CompareClosure.ps1 -Tool $tool -Observer $observer -Baseline $baseline -Out $run -ClosureCases -Full
python -B evaluation/compare_closure.py "$run/project/generated/closure" "$run/observer" "$run/sets"
python -B evaluation/test_compare_closure.py --fixture "$run/sets"
python -B evaluation/compare_closure.py "$run/report/closure" "$run/observer" "$run/check-sets"
```

省略 `-ClosureCases` 时直接重放基线应用。指定该开关时会构建独立的 [ClosureCases](../evaluation/ClosureCases/README.md)，替换同一份响应中的应用输入。两次 ILC 和两次 WindAOT 都读取同一份 DLL。用另一个目录加 `-NoDiet` 做对照。该脚本只认上述样例的响应格式。

观察器在 [ILC 写完依赖图](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Compilation.cs#L644-L650) 后按同一顺序再访问节点，使用原始 ECMA 定义令牌和具体有序实参。两个 GVM 节点需要读取固定版本的私有方法描述符。映射表按这个版本的 ILC 写入条件导出。升级时须复核这些接入点。脚本要求 SDK 与观察器的扫描图、最终图、元数据日志、MSTAT、目标文件五项分别逐字节相同。节点按图内 ID 及标签摘要校验。重名节点必须独立保留。

其他应用可以在独立目录对同一份受信任的 ILC 输入分别运行 SDK 和观察器，保留 `ilc.rsp`。使用 `--scandgmllog`、`--dgmllog`、`--metadatalog`、`--mstat` 指定 `scan.dgml`、`final.dgml`、`metadata.log`、`app.mstat`，再按相同规则核对。默认的首次原因图适合较大输入。详细图需同时启用 `--scanfulllog` 和 `--fulllog`。对齐入口、应用引用、目标平台、保留描述和功能开关，分别记录编译期 `--feature` 和运行时 `--runtimeknob`。后端初始化根、运行库和框架实现之间可能仍有差异。

## 查询和解释结果

`compare_closure.py` 复核输入应用的文件散列、模块标识和目标。响应文件使用明确的入口和 `-r:` 路径。它不推断特性开关、XML 根和运行库的语义等价性。`summary.json` 单列配置与原始计数，`counts.tsv` 按口径列出交集和双向差集。SQLite 的 `comparison` 视图提供逐条身份、重复行数与见证。下面的查询列出扫描阶段双向差异最大的方法定义。

```sql
SELECT assembly, token, declaringType, name, windRows, ilcRows, windWitness, ilcWitness
FROM comparison
WHERE section = 'scan-methods' AND side <> 'both'
ORDER BY windRows + ilcRows DESC;
```

- `scan-methods` 和 `final-methods` 使用应用原始定义，对照 ILC 的方法体和具体 shadow，排除无 IL 的运行时实现。`*-with-runtime` 单独展示把 ILC 的导入、委托运行时方法等也算进去的影响。[ShadowMethodNode](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/Compiler/DependencyAnalysis/ShadowMethodNode.cs) 记录依赖，不能按独立机器码计算。
- `*-exact` 只比较能直接观察的具体身份。ILC 不必为每种引用类型实参建立独立节点。`*-canon` 以真实封闭实例为起点，按 ILC specific canon 规则投影引用实参，并递归处理泛型值类型。该口径含普通非泛型方法。它不改变编译器的共享决策。
- `compiled-bodies` 保留原始实现表示，包括各自的占位符。`retained-bodies` 还排除了 ILC 的折叠来源。类型模型、构造候选、句柄和元数据描述用途不同。`available-handles-vs-type-metadata` 只适合定位后续核查范围。
- `metadata-methods` 等按定义比较实际 WindAOT 行与 ILC 扫描元数据节点。核对最终 NativeFormat 成员时，还要按声明类型关联 `ilc_metadata.py` 的输出。`invoke-candidates` 比较非诊断调用器与最终反射调用映射。观察到缺少映射时先用实际反射调用验证。

跨阶段的见证编号不能通用。扫描和最终阶段分别查询对应图，反射映射查 `final.dgml.maps.tsv`。WindAOT 的方法、类型使用自己的 ID，反射行按数据行号从 1 开始。运行 `python -B evaluation/wind_trace.py <closure目录> <方法ID>` 查询保留原因。更详细的证据见 [图查询](../evaluation/ILC-GRAPH.md)、[MSTAT 读取](../evaluation/MstatReader/README.md) 和 [最终图校核](../evaluation/ILC-AUDIT.md)。

对不同构建的框架程序集，MVID 或令牌可能都不同。按程序集、嵌套声明、泛型元数、返回类型、参数和调用约定复核名义对应，另查修饰符、函数指针及重载歧义。不能将同名框架方法视为相同的输入 IL。

### 逐项核对最终反射描述

在上面的 `-ClosureCases` 实验完成后，对同一个 DLL 多做一次关闭 ILDiet 的静态检查。这里只使用它的原始定义清单，实际 WindAOT 成员行仍取自完整导出的 `sets.sqlite`。其他应用需传入原来的入口和所有本地引用。

```powershell
dotnet $tool "$run/managed/ClosureCases.dll" --platform windows --target x64 --check --no-ildiet --closure --report "$run/inventory"
python -B evaluation/compare_metadata.py "$run/inventory/closure" "$run/observer" "$run/sets/sets.sqlite" "$run/descriptions"
```

原始应用模块的 MVID 和 SHA-256 必须与差分数据库一致。建立数据库时应把 `metadata.log` 放在观察器目录中。工具在读取前用数据库中的散列校验该日志和最终反射映射。缺少散列时用新目录重新执行 `compare_closure.py`。

- `edges.tsv` 的每一行记录一个类型或一条声明类型到成员的关系。同一个 NativeFormat 句柄可能出现在多个声明类型下。先按程序集、声明类型、种类、句柄查找反射映射中的原始令牌，缺少映射时才尝试唯一签名。只有映射确认令牌后才能接受修饰符在签名文本中的缺失，结果标为 `map-modifier`。
- `definitions.tsv` 按程序集、定义种类、原始令牌列出 WindAOT 行数、ILC 扫描节点数及最终的两个句柄。类型一栏对照 WindAOT 可用类型句柄和 ILC 类型描述。两者用途不同。方法描述存在也不能保证反射调用成功。
- `summary.json` 中 `scanOnly` 和 `finalOnly` 比较 ILC 的两个阶段，`windOnly` 和 `ilcOnly` 比较 WindAOT 与 ILC 最终描述。某一类仍有未能确定的身份时，该类差集为 `null`，交集仅计已确认的定义。检查 `pending` 和逐行的 `decision` 后再下结论。

### 保留原因和框架差异

```powershell
python -B evaluation/ilc_graph.py build "$run/observer/scan.dgml" "$run/scan.sqlite" --mode all
python -B evaluation/closure_reasons.py "$run/sets/sets.sqlite" "$run/scan.sqlite" "$run/reasons.json"
python -B evaluation/compare_framework.py "$run/project/generated/closure" "$run/observer" "$run/framework"
```

这里的 `--mode all` 对应上文的 `-Full`。用首次标记图时改为 `--mode first`。查询最终图时，用 `final.dgml` 建立另一份索引，并给 `closure_reasons.py` 传入 `--phase final`。工具核对索引与差分所用身份表的 SHA-256。

`selected` 为每个独有方法定义选择一个见证。`nodes` 保留这些见证的上游子图，联合依赖会同时记录主条件和次条件。`directReasons` 按直接引入原因而非所有调用点计数。WindAOT 记录扫描栈外的请求，不会将它们臆断为应用入口。精查具体方法时还要结合分派、接收者和共享关系。

框架对照的 `alignment.tsv` 按定义记录匹配方式、签名和注意事项。按 `id` 连到 `evidence.tsv`，可看实际行数和首个见证。`counts.tsv` 中 `both` 只统计双方都观察到且可唯一配对的定义。`review` 表示需要复核，`unpaired` 表示缺少可用的对应声明。ILC 只报告观察到的节点，因此这些分类不能作为框架 API 覆盖率。
