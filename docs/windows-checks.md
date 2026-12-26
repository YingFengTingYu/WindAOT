# Windows x64 功能验证

> 这份历史说明省略了外部样例。当前可复现的步骤见 [legacy 文档](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。

preview.6 和 preview.7 的日常验证使用 Windows x64、.NET 10 和 MSVC Release。目标为独立 C++11 程序。对照使用相同输入程序集和资源的 .NET 客户端。项目目录中的测试驱动、比较程序和本地服务器属于测试设施。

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

## 位图与显存驻留

preview.7 使用 Windows SDK 的 [GDI+ 初始化接口](https://learn.microsoft.com/en-us/windows/win32/api/gdiplusinit/nf-gdiplusinit-gdiplusstartup) 和[位图锁定接口](https://learn.microsoft.com/en-us/windows/win32/api/gdiplusheaders/nf-gdiplusheaders-bitmap-lockbits)。通过 `SafeHandle` 保活图像、设备上下文和启动令牌。只在编译器所在机器上读取版本匹配的 Windows Desktop 元数据。应用目录和 `-r` 优先。原生程序不需要部署 System.Drawing.Common.dll。

以下可选测试需要 Windows Desktop 目标包。用 `GetHdc` 在内存位图绘图，逐像素复核 PNG 读写，检查行填充、重复锁定和释放。当前只支持部分位图和图形操作，未实现完整的 System.Drawing。

本项未计入原项目另一个 `--widescreen` 模式。该模式依赖窗口合成器提供实际客户区画面，在当前隐藏窗口中，原版 .NET 就得到全黑图像，未通过第一张标题画面的断言。

## 边界

- [累计分配量](https://learn.microsoft.com/en-us/dotnet/api/system.gc.getallocatedbytesforcurrentthread?view=net-10.0)包含本次逻辑分配的 WindAOT 对象头和有效载荷。复用内存也计数，回收不会相减。原生库私有分配除外。只有调用相应 API 的程序才生成计数更新。Windows 持锁时可以直接返回进程精确累计值。
- [JsonElement.DeepEquals](https://learn.microsoft.com/en-us/dotnet/api/system.text.json.jsonelement.deepequals?view=net-10.0) 按十进制有效数字比较，重复属性按出现顺序配对。写入器仅为受支持的闭合模型和集合生成代码。任意转换器、部分自定义结构的默认值比较、未知的运行时模型仍可能返回诊断或抛出不支持异常。
- `Parallel.ForEach` 当前覆盖默认调度器的 `Action<T>` 形式。支持并发提交和等待时让出执行，CPU 密集的托管代码仍受全局堆锁限制。委托回调使用静态槽，每种签名的委托类型有 64 个槽，仅覆盖受支持的原生 ABI。
- 递归枚举跳过子目录重解析点。递归删除拒绝卷根和共享根，目标为目录联接时仅移除链接。临时目录前缀含 NUL 会被拒绝。URI 构造器目前支持从绝对 URI 修改查询串和片段。文本比较与数值格式不覆盖全部区域性规则。
