# Windows Store 与 Phone 8.x 托管 HTTP 探针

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
