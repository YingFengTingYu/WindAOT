# Store 8.x 出站 TCP

Store 8.0、8.1 使用原有 .NET 11 的 `TcpClient` 和 `NetworkStream`。[编译器](../../../../src/Dn2Cpp.Transpiler/Compilation.StoreTcp.cs) 在目标框架的 `Socket` 实例入口按完整参数及返回类型查找[适配方法](../../../../src/Dn2Cpp.Runtime/StoreTcp.cs)。[原生层](../../../../src/WindAOT/templates/windows/StoreTcp.cpp) 调用 WinRT 的 `StreamSocket` 和输入、输出流。这个路径不改变 Phone 或 UWP，也不为应用增加联网权限。

## 范围

| 操作 | 行为 |
| --- | --- |
| 创建和连接 | 默认客户端可尝试 IPv4、IPv6，指定地址族时只尝试对应的地址。支持主机名、IP 地址、地址数组和 `IPEndPoint`，包括 Task 和带令牌的 ValueTask 重载。主机名通过[正向 DNS](../Forward/README.md)解析 |
| 收发 | 支持同步数组和 Span、异步 Memory 读写。按最多 16 KiB 分块，读取可提前返回，发送循环处理短写。支持一个读操作与一个写操作同时进行，同方向重叠报告 `SocketError.InProgress` |
| 等待和取消 | 同步调用等待 WinRT 完成，异步调用占用工作线程。等待期间允许协作式 GC。取消唤醒等待并请求 WinRT 取消对应操作。已传输的字节无法撤回，取消不保证底层流仍可继续使用 |
| 生命周期 | `ConditionalWeakTable` 关联托管套接字与独立的 `SafeHandle`。每次 I/O 持有引用直到取消回调注销。关闭会唤醒两侧等待者，最后一个引用释放后回收原生对象。延迟到达的完成回调只持有等待状态 |
| 失败 | 连接拒绝保留 `SocketError.ConnectionRefused`。流的套接字错误通过 `IOException` 传递。原生端点和缓冲区仅在操作完成后读取 |

该实现只支持出站 TCP 和普通数据流。没有可交给外部 API 的 WinSock 句柄，无法绑定本地端口、监听、接受连接、使用 UDP、设置 Socket 选项、执行半关闭或按超时关闭。`NetworkStream.CanTimeout` 返回 false。未接入的 Socket 重载、APM、事件参数、非零收发标志和不支持的构造方式显式拒绝。可用应用的取消令牌限定异步等待。

## 复核

以下命令不安装应用，不修改回环豁免。第一条用桌面 .NET 和编译为 DLL 的实际 WinRT 适配层分别连接测试脚本创建的 IPv4 回环端点。后续步骤运行[核验过的应用对象](../../console_host.py)，在 `TcpClient` 和 `Stream` 公共入口测试。工具参数见[Windows 应用构建说明](../../README.md)。

```powershell
py -3 -B evaluation/WindowsApps/Network/Tcp/check.py
$out = Join-Path $env:TEMP ('WindTcp-' + [guid]::NewGuid().ToString('N'))
dotnet build evaluation/WindowsApps/Network/Tcp -c Release -p:StoreApp=true --artifacts-path "$out/obj" -o "$out/bin"
dotnet $tool "$out/bin/Tcp.dll" --platform windows --target x64 --windows-model store --windows-sdk 8.0 -o "$out/store80"
py -3 -B "$out/store80/windows/build.py" --kits $storeKits --clang $clang --jobs 2 --diagnostics
py -3 -B evaluation/WindowsApps/Network/Tcp/check.py --export "$out/store80" --kits $storeKits
```

2027-01-02，桌面 .NET 11 与 WinRT DLL 均通过。Store 8.0 x64 和 8.1 x86 使用官方 11.0.1 运行时包生成未签名 AppX，分别通过 6.2 和 6.3 应用 API 清单检查，没有导入 `ws2_32.dll`。两个桌面入口各运行两次，返回常规退出码 0 和全部断言通过后的标记 73。两次均检查以下行为。

- 同步和异步各回送 49,153 字节，核对数组偏移、分块、先读后写的双向通信、EOF 及关闭后的读取。
- 读操作等待期间触发 GC，分别通过取消令牌和客户端关闭中断读取。
- 向仅绑定未监听的回环端点连接，要求明确报告连接拒绝。
- 拒绝访问原生 Socket 句柄和创建 UDP 套接字。显式请求带超时的关闭操作时先拒绝，再通过同一连接收发数据确认没有意外关闭。

Store 8.0 x64 另用源码构建的 11.0.1 运行时包通过同样的检查，并验证 `NetworkStream.CanTimeout` 为 false。两版 SDK 的 ARM32 上交叉编译并链接原生入口，核对应用 API 清单。以上运行结果仅适用于未打包桌面对照，尚未验证设备上的权限隔离、IPv6 网络、外部路由或真实 Store 激活。
