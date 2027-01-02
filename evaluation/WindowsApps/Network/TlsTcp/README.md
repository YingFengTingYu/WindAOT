# 通过 TcpClient 验证 SslStream

[客户端](Program.cs) 把 `TcpClient.GetStream()` 直接传给 `SslStream`。测试连接 `127.0.0.1`，证书校验使用独立的目标名 `server.example.test`，不会把它交给 DNS。[本机服务](check.py) 校验 SNI、TLS 版本和 33,001 字节的请求，再回发相同内容。两端都要求 ALPN 选择客户端列表的第二项 `wind-echo/1`。两次会话分别使用同步 TLS 1.2、异步 TLS 1.3，服务端在收到关闭通知后记录版本。

测试脚本调用仓库的[证书生成器](../../../PortableTLS/Managed/Fixtures/Program.cs)。客户端只接收测试根的公开 DER 数据，在单次会话的自定义根策略内校验证书。服务端的临时密钥留在测试目录，测试后随目录删除，没有安装根证书或改动系统信任策略。证书拒绝用例见[安全测试](../../Security/README.md)。

## 运行

从仓库根目录执行。第一条运行桌面 .NET 11 对照。后续命令把[已审核的应用对象](../../console_host.py)重新链接到测试入口，不注册或启动 AppX。需要为测试工具配置历史 SDK、clang-cl 18 和锁定的 .NET 11 运行时包。下例中 `$pack` 为源码构建的 IL 实现包。

```powershell
py -3 -B evaluation/WindowsApps/Network/TlsTcp/check.py
$out = Join-Path $env:TEMP ('WindTlsTcp-' + [guid]::NewGuid().ToString('N'))
dotnet build evaluation/WindowsApps/Network/TlsTcp -c Release --artifacts-path "$out/obj" -o "$out/bin"
$common = @("$out/bin/TlsTcp.dll", '--platform', 'windows', '--target', 'x64', '--runtime-pack', $pack, '--tls-provider', 'mbedtls')
dotnet $tool @common --windows-model store --windows-sdk 8.0 --crypto-backend portable -o "$out/store80"
py -3 -B "$out/store80/windows/build.py" --kits $storeKits --clang $clang --jobs 2 --diagnostics
py -3 -B evaluation/WindowsApps/Network/TlsTcp/check.py --export "$out/store80" --kits $storeKits
dotnet $tool @common --windows-model uwp --windows-sdk 10.0.26100.0 -o "$out/uwp"
py -3 -B "$out/uwp/windows/build.py" --jobs 2 --diagnostics
py -3 -B evaluation/WindowsApps/Network/TlsTcp/check.py --export "$out/uwp"
```

2027-01-02，Windows x64 桌面 .NET 11 对照、Store 8.0 x64 和 UWP 26100 x64 的桌面入口均验证了两次完整往返。两个 AppX 通过相应的应用 API 清单、PE 和 CRT 检查，并显式选用 Mbed TLS。[两份 ALPN 记录](alpn.json)分别使用官方 UWP 实现包（导出时省略 `--runtime-pack $pack`）及 Store 的源码实现包，版本均为 win-x64 11.0.1。在 `check.py --export` 命令后追加 `--out result.json` 可保存单个目标的记录。Store 使用[出站 StreamSocket](../Tcp/README.md)，UWP 使用框架的 Winsock。两个桌面入口都在校验全部字节并发送 TLS 关闭通知后返回标记 73。该检查没有测试 AppContainer 网络权限、设备激活或外部主机。
