# 打包应用的正向 DNS

## 支持范围

[编译器](../../../../src/Dn2Cpp.Transpiler/Compilation.WindowsDns.cs) 只替换目标框架 `System.Net.NameResolution` 中的对应方法。Store 8.0、8.1 和 Phone 8.0 Native、8.1 WinRT 共用 [WindowsDns](../../../../src/Dn2Cpp.Runtime/WindowsDns.cs) 和 [LegacyDns.cpp](../../../../src/WindAOT/templates/windows/LegacyDns.cpp)。UWP 的 `GetHost*` 方法保留框架 Winsock 路径。

| 调用 | Store 和 Phone 8.x 的行为 |
| --- | --- |
| `Dns.GetHostName()` | 取 `NetworkInformation.GetHostNames()` 中首个域名的首段。域后缀、名称排序由系统决定，缺少域名时报告查询失败 |
| `Dns.GetHostAddresses("")` | 读取同一枚举中的本机 IPv4 和 IPv6 地址，不假定本机地址一定包含回环 |
| `GetHostAddresses` 的两个重载和 `GetHostAddressesAsync` 的三个重载 | 字面量由 `IPAddress` 直接处理，主机名交给 `DatagramSocket.GetEndpointPairsAsync`。服务名 `80` 仅用于生成端点，不建立连接，不发送数据报 |
| `BeginGetHostAddresses`、`EndGetHostAddresses` | 沿用框架的 Task 包装 |
| `GetHostEntry`、相关异步方法和旧的 `GetHostBy*`、`Resolve` | 无法从端点获得主机记录及别名，直接抛出 `PlatformNotSupportedException` |

只提取 `RemoteHostName` 的 IP 地址，按指定地址族筛选，保留首次出现的顺序。比较包含 IPv6 数字作用域。没有任何可用地址时抛出 `SocketException`，仅指定地址族无匹配时返回空数组。非法长度、内嵌 NUL、未指定地址和空引用按参数错误处理。`.invalid` 在本地失败，`.localhost` 只解析回环名。WinRT 的 Winsock 错误保留原错误码，访问被拒和操作超时分别映射为 `AccessDenied` 和 `TimedOut`。

异步主机名查询占用一个工作线程等待 WinRT 完成。已取消的令牌直接返回取消任务。等待期间取消会唤醒工作线程，并对已登记的 WinRT 操作调用 `IAsyncInfo.Cancel`。令牌与正常完成竞争时，完成可能先返回。空主机名走同步本机枚举，取消不能中断正在执行的系统枚举。

.NET 11 的 `Dns.ResolveAddresses` 和各类 DNS 记录方法需要查询记录与元数据。`Dns` 和 `DnsResolver` 在 Windows 上依赖 `DnsQueryEx`，SDK 10.0.26100.0 的 `um/windns.h` 仅在桌面和系统分区声明此函数及 `DnsCancelQuery`。这些记录方法在上述四种模型和 UWP 均明确抛出 `PlatformNotSupportedException`。这不影响返回 `IPAddress[]` 的正向查询。

## 复核

从仓库根目录在 Windows x64 运行。桌面检查分别构建 .NET 11 原生框架对照，以及加载实际 WinRT 适配代码的对照。只使用本机名、回环、IP 字面量和保留的 `.invalid` 名称。测试不输出本机地址和名称。

```powershell
py -3 -B evaluation/WindowsApps/Network/Forward/check.py
$out = Join-Path $env:TEMP ('WindForward-' + [guid]::NewGuid().ToString('N'))
dotnet build evaluation/WindowsApps/Network/Forward -c Release -p:LegacyApp=true --artifacts-path "$out/obj" -o "$out/bin"
dotnet $tool "$out/bin/Forward.dll" --platform windows --target x86 --windows-model store --windows-sdk 8.1 -o "$out/store81"
py -3 -B "$out/store81/windows/build.py" --kits $storeKits --clang $clang --jobs 2 --diagnostics
py -3 -B evaluation/WindowsApps/console_host.py "$out/store81" --kits $storeKits
```

`$tool` 指向本次构建的 `windaot.dll`，`$storeKits` 指向包含 Windows Kits 和历史 MSVC 的目录，`$clang` 指向 clang-cl 18。其他架构和 Phone 的导出参数见[构建说明](../../README.md)。UWP 对照改用 `-p:UwpApp=true`，只验证记录查询的拒绝。测试没有添加网络权限。设备上的外部名称解析受[应用清单和网络隔离](../README.md)约束。

## 2027-01-02 的本机验证

| 范围 | 观察结果 |
| --- | --- |
| .NET 11 x64 与 WinRT 桌面 DLL | 同步、异步、字面量、地址族、输入错误、保留域名和预取消通过。DLL 另检查查询前的原生取消和 128 次取消与完成竞争 |
| Store 8.0 x64、8.1 x86 | 未签名 AppX 通过 PE、CRT 和应用 API 清单检查。桌面入口运行应用对象，正向查询和 APM 通过，反向与记录方法均按预期拒绝 |
| Phone 8.0 x86、8.1 ARM32 | 正向查询探针生成 XAP 和 AppX，通过 `AllowList.xml` 和 `AllowList81.xml` 检查。ARM32 使用外部 win-arm 11.0.1 运行时包，未在设备执行 |
| UWP 26100 x64 | 未签名 AppX 通过相同静态检查。桌面入口运行框架正向查询及 DNS 记录拒绝测试 |

Store 8.1 x86 桌面入口正常返回 0，未显示标准输出。额外传入 `--argument=--verify-exit` 后，`console_host.py` 按预期报告子进程退出码 73。该值只在所有断言通过后返回。

四个 8.x 包的导入表均无 `ws2_32.dll`、`dnsapi.dll`。UWP 包保留 Winsock，没有导入 `dnsapi.dll`。桌面入口链接已审核的应用对象，不能检验 AppContainer、设备网络或权限。未注册、激活或安装应用包。
