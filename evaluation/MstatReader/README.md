# 读取 NativeAOT 的 MSTAT 2.2

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

在安装了 .NET 11 SDK 的宿主机上运行。读取器只用 SDK 随附的库。输入是可信的 ILC 编译产物，不加载或执行被分析的程序集。

```sh
dotnet build evaluation/MstatReader -c Release
dotnet evaluation/MstatReader/bin/Release/net11.0/MstatReader.dll app.mstat rows.tsv
```

请使用新的输出路径，或把第二个参数改成 `-` 输出到标准输出。标准错误输出按种类列出行数和 `bytes` 总和。表格采用无 BOM 的 UTF-8 编码，一行一条记录，制表符分列。反斜杠、制表符、回车和换行分别转义为 `\\`、`\t`、`\r` 和 `\n`。解析时按字面制表符切分，再逐字符反转义，不使用 CSV 引号规则。只有退出码为 0 时才能使用输出。

## 记录范围

格式依据 [.NET 11.0.1 的 MstatObjectDumper](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/MstatObjectDumper.cs) 和 [ObjectWriter 的折叠处理](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/Compiler/ObjectWriter/ObjectWriter.cs#L347-L359)。

| `kind` | 统计对象 | 关联与大小 |
| --- | --- | --- |
| `method` | 实际发射的代码体 | `bytes` 是代码字节，`gc`、`eh` 分列记录 GC 和异常处理数据 |
| `alias` | 被折叠的方法 | `token` 属于原方法，`relatedToken`、`relatedOwner` 和 `symbol` 属于保留代码的目标。每条折叠边一行，代码大小留空 |
| `type` | 发射的 EEType | `bytes` 是 ILC 报告的对象大小 |
| `blob` | 其他数据按节点类别汇总 | `name` 包括元数据和若干反射映射表类别 |
| `field` | RVA 字段数据 | 已计入 `blob`，不要重复累加 |
| `frozen` | 冻结对象 | `token` 表示对象类型。序列化对象可能另有归属类型。已计入 `blob` |
| `resource` | 清单资源 | `token` 表示程序集引用，`name` 是资源名。已计入 `blob` |

同一实体可能有多行记录。折叠边可用 `relatedToken` 和 `symbol` 联合匹配 `method`。符号来自 `.names`，可与同一次编译最终 DGML 的节点标签核对。即使符号匹配，也要检查图里是否有同名节点。MSTAT 不包含完整的扫描闭包或逐个反射成员。请分别检查扫描图、最终图和元数据日志。各对象的字节数也无法直接替代链接后可执行文件的分段测量。

## 身份比较

- `token` 与 `relatedToken` 只在当前 MSTAT 内有效。跨编译器比对要从程序集与结构化签名开始。
- `assembly` 是程序集简单名，`definition` 是声明类型的命名空间和名称，嵌套类型用 `+`。类型行描述类型本身。`owner` 保留程序集和类型实参，例如 ``[Example]Box`1[[System.Private.CoreLib]System.Int32]``。数组和指针沿用元素程序集，`[]` 和 `[*]` 区分向量与一维多维数组类型。
- `name`、`arity`、`arguments` 分别给出成员名、方法泛型参数个数和方法实参。实参列表无外层括号。泛型和数组内部也可能含逗号。
- `signature` 使用 [ILC 发射的原始定义签名](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/TypeSystem/MetadataEmitter/TypeSystemMetadataEmitter.cs#L264-L310)。方法按返回类型及括号内参数列表编码。`!0`、`!!0` 指类型变量和方法变量。`header` 保存签名首字节，比较时保留静态、实例和调用约定等差异。
- `canonical` 检查声明类型与方法实参中出现的 CoreLib 规范占位符。`none`、`specific`、`universal`、`mixed` 分别表示无占位符、含 `System.__Canon`、含 `System.__UniversalCanon` 和两者都有。占位符无法还原所有原始封闭实参。
- `display` 参考 [ILC 的诊断类型名](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/TypeSystem/Common/Utilities/DebugNameFormatter.cs) 与 [方法显示名](https://github.com/dotnet/runtime/blob/v11.0.1/src/coreclr/tools/Common/TypeSystem/Common/MethodDesc.ToString.cs)，便于人工查找。诊断名会省略部分命名空间、程序集及返回类型。
- `flags` 以逗号分隔。`ambiguous-assembly`、`ambiguous-display`、`ambiguous-signature` 分别标记输入内重名的程序集引用、同显示名的不同实体，以及其中完整成员签名仍相同的记录。`duplicate-symbol` 标记多个方法体共用的符号，`target-symbol` 说明当前符号属于折叠目标，`unresolved-target` 表示目标没有唯一匹配。`included-in-blobs` 提醒该项已计入数据汇总。编译器生成的方法即使签名相同也可能有不同代码。不要直接按显示名或签名去重。
