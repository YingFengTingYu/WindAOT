# Windows 应用 HTTP 回环对照

在 Windows x64 上使用 .NET 11、PowerShell 7、x64 Python 3.11 以上版本、MSVC Store CRT 和 Windows SDK。在仓库根目录执行以下脚本。

```powershell
py -3 -B evaluation/WindowsApps/Network/http_bridge.py --sdk 10.0.26100.0
py -3 -B evaluation/WindowsApps/Http/store.py
py -3 -B evaluation/WindowsApps/Http/check.py --web
py -3 -B evaluation/WindowsApps/Http/check.py
```

第一项将 [DnHttp 的实际发送入口](../../../../internal/DnHttp/src/DnHttp/DnHttpBackend.cs) 编进宿主测试程序，逐个装入由 Windows 模板编译的本地 DLL。明文和 TLS 服务器只绑定 `127.0.0.1` 的临时端口。不安装证书，不修改回环豁免。其余三项覆盖原生 ABI、请求与响应内容、重定向、取消和传输策略。

2027-01-02 在 Windows x64 上使用 SDK 10.0.26100.0 实测，三条传输的同步 `Send` 和异步 `SendAsync` 均通过以下断言。

- 自定义服务器证书回调、证书链策略、在线吊销检查和自定义目标名均在发送前触发 `PlatformNotSupportedException`。测试服务器拒绝任何落入这些路径的请求。
- 普通 HTTP 404 保留状态码和响应正文 `abcdef`。
- 临时自签名证书被拒绝。托管调用收到没有 HTTP 状态码的 `HttpRequestException`，消息保留原始传输错误。

| 模板 | 部署选择 | 回环证书错误 |
| --- | --- | --- |
| StoreHttp.cpp | Store 8.0/8.1、Phone 8.0/8.1 | `0x800B0109` |
| WindowsWebHttp.cpp | 早期 UWP 路径 | `0x80072F0D` |
| WindowsHttp.cpp | UWP 的 SDK 与最低系统均达到 10.0.20348.0 | `12175` |

上表的运行结果来自桌面进程。它没有运行生成的 AppX 或 XAP，也未验证历史系统上的证书库、联网能力或 TLS 版本协商。Store 和 Phone 的 SDK 8.0 提供 `SocketProtectionLevel_Ssl`，8.1 提供 `Tls12`。8.0 目标只在检测到 `IStreamSocket2` 时请求较新的保护级别。握手失败直接返回错误。

使用 WindAOT 从 DLL 生成清单时，`--windows-internet-client` 为 Store、UWP 和 Phone 8.1 的 AppX 添加 `internetClient`，为 Phone 8.0 的原生 XAP 添加 `ID_CAP_NETWORKING`。省略选项时不添加联网能力。UWP 项目使用自己的清单，不能用此选项覆盖。

同日使用 [HttpProbe](../../Http/Managed/README.md) 交叉编译并核验清单。Phone 8.0 x86 XAP 检查了 213 个导入和 Marketplace `AllowList.xml`，ARM32 XAP 也通过检查。Phone 8.1 x86 AppX 的 206 个导入通过 `AllowList81.xml` 检查。未在手机上激活。

## HTTP 版本策略

本机 .NET 11.0.1 共享框架和 `win-x64` 运行时包的 `System.Net.Http.dll` 枚举值与[官方源码](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Net.Http/src/System/Net/Http/HttpVersionPolicy.cs#L19-L38)一致。[托管入口](../../../../internal/DnHttp/src/DnHttp/Http2StreamBackend.cs)按名称转换为[原生协议](../../../../runtime/core/dn2cpp_core.h)的整数。直接传递枚举值会对调后两种策略。

| 策略 | .NET 11 | DnHttp | 请求 1.0、响应 1.1 时三个 Windows 后端的结果 |
| --- | ---: | ---: | --- |
| `RequestVersionOrLower`（默认） | 0 | 0 | 拒绝 |
| `RequestVersionOrHigher` | 1 | 2 | 接受，保留响应版本 1.1 |
| `RequestVersionExact` | 2 | 1 | 拒绝 |

在仓库根目录执行以下命令。第一项捕获同步、异步原生调用的实际参数，包括未设置策略的请求。修复前有四处不匹配，修复后八项均通过。第二项在本机 HTTP/1.1 服务上执行 `HEAD /head`。三个 Windows 后端的同步和异步请求均符合表中结果。拒绝时检查 `HttpRequestException` 的版本策略错误，其他连接失败不算通过。UWP 签名包的 HTTP/2 协商、Store 系统 HTTPS 的失败记录和 Linux curl 回环对照见[托管探针](../../Http/Managed/README.md)。

```powershell
dotnet run --project evaluation/WindowsApps/Network/HttpReadCancellation -c Release -- --version-policy
py -3 -B evaluation/WindowsApps/Network/http_bridge.py --sdk 10.0.26100.0
```

## UWP 代理选择

从仓库根目录运行[独立探针](../../Http/proxy.py)。它不发送 HTTP 请求，不读取代理地址，也不修改系统设置。

```powershell
py -3 -B evaluation/WindowsApps/Http/proxy.py --sdk 10.0.26100.0
```

在 x64 桌面使用 SDK 10.0.26100.0 通过以下检查。SDK 10.0.22621.0 的 ARM32 应用分区另通过两条 UWP 传输的 DLL 编译和链接。

- [托管测试](../HttpReadCancellation/Program.cs)用 `--proxy-options` 检查同步和异步发送，组合 `UseProxy` 的默认值、显式开启和关闭，以及 `EnableMultipleHttp2Connections` 的两个值。原生打开函数的最后一个整数保留原有标志 1，新增标志 2 表示禁用代理。
- [原生测试](../../Http/proxy.cpp)读回实际 Windows.Web.Http 过滤器的 `UseProxy`，并检查传给 `WinHttpOpen` 的访问模式。默认配置保留系统选择。显式关闭时分别调用 `IHttpBaseProtocolFilter::put_UseProxy(false)` 和选择 `WINHTTP_ACCESS_TYPE_NO_PROXY`。前者属于 UniversalApiContract 1.0，现有 Cookie 隔离仍需 10586。WinHTTP 的 SDK 和最低系统门槛仍为 20348。

Store 与 Phone 沿用 StreamSocket 的系统连接策略。该接口没有等效的代理开关，不能保证强制直连。现代 Windows 上的 [StreamSocket 可以自动探测代理](https://learn.microsoft.com/en-us/uwp/api/windows.networking.sockets.streamsocket#support-for-proxies)。便携版 curl 的代理行为保持原样。此项只覆盖 UWP 的代理开关，没有增加自定义代理地址、凭据或绕过列表支持。应用的联网能力和回环限制仍由 Windows 执行。
