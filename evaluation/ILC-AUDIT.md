# 校核 ILC 最终图与 MSTAT

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

使用同一次 ILC 编译生成的最终图身份表和 [MSTAT 2.2 逐项表](MstatReader/README.md)。两端必须有一致的程序集输入、编译配置和保留根。扫描图描述的是更早的分析阶段，不能用来替代最终图。

```sh
python -B evaluation/test_audit_ilc.py
python -B evaluation/audit_ilc.py final.dgml.ids.tsv rows.tsv audit.json --pairs pairs.tsv
```

输出路径必须是新文件。默认根据观察器特征识别版本，也可显式加 `--schema v1` 或 `--schema v2`。可选参数 `--graph final.sqlite` 会只读打开 [依赖图索引](ILC-GRAPH.md)，逐项核对 ID、UTF-8 标签及其 SHA-256。脚本使用 Python 标准库，流式读取报告，临时 SQLite 库建在 JSON 输出目录中。程序会再次读取 MSTAT 表以核对散列。

## 匹配方法

- `method` 只在 `body` 节点中匹配。先按符号的 UTF-8 散列定位候选，再比较程序集、声明类型、封闭实参、方法名、泛型元数、签名及调用约定。相同标签的其他节点不产生额外方法。完整结构相同记为 `structural`。MSTAT 没有输入 DLL 的 MVID 与原始定义 token，这两项来自观察器。
- `alias` 表示被折叠的来源。`symbol`、`relatedToken` 和 `relatedOwner` 属于实际发射的目标，三项必须一致。来源要在尚未匹配的 `body` 中单独查找。v2 还要求来源带有 `folded` 标志，实际发射的目标不能带该标志。v1 缺少这个标志，折叠来源只能通过剩余候选及结构推断。方向依据 [ILC 对象写入器](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/Compiler/ObjectWriter/ObjectWriter.cs#L347-L359) 和 [MSTAT 写入器](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/MstatObjectDumper.cs#L103-L111)。
- `embedded-signature` 和 `function-pointer` 表示仅核对了观察器可表达的部分。函数指针内部调用约定、可选或必需的自定义修饰符仍需单独核对。不同候选在投影后冲突时，脚本不会任选一个。
- `synthetic-owner` 和 `synthetic-name` 表示编译器生成的实体。前者可核对所有者及名称，后者只能核对生成类型定义名和成员名。此类节点没有可核对的输入定义 token。不能直接归为用户 IL 方法。
- `type` 统计最终发射的 EEType。分析图中的 `type` 和 `constructed` 等节点是不同阶段的需求，同一类型可以对应多个节点。冻结对象和 v1 的 RVA 数据只有类别与符号可核对，标为 `symbol-class-only`。查询候选超过 64 个时保守地报告冲突。

## 结果

退出码 0 表示按上述证据层级完成核对，3 表示生成了含差异的报告。输入或输出错误返回非零退出码，此时请忽略可能不完整的文件。

- `matched`、`matchedBytes` 按证据强度分别列出记录和字节。查看 `issues`、`examples` 和 `collisions` 了解未匹配项与重名情况。`reconciled` 不保证所有行都是精确签名匹配，也不能证明两种运行时的行为一致。
- `totals`、`byAssembly` 分列实际代码、GC、异常处理、类型、折叠来源和细分数据。析出的字节数来自输入 MSTAT 表，不是链接后 PE 大小。程序集按 MSTAT 中的简单名分组。冻结对象按对象类型的程序集归类，无法据此判定由哪个业务程序集分配。
- `blobs` 按全局节点类别计数，无法逐项归到每个程序集。资源、RVA 字段与冻结对象已经包含在相应数据区中。不要重复累加。`blobMinusDetail` 可用来查数据区与逐项字节的差额。
- 可选 `pairs.tsv` 的 `row` 是 MSTAT 表的行号，表头占第 1 行。`token` 是 MSTAT 文件内部 token。`id`、`labelHash` 属于当前候选图节点，`definitionToken` 是观察器提供的输入 token。折叠行的 `targetId` 属于保留代码的目标。全局 blob 和清单资源只做汇总。
