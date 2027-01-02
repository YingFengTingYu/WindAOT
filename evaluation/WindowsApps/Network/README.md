# Windows 应用的 DNS、Socket 与 HTTP

## 适用范围

[SDK 探针](../Capabilities/sdk.json) 分别检查所选应用分区的头文件声明、默认导入库和应用 API 清单。COFF 库含有某个符号，并不能保证应用有权使用该函数。下表区分当前托管路径和独立的 WinRT 能力。

| 目标 | `System.Net.Dns` | `System.Net.Sockets` | `HttpClient` |
| --- | --- | --- | --- |
| UWP | 测试本机名、同步和异步 IPv4 正向解析 | 同步 IPv4 UDP、异步 TCP 和 [SslStream](TlsTcp/README.md) | Windows.Web.Http 或 WinHTTP |
| Store 8.0、8.1 | [WinRT 本机名与同步、异步正向解析](Forward/README.md) | [出站 TCP、TcpClient 和 NetworkStream](Tcp/README.md) | StreamSocket |
| Phone 8.0 Native、8.1 WinRT | [WinRT 本机名与同步、异步正向解析](Forward/README.md) | 默认 Winsock 可用同步 IPv4 UDP。另可显式选择 [StreamSocket 出站 TCP](Tcp/README.md) | StreamSocket |

[四个 TCP 包的记录](tcp.json)包含源程序集、包、导入库、PE 摘要和桌面对照退出码。Store 8.0 x64 和 8.1 x86 都验证了出站 TCP 的关闭、取消和异常。Store 8.0 x64 与 UWP x64 还通过 SNI、同步 TLS 1.2 和异步 TLS 1.3 的双向传输检查。没有更改 AppContainer 的回环策略。

- UWP 使用 `WindowsApp.lib`。SDK 10.0.26100.0 下，指定 `WINAPI_FAMILY_APP`、`_WIN32_WINNT=0x0A00` 和 `NTDDI_VERSION=0x0A000000` 可编译两个网络探针所需的 22 个不同 Winsock 入口。这项检查没有运行早期的 Windows 10。
- Store 8.0 的应用 API 清单不包含这些 Winsock 调用。8.1 清单中有部分同名项，但本次使用的 Store SDK 缺少对应的 Winsock 2 头文件和导入库。现有证据无法据此断言 8.1 系统完全没有这些 API。两个版本均能使用 WinRT 网络接口。
- Phone 的 `ws2_32.lib` 中包含 `GetAddrInfoW`、`FreeAddrInfoW`、`GetAddrInfoExW`、`FreeAddrInfoExW` 和 `GetAddrInfoExCancel`。Phone 分区头文件和两版 PublicAPI 清单没有公开这五项。现有 `getaddrinfo` 不能直接接收 .NET 传入的 UTF-16 参数和结果布局。
- [IPv6 探针](Scope.cs) 检查普通地址及数字接口索引。应用分区没有公开 `ConvertInterfaceNameToLuidW` 和 `ConvertInterfaceLuidToIndex`。UWP 的 `if_nametoindex` 也受头文件分区限制。WindAOT 在解析命名作用域时抛出 `PlatformNotSupportedException`，防止将指定接口静默替换为索引零。
- [公有站点 SslStream](TlsWeb/README.md)使用 `TcpClient`、显式 Mbed TLS 和来自仓库 CA 包的单个自定义根。六个签名 PC 包分别完成 TLS 1.2、1.3 的认证、ALPN 与 HEAD。
- [联网签名包](../Http/Managed/README.md)记录 UWP、Store 8.0/8.1 的 x86 与 x64 实测，包括 HTTPS 失败、版本策略、AppContainer 身份和进程码。
- [HTTP 证书策略和异常对照](HttpBridge/README.md) 测试三种传输。[SslStream 回环测试](TlsTcp/README.md) 另在 Store 8.0 和 UWP 上验证 `TcpClient.GetStream()` 承载的 TLS 1.2 和 1.3。
- 由 WindAOT 生成清单时，只有显式指定 `--windows-internet-client` 才会添加 AppX 的 `internetClient` 或 Phone 8.0 XAP 的 `ID_CAP_NETWORKING`。原有 UWP 项目由自己的清单控制。联网声明不会提供缺失的 ABI，也不保证本机回环、局域网或监听权限。

## WinRT 正向解析

Store 和 Phone 的 8.0、8.1 SDK 分别在 `Include/winrt`、`Include/abi` 下提供 `windows.networking.sockets.idl` 和 `windows.networking.connectivity.idl`。[独立探针](winrt_dns.cpp) 调用 `NetworkInformation.GetHostNames` 查询本机名称列表，再用 `DatagramSocket.GetEndpointPairsAsync` 解析 `localhost` 和服务名 `80`。它检查每个 `EndpointPair.RemoteHostName` 都是回环地址，不发送数据报、不打印主机名。

该接口返回本地和远端的端点配对。[托管适配和独立验证](Forward/README.md) 说明如何筛选地址族、去重、保留数字作用域、处理错误和取消。端点不包含 PTR 查询或完整的主机记录信息，Store 和 Phone 上的 `Dns.GetHostEntry` 会抛出 `PlatformNotSupportedException`。UWP 的主机查询仍然调用系统 Winsock。

```powershell
$probe = 'evaluation/WindowsApps/Network/winrt_dns.py'
py -3 -B $probe --sdk 10.0.26100.0 --host
py -3 -B $probe --model store --sdk 8.0 --arch x86 --kits $storeKits
py -3 -B $probe --model phone81 --sdk 8.1 --arch arm32 --kits $phoneKits --vc-tools $vc12 --arm-compiler $armCl
```

`$storeKits` 和 `$phoneKits` 分别是 Windows Kits 和 Windows Phone Kits 的上一级目录。`$vc12` 是 VS 2013 的 VC 目录，`$armCl` 是 v143 的 `bin/Hostx64/arm/cl.exe`。只有 `--host` 会在 Windows x64 桌面进程执行 DLL。其余命令编译目标分区的源码并核对 COFF 架构。

## 托管探针与证据

从仓库根目录执行，使用 .NET 11。各模式独立编译，避免 DNS 解析代码影响纯 UDP 的导入集合。

```powershell
$out = Join-Path $env:TEMP ('WindNetwork-' + [guid]::NewGuid().ToString('N'))
foreach ($kind in 'Dns','Socket','Scope') {
    dotnet build evaluation/WindowsApps/Network -c Release "-p:Probe=$kind" --artifacts-path "$out/obj-$kind" -o "$out/$kind"
}
dotnet "$out/Dns/NetworkDns.dll"
dotnet "$out/Socket/NetworkSocket.dll"
py -3 -B evaluation/WindowsApps/Network/test_phone_imports.py
py -3 -B evaluation/WindowsApps/test_imports.py
```

将三份 DLL 分别作为 [Windows 应用导出流程](../README.md) 的输入。Scope 的命名作用域断言针对 WindAOT 应用目标。DNS 使用 `localhost`，UDP 仅在进程自己的两个回环端点之间传输五个字节。请用包内诊断日志和返回值核对设备执行，网络隔离错误会使测试失败。

2027-01-02 的检查结果如下。

| 检查 | 结果 |
| --- | --- |
| Windows x64 桌面 .NET 11 | [Dns](Dns.cs) 与 [Socket](Socket.cs) 通过 |
| WinRT 声明和 COFF 架构 | Store 两代各 x86、x64、ARM32，Phone 两代各 x86、ARM32，UWP 26100 的 x86、x64、ARM64 和 22621 的 ARM32，共 14 项通过 |
| Windows x64 桌面 WinRT | 成功枚举本机名称，解析出两个回环端点 |
| UWP 26100 x64 | Dns、Scope 和 Socket 均生成未签名 AppX，通过 PE、CRT 和应用 API 清单检查 |
| Phone 8.0 x86、8.1 x86 和 ARM32 | Socket 生成 8.0 XAP 及 8.1 AppX。三份 `ws2_32.dll` 导入均为 13 个序号及 `WSASocketW`、`WSAIoctl` 两个名称。ARM32 使用外部 win-arm 11.0.1 运行时包 |
| Phone 8.0 ARM32 | [HttpProbe](../Http/Managed/Program.cs) 使用外部 win-arm 11.0.1 运行时包生成 XAP，通过 Marketplace 清单和 PE 检查 |

Phone 的序号检查要求同架构 `ws2_32.lib` 中的唯一映射与 PublicAPI 的 DLL、导出名称和序号同时匹配。[负向测试](test_phone_imports.py) 覆盖错误序号、受限 API、其他 DLL 和歧义映射。表中 AppX 和 XAP 仅做构建及静态检查，没有注册、激活或修改网络环境。上述 UDP 用例未覆盖 TCP、异步套接字、组播或反向 DNS。
