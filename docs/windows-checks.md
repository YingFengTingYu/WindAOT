# Windows x64 功能验证

> 这份历史说明省略了外部样例。当前可复现的步骤见 [legacy 文档](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。

preview.6 的日常验证使用 Windows x64、.NET 10 和 MSVC Release。目标为独立 C++11 程序。对照使用相同输入程序集和资源的 .NET 客户端。项目目录中的测试驱动、比较程序和本地服务器属于测试设施。

## 验证单项 API

在仓库根目录使用 PowerShell。以下命令只构建需运行的项目，适合开发时反复验证。

```powershell
dotnet build tests/Verify -c Release -p:BuildTestInputs=false
$verify = "tests/Verify/bin/Release/net10.0/Verify.dll"
$tool = "src/WindAOT/bin/Release/net10.0/WindAOT.dll"
dotnet build tests/WinInterop -c Release
dotnet $verify --windows --targets x64 --projects WinInterop --no-diagnostics --stress
```

| 项目 | 覆盖的主要行为 |
| --- | --- |
| `WinInterop` | Enum.Parse、受约束的值类型 Equals、字符串与字符 Span 的哈希一致性、委托与原生函数指针互转、SpinWait 与超时 |
| `Queries`、`Handles` | LINQ Average、泛型数值运算的异常与符号、数值分组、线程和进程的累计分配字节数 |
| `JsonData` | JsonElement.DeepEquals、无损十进制比较、重复属性次序、模型与对象集合序列化、命名与忽略策略、源生成上下文 |
| `Streams`、`Platform` | 文本流、编码和 BOM、相对路径与长路径、通配符、临时目录、URI 查询参数和片段 |
| `Workers`、`Concurrent` | 线程退出、竞争时让出堆锁、并发队列、Parallel.ForEach、取消和异常聚合 |

## 边界

- [累计分配量](https://learn.microsoft.com/en-us/dotnet/api/system.gc.getallocatedbytesforcurrentthread?view=net-10.0)包含本次逻辑分配的 WindAOT 对象头和有效载荷。复用内存也计数，回收不会相减。原生库私有分配除外。只有调用相应 API 的程序才生成计数更新。Windows 持锁时可以直接返回进程精确累计值。
- [JsonElement.DeepEquals](https://learn.microsoft.com/en-us/dotnet/api/system.text.json.jsonelement.deepequals?view=net-10.0) 按十进制有效数字比较，重复属性按出现顺序配对。写入器仅为受支持的闭合模型和集合生成代码。任意转换器、部分自定义结构的默认值比较、未知的运行时模型仍可能返回诊断或抛出不支持异常。
- `Parallel.ForEach` 当前覆盖默认调度器的 `Action<T>` 形式。支持并发提交和等待时让出执行，CPU 密集的托管代码仍受全局堆锁限制。委托回调使用静态槽，每种签名的委托类型有 64 个槽，仅覆盖受支持的原生 ABI。
- 递归枚举跳过子目录重解析点。递归删除拒绝卷根和共享根，目标为目录联接时仅移除链接。临时目录前缀含 NUL 会被拒绝。URI 构造器目前支持从绝对 URI 修改查询串和片段。文本比较与数值格式不覆盖全部区域性规则。
