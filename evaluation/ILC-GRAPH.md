# 按节点追溯 ILC 依赖

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

在 .NET 11 ILC 生成 DGML 后，使用带 SQLite 的 Python 3 标准库为扫描图和最终图分别建库。每个输出路径必须是新文件。同一张图内用整数 ID 查询，跨图比较应另外核对程序集和成员身份。

```sh
python -B evaluation/test_ilc_graph.py
python -B evaluation/ilc_graph.py build scan.dgml scan.sqlite --mode all
python -B evaluation/ilc_graph.py summary scan.sqlite
python -B evaluation/ilc_graph.py trace scan.sqlite 42 53 --max-depth 128 --max-nodes 1024
```

- `--mode first` 表示输入来自 [FirstMarkLogStrategy](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.DependencyAnalysisFramework/FirstMarkLogStrategy.cs)。输出沿本轮首次标记的原因回溯。其他可能的原因没有记录。若普通节点有多条不同入边，建库会失败。
- `--mode all` 对应 [FullGraphLogStrategy](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.DependencyAnalysisFramework/FullGraphLogStrategy.cs)。图保留多种原因，遍历给出一份可由显式根解释的路径集合。根据日志无法断定首次标记顺序或唯一原因。没有指定模式时，若普通节点有多个原因就按 `all` 处理，否则标为 `unspecified`。
- 如果同目录有 `scan.dgml.ids.tsv`，工具逐行验证观察器输出。也可用 `--ids` 指定。必需列为 `id` 和 `labelHash`。后者是 XML 解码后原始标签的 UTF-8 字节的 SHA-256 小写十六进制。可选的 `kind` 值 `root` 与 `condition` 会和边的角色交叉验证。其他列不参与比较。
- `trace` 接受 1 至 128 个 ID，回溯时合并共享路径。默认限制为 2,048 个节点和反向 256 条边，两个上限都可调至 50,000。触及边界或遇到未确认的孤立节点时，输出 `complete=false`、`boundary` 和退出码 3。输入无效时返回非零退出码。程序不会为了缩短输出而只取联合条件的一半。

## 数据与判读

`nodes` 保留 `id`、原始 `label`、`labelHash` 和图中角色 `kind`。同名节点各有自己的 ID。`edges` 以 `source` 表示依赖方，`target` 表示由此引入的目标。仅当两端、原因 `reason` 与边的角色 `kind` 全部相同时才合并，并在 `copies` 中保存次数。查询两个方向都有索引。

```sql
SELECT e.source, n.label, e.kind, e.reason, e.copies
FROM edges e JOIN nodes n ON n.id = e.source
WHERE e.target = 42
ORDER BY e.source, e.reason;
```

根据 [ILC DgmlWriter](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.DependencyAnalysisFramework/DgmlWriter.cs#L120-L174)，空原因且无颜色的边来自显式根。绿色 `Primary` 和 `Secondary` 边的目标是联合条件，蓝色边引入受条件约束的目标。普通红色边沿用原始原因。无任何连边的节点，只有得到观察器确认才会计作未使用的根。其余孤立节点单独统计。

`witness` 记录每个 ID 的 `depth`、`source` 与不同入边数 `incoming`。从显式根开始，普通节点取最小前驱深度加一，联合条件取两个前驱深度中的较大值加一。出现多个相同深度的候选时，依次按来源 ID 和原因排序，选一条示例边。联合条件保留两条输入。无根支撑的依赖环无法成为证明。图结构完整不代表所有运行时依赖均已建模。

XML 按块解析，所有边存放在磁盘。内存里按 ID 保存紧凑状态，随节点数线性增长。建库时还需给 SQLite 的索引和临时排序预留磁盘空间。建议一次只处理一张大图。
