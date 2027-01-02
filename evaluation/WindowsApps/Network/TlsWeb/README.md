# TcpClient 和 SslStream 的 HTTPS 对照

[探针](Program.cs)只接受一个固定参数。每次运行连接一台服务器的 443 端口，发送一条 HEAD 请求。连接、握手、写入与读取共用 45 秒期限。

| 参数 | 目标 | TLS |
| --- | --- | --- |
| `example12`、`example13` | `example.com/` | 1.2、1.3 |
| `apple12`、`apple13` | `captive.apple.com/hotspot-detect.html` | 1.2、1.3 |

[提取脚本](roots.py)按 SHA-256 从[仓库 CA 包](../../../../third_party/cacert/cacert.pem)选出两张公有根，客户端重新核对所选根的摘要。每次握手只信任该站对应的一张根，使用 `CustomRootTrust`、`NoCheck` 并禁用证书下载。保留主机名和证书链验证，不安装证书。根轮换或服务器缺少必要的中间证书可能使测试失败。

从仓库根目录执行。最后两行会分别向对应的外部站点发送一次请求。

```powershell
$p = 'evaluation/WindowsApps/Network/TlsWeb'
$out = Join-Path $env:TEMP ('WindTlsWeb-' + [guid]::NewGuid().ToString('N'))
dotnet build $p -c Release --artifacts-path "$out/obj" -o "$out/bin" -p:NuGetAudit=false
py -3 -B "$p/roots.py" "$out/bin/tls-web"
dotnet exec --fx-version 11.0.1 "$out/bin/TlsWeb.dll" example12
dotnet exec --fx-version 11.0.1 "$out/bin/TlsWeb.dll" apple13
```

打包诊断使用 `TlsWeb.dll`，导出时添加 `--content "$out/bin/tls-web" --windows-internet-client --tls-provider mbedtls`。构建时启用 `--diagnostics`。参考[应用网络测试](../TlsTcp/README.md)选择目标的运行时包和加密提供程序。

在 Windows x64 官方 CoreCLR 11.0.1 上，`example12` 和 `apple13` 均通过，退出码为 0。两次均验证加密认证状态、所选 TLS 版本、非空对端证书、ALPN `http/1.1`、HTTP/1.1 200 和非空 Date 或 Content-Type。客户端最多读取 16 KiB 的响应头，不输出响应内容。错误参数返回 2，缺失或错误的根证书在联网前返回 1。这里的桌面结果不代表应用包激活或其他站点与协议组合的结果。

## 真实 AppContainer 联网

[构建和两组激活记录](windows.json)使用同一份探针 IL 和仓库内两张公开根。UWP 保留平台密钥接口，Store 8.x 另加 `--crypto-backend portable`。启用 `--tls-provider mbedtls`，只申请 `internetClient`。每个 PC 包依次以 `example12` 和 `apple13` 激活，分别发出一条 HEAD，不使用会话恢复、验证回调或回环豁免。每次均按[签名包流程](../../Signed.md)复核原包与签名副本、运行进程身份、AppContainer 令牌、标准输出、空标准错误、托管返回值和卸载。

| 模型 | x86 进程码，依次为 TLS 1.2、1.3 | x64 进程码，依次为 TLS 1.2、1.3 |
| --- | --- | --- |
| UWP | 0、1 | 1、0 |
| Store 8.0 | 0、1 | 0、1 |
| Store 8.1 | 1、0 | 0、0 |

Windows 11 10.0.26300.0 上的 12 次激活均通过 TCP、认证、ALPN 及 HTTP/1.1 200 检查，Main 均返回 0。只有 7 次记录到进程正常退出。UWP ARM32、ARM64 和两代 Store ARM32 仅交叉编译。初次 Store 8.0 连接到两站点时，便携策略拒绝了对端的非关键扩展。[离线扩展测试](../../OfflineExtensions/README.md)覆盖了适配后仍须拒绝的情形。本测试手写 HTTP/1.1 请求，系统 `HttpClient` 的独立结果见[托管 HTTP 探针](../../Http/Managed/README.md)。

## Phone 默认 Winsock 路径

在上述导出参数中改用 `--windows-model phone80 --windows-sdk 8.0` 或 `--windows-model phone81 --windows-sdk 8.1`，两者搭配 `--crypto-backend portable`，架构选择 x86、ARM32。[四份包](phone-winsock.json)都通过链接、目标架构和 PublicAPI 检查，未部署。

`SocketAsyncEventArgs` 的可达实现会保留 `StartThreadpoolIo` 和 `SetFileCompletionNotificationModes`。[SDK 矩阵](../../Capabilities/sdk.json)中，这两个入口在两代 Phone 的两个架构均缺少应用分区声明、导入和 PublicAPI 支持。修复前这四次导出都因两个外部符号缺失而无法链接。修复后逐项核对生成的框架方法均抛出 `PlatformNotSupportedException`，没有引入这两个 PE 导入。异步绑定也可能先遇到已有的线程池 I/O 拒绝。默认 Winsock 的同步 UDP 仍使用系统 `sendto` 和 `recvfrom`。这些包只能证明不支持的调用有明确的失败路径，不计作真实 TLS 联网成功。

## Phone 显式 StreamSocket

在相同 Phone 参数上加 `--windows-socket-provider streamsocket` 可让 `TcpClient` 和 `NetworkStream` 复用[出站 TCP 适配](../Tcp/README.md)。用 `py -3 -B evaluation/WindowsApps/Network/TlsWeb/check_phone.py --winsock <默认导出目录列表> --streamsocket <显式导出目录列表> --out <结果文件>` 对照两组包。每个目录列表由空格分开的多个路径组成。

[四个显式包](phone-streamsocket.json)与[四个默认包](phone-winsock.json)使用同一份 `TlsWeb.dll`，分别检查两代 Phone SDK 的 x86 和 ARM32。显式包中核对了创建、连接、收发、租约、取消、关闭及释放调用，内联的 `SafeHandle.ReleaseHandle` 同样检查。显式包均没有 `ws2_32.dll` 或被禁止的线程池 I/O 导入。四对包仅做静态验证，未在 Phone 上联网。

Phone 8.0 x86 显式 `winsock` 和省略选项的导出具有相同的 `pinvoke-symbols.txt` 摘要。CLI 拒绝把该选项用于桌面、UWP、Store，拒绝未知值和重复指定。另用 [MSBuild 测试](../../../DeploymentBuild/Check.ps1)核对两种取值、联网能力和非法参数。
