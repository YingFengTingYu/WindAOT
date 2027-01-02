# Store 与 Phone 8.x 出站 TCP

Store 8.0、8.1 使用原有 .NET 11 的 `TcpClient` 和 `NetworkStream`。[编译器](../../../../src/Dn2Cpp.Transpiler/Compilation.StoreTcp.cs) 在目标框架的 `Socket` 实例入口按完整参数及返回类型查找[适配方法](../../../../src/Dn2Cpp.Runtime/StoreTcp.cs)。[原生层](../../../../src/WindAOT/templates/windows/StoreTcp.cpp) 调用 WinRT 的 `StreamSocket` 和输入、输出流。Store 固定使用该路径。Phone 8.0 Native 和 8.1 WinRT 可加 `--windows-socket-provider streamsocket` 或 `WindAOTWindowsSocketProvider=streamsocket` 复用这套实现。UWP 仍使用系统 Winsock，以上选项只供 Phone 使用。联网声明独立配置。

Phone 的选择作用于整个应用的 `Socket`。省略该选项或显式指定 `winsock` 均保留原有同步 UDP 能力，异步操作所需的桌面线程池 I/O 无法使用。选用 `streamsocket` 后只有出站 TCP，应用不能同时使用这条路径和 Winsock 的 UDP。该选择不改变 `HttpClient` 的系统传输。见[两条路径的对照与验证](../TlsWeb/README.md#phone-显式-streamsocket)。

## 范围

| 操作 | 行为 |
| --- | --- |
| 创建和连接 | 默认客户端可尝试 IPv4、IPv6，指定地址族时只尝试对应的地址。支持主机名、IP 地址、地址数组和 `IPEndPoint`，包括 Task 和带令牌的 ValueTask 重载。主机名通过[正向 DNS](../Forward/README.md)解析 |
| 收发 | 支持同步数组和 Span、异步 Memory 读写。按最多 16 KiB 分块，读取可提前返回，发送循环处理短写。支持一个读操作与一个写操作同时进行，同方向重叠报告 `SocketError.InProgress` |
| 等待和取消 | 同步调用等待 WinRT 完成，异步调用占用工作线程。等待期间允许协作式 GC。取消唤醒等待并请求 WinRT 取消对应操作。已传输的字节无法撤回，取消不保证底层流仍可继续使用 |
| 生命周期 | `ConditionalWeakTable` 关联托管套接字与独立的 `SafeHandle`。每次 I/O 持有引用直到取消回调注销。关闭会唤醒两侧等待者，最后一个引用释放后回收原生对象。延迟到达的完成回调只持有等待状态 |
| 关闭 | 保留框架的 `Socket.Dispose()` 和 `Close()`，通过虚方法 `Dispose(bool)` 执行派生类清理。套接字和网络流接受 `-1` 和 `0`，正毫秒数在关闭前抛出 `PlatformNotSupportedException`。`NetworkStream.Close(TimeSpan)` 仍用 .NET 的毫秒转换和范围检查 |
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

### 关闭行为回归

按上述命令重新构建并导出 `-p:StoreApp=true` 的探针。普通桌面对照检查派生套接字分别经 `Dispose()`、`Close()` 和 `Close(0)` 释放，要求每次只触发一次派生类清理。WinRT DLL 对照还直接检查适配层的 `Close(socket, 0)` 是否调用派生类清理。

Store 应用对象另在同一条连接上依次尝试 `Socket.Close(1000)`、`NetworkStream.Close(1000)` 和 `NetworkStream.Close(TimeSpan.FromSeconds(1))`，要求每次均明确拒绝。再检查负值和超界时长的参数异常，核对流仍可读写，完成同步和异步回送。收到 EOF 后分别用 `Close(-1)` 和 `Close(TimeSpan.Zero)` 正常关闭。桌面原生 .NET 允许正超时，只有 Store 导出运行这些平台拒绝断言。

### 已验证的范围

2027-01-02，桌面 .NET 11 与 WinRT DLL 均通过。新增关闭回归的[六份静态及四份桌面记录](close.json)使用锁定的 11.0.1 源码运行时包。Store 8.0 的 x86、x64、ARM32 各有 215、215、205 个导入，Store 8.1 各有 209、210、203 个。均通过对应应用 API 清单检查，没有导入 `ws2_32.dll`。四个 x86/x64 桌面入口各运行两次，返回常规退出码 0 和全部断言通过后的标记 73。两次均检查以下行为。

- 同步和异步各回送 49,153 字节，核对数组偏移、分块、先读后写的双向通信、EOF 及关闭后的读取。
- 读操作等待期间触发 GC，分别通过取消令牌和客户端关闭中断读取。
- 向仅绑定未监听的回环端点连接，要求明确报告连接拒绝。
- 拒绝访问原生 Socket 句柄和创建 UDP 套接字。显式请求带超时的关闭操作时先拒绝，再通过同一连接收发数据确认没有意外关闭。

旧版探针还在 Store 8.0 x64 和 8.1 x86 使用官方 11.0.1 包验证基本收发，但未覆盖派生释放。新探针的两个 ARM32 包仅交叉编译。上述运行结果只适用于未打包桌面对照，未验证 AppContainer 权限、IPv6 或外部路由。
