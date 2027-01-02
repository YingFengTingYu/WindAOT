# UWP、Windows Store 与 Phone 8.x 托管 HTTP 探针

构建脚本针对 Store。Phone 使用同一 DLL，将下方导出命令的模型改为 `phone80` 或 `phone81`，SDK 分别选 `8.0` 或 `8.1`，目标架构选 `x86` 或 `arm32`。用对应 Phone Kits 执行导出目录的 `windows/build.py`。Phone 8.0 检查 XAP 的 `ID_CAP_NETWORKING`，Phone 8.1 检查 AppX 的 `internetClient`。另见[三种 HTTP 传输的回环测试](../../Network/HttpBridge/README.md)。

`HttpProbe` 通过 `System.Net.Http.HttpClient` 发送请求。在仓库根目录用 PowerShell 7.2 以上版本构建。准备 .NET 11、Python 3.11 以上版本、带 Store HTTP 支持的 WindAOT、相应的旧版 SDK、VCLibs 及 Windows App Certification Kit 的 6.2 和 6.3 API 列表。下例使用已配置的 `WINDAOT_TOOL`（CLI 的 DLL 路径）、`WINDAOT_WINDOWS_KITS` 和 `WINDAOT_CLANG_CL`，也可以传 `-Tool`、`-Kits` 和 `-Clang`。

```powershell
$probe = 'evaluation/WindowsApps/Http/Managed'
& "$probe/Build.ps1" -Sdk 8.0 -Arch x64
& "$probe/Build.ps1" -Sdk 8.1 -Arch x86
py -3 -B "$probe/loopback.py" artifacts/store-http/managed/probe/HttpProbe.dll
```

ARM32 使用 `-Arch arm32 -ArmCompiler <v143 的 Hostx64/arm/cl.exe> -ArmPack <可信 win-arm 外部运行时包目录>`。默认导出目录为 `artifacts/store-http/managed/Store80-x64` 等。若要重新导出请用 `-Root` 选择新的输出根目录。仅修改已导出的原生文件后可加 `-ReuseExport` 重编。脚本传入 `--windows-internet-client`，检查清单只声明 `internetClient`，再生成带诊断的未签名开发包，保存在对应的 `build-<架构>` 下。

要单独检查导出步骤，可在上面生成托管 DLL 后执行以下命令。目标目录需为空。

```powershell
dotnet $env:WINDAOT_TOOL artifacts/store-http/managed/probe/HttpProbe.dll `
    --platform windows --windows-model store --windows-sdk 8.0 --target x64 `
    --windows-package WindAOT.Http80.x64 --windows-publisher 'CN=WindAOT Development' `
    --windows-internet-client -o artifacts/store-http/managed/export-only
```

安装后通过系统激活应用，留空参数访问 `https://example.com/`，或传入一个不含凭据的完整 HTTP(S) URL。探针先检查已取消的请求，然后验证 GET 和 HEAD 均返回成功状态和至少一个实际响应头（Date、Content-Type 或 ETag），GET 有正文，HEAD 没有正文。请选无敏感信息、无需重定向且响应不超过 1 MiB 的地址。成功时 `LocalState/windaot-stdout.txt` 包含 `PASS HttpProbe`，`windaot-result.txt` 记录入口返回值 0。失败时查看 `windaot-stderr.txt` 的阶段、异常类型和错误码。

`loopback.py` 单独在宿主 .NET 上运行，使用临时回环端口和固定二进制内容，额外检查 POST 回显、请求头和等待响应头期间的取消。它也检查服务器实际收到的请求顺序。该测试不改变系统的回环设置，不代表 AppContainer 已经通过联网检查。

## 版本与超时

直接传 URL 时沿用 15 秒和默认 `RequestVersionOrLower`。可将下列整段字符串作为一个激活参数。两个扩展模式均为每次请求设置 120 秒上限，以 `ResponseHeadersRead` 取得应答头，用 `Stopwatch` 计时，再用同一截止时间限量读取正文。记录的是从应用发送请求到取回响应头的时间，不能作为单独的 TLS 耗时。

| 参数 | 行为 |
| --- | --- |
| `extended https://example.com/` | 检查响应版本不高于请求的 1.1 |
| `higher https://example.com/` | 显式选择 `RequestVersionOrHigher`，检查响应版本至少为 1.1 |

UWP 导出使用 `--windows-model uwp --windows-sdk 10.0.26100.0`。默认传输为 Windows.Web.Http。其 Cookie 隔离需要 UniversalApiContract v2（10586），缺少时拒绝请求。加 `--min-os 10.0.20348.0` 使用 WinHTTP。三种 Windows 后端的[版本策略、代理选择和证书拒绝对照](../../Network/HttpBridge/README.md)另列。`UseProxy=false` 在 UWP 传给过滤器或 WinHTTP。Store 和 Phone 的 StreamSocket 没有强制直连开关，系统仍可自行选择代理。[微软 StreamSocket 代理说明](https://learn.microsoft.com/en-us/uwp/api/windows.networking.sockets.streamsocket#support-for-proxies)

## 本机签名激活

[构建和请求记录](windows.json)覆盖 15 个包。UWP 四种架构加一份 x64 WinHTTP，Store 两代各 x86、x64、ARM32，Phone 两代各 x86、ARM32。逐包核对 PE、CRT 和清单，联网只请求 `internetClient` 或 `ID_CAP_NETWORKING`。Windows 11 10.0.26300.0 上 14 次实际激活均核实进程包名、AppContainer 令牌、签名副本和卸载。没有修改代理、回环豁免或 TLS 信任。其余架构和 Phone 只交叉构建。

| 地址标签 | 模型和请求 | 观测结果 |
| --- | --- | --- |
| `connecttest` | 七个 x86、x64 配置，`http://www.msftconnecttest.com/connecttest.txt` | 预取消通过，GET 200、22 字节，HEAD 200、无正文，全部 Main 为 0，三次进程码为 0 |
| `example` | UWP x86、x64 及 WinHTTP x64，`higher https://example.com/` | 三次均协商 HTTP/2.0，GET 200、577 字节，HEAD 200、无正文，全部 Main 为 0，WinHTTP 进程码为 0 |
| `example`、`apple` | Store 8.0 x64 两次访问上述站点，8.1 x86 分别访问上述站点和 `higher https://captive.apple.com/hotspot-detect.html` | 四次 GET 均在响应头完成前遇到 EOF，报告 `Truncated HTTP response.`，Main 均为 1。一次进程码为 0，仍为失败 |

早期 60 秒探针在两代 Store 的 HTTPS GET 上发生取消。延长探针时限后上述四次激活到清理约 82–91 秒。连接阶段未完成或响应截断不说明系统拒绝了证书，未获得成功应答也不计为 HTTPS 通过。Windows.Web.Http 曾返回高于请求上限的 HTTP/2 应答，默认策略正确拒绝。上述 UWP 成功记录使用显式允许更高版本的策略。服务响应和时延会变化，表中数值只表示本机观测。

### Store HTTPS 定位

另在本机给临时测试副本加入计时，目标为 `https://example.com/`，显式允许更高 HTTP 版本。Store 8.0 x64 和 8.1 x86 的加密 `ConnectAsync` 分别在启动后约 81.9 秒和 81.7 秒报告成功。随后均写入 56 字节，首读即返回零字节，未读到状态行。8.1 可见的证书严重性值和错误数均为零。两次 Main 均返回 1，系统进程码分别为 1 和 0。

在 8.1 的独立诊断中，先建立明文 TCP，再调用 `UpgradeToSslAsync`。两步分别在启动后约 21.0 秒和 81.5 秒结束，证书严重性值与错误数仍为零，随后主动结束，未发送 HTTP 请求。这个分步实验不代表系统代理路径。观测未确定 EOF 的根因。生产实现未加入诊断代码，也没有降低验证要求或自动改用明文。独立的 [SslStream 联网探针](../../Network/TlsWeb/README.md)使用另一条 TLS 路径。

### 复核

[复核脚本](receipts.py)允许一份导出有多次签名回执。地址标签由运行者提供，只存标签、版本、响应头名称、状态、长度及摘要。遇到未识别的错误需先检查本地日志。脚本成功表示证据一致，具体成败见每项的 `mainResult`、`exitCode` 和 `cleanExit`。示例中的目录来自[签名测试流程](../../Signed.md)。

```powershell
py -3 -B "$probe/receipts.py" --export $uwp $store `
    --run connecttest $plain --run example $https --output "$out/requests.json"
py -3 -B "$probe/loopback.py" "$out/il/HttpProbe.dll" --versions
```

Linux x64（WSL Ubuntu 26.04，GCC 15.2，Release）上实测通过两种版本策略及回显与取消，程序 SHA-256 为 `83edb59e5f0bf642328a94e70a0bb94dfdcb1b228597a541967ed752ed4762fc`。宿主 .NET 11 对照也通过三组。可以将同一个 DLL 以 `--portable-http` 导出、用随附的 curl 构建后，运行 `python3 -B evaluation/WindowsApps/Http/Managed/loopback.py /path/to/HttpProbe --native --versions`。回环服务器使用 HTTP/1.1，逐项核对两个版本策略下的 GET 和 HEAD，再执行 POST 回显及等待取消。
