# SslStream 零长度读取

[探针](Program.cs)复用 [AppSecurity](../Security/README.md) 的证书、密钥加载和认证选项。两个真实的 `SslStream` 通过内存队列传输 TLS 1.2 和 TLS 1.3 记录。客户端使用显式测试根并关闭证书下载。无需套接字或网络权限，也不安装测试根。

每种协议跑四个场景。前两种分别让底层流的空读立即返回或等待输入。测试在队列报告等待后才发送首字节，确认不完整的记录不会使空读完成。取消等待后补齐该记录，同时送入下一条记录，检查原文、顺序、并发读拒绝、同步和异步空读、空闲时取消和正常关闭。已有明文或已确认 EOF 时，预取消令牌不阻止空读返回 0。每组有 30 秒超时，断言不依赖固定延时。

另两种场景检查未发送 `close_notify` 的传输结束。在完整记录之间，Windows .NET 11 参考运行返回 0，便携实现按[既有策略](../../../docs/MANAGED-TLS.md#支持的策略)要求 `IOException` 且会话失效。在不完整的记录中两者都应抛出 `IOException`。

## 复现

从仓库根目录运行。使用新的临时目录，已有该组 [Fixtures](../../PortableTLS/Managed/Fixtures/Program.cs) 样本时可跳过生成。只复制测试所需的三个文件。样本和测试包内含一次性私钥，测试后清理，勿分发。

```powershell
$out = Join-Path $env:TEMP ("WindTlsRead-" + [guid]::NewGuid())
$fixtures = "$out/il/tls-fixtures"
dotnet build evaluation/WindowsApps/TlsReadiness -c Release -o "$out/il"
dotnet run --project evaluation/PortableTLS/Managed/Fixtures -c Release -- "$out/generated"
New-Item -ItemType Directory -Path $fixtures
foreach ($file in 'root.der','rsa-direct.der','rsa.pk8') {
    Copy-Item -LiteralPath "$out/generated/$file" -Destination $fixtures
}
dotnet "$out/il/TlsReadiness.dll" reference
```

Windows .NET 11.0.1 参考运行通过 86 项，另连续复跑 12 次通过。Schannel 按共享测试逻辑使用临时用户密钥容器，释放证书时移除。以下命令使用[应用工具链](../README.md)和显式 Mbed TLS 后端，供独立复核。

```powershell
$common = @('--runtime-pack',$pack,'--platform','windows','--target','x64',
            '--content',$fixtures,'--tls-provider','mbedtls')
dotnet $tool "$out/il/TlsReadiness.dll" @common --windows-model uwp `
    --windows-sdk 10.0.26100.0 -o "$out/uwp"
py -3 -B "$out/uwp/windows/build.py" --diagnostics --jobs 3
py -3 -B evaluation/WindowsApps/console_host.py "$out/uwp" --argument portable

dotnet $tool "$out/il/TlsReadiness.dll" @common --windows-model store `
    --windows-sdk 8.0 --crypto-backend portable -o "$out/store"
py -3 -B "$out/store/windows/build.py" --kits $storeKits --clang $clang --diagnostics --jobs 3
py -3 -B evaluation/WindowsApps/console_host.py "$out/store" --kits $storeKits `
    --argument portable-proof --expected-exit-code 186
```

控制台对照不带包身份。用[系统激活](../Activate.ps1)时传 `-Arguments portable`，检查 `windaot-result.txt` 中的结果 0 和标准输出 `PASS 86 TLS readiness checks`。`portable-proof` 仅供控制台验证，成功返回 100 加通过项数。

## 重入、释放和链接令牌

[独立项目](Reentry/Program.cs)复用相同样本和传输，Windows .NET 11.0.1 通过另 16 项检查。先用空读缓存 `ABCD`，再在调用方的 `MemoryManager<byte>.GetSpan()` 中尝试嵌套读取，要求抛出 `NotSupportedException`，外层读取仍按顺序取得四个字节。另检查普通读写获取缓冲区时释放流，以及底层使用链接令牌时，调用方取消等待后能继续接收新消息。

```powershell
dotnet build evaluation/WindowsApps/TlsReadiness/Reentry -c Release -o "$out/reentry"
Copy-Item -LiteralPath $fixtures -Destination "$out/reentry/tls-fixtures" -Recurse
dotnet "$out/reentry/TlsReentry.dll" reference
```

打包时改用 `TlsReentry.dll` 和新的导出目录，保留相同的 `--content` 及后端参数。激活参数仍为 `portable`。控制台 `portable-proof` 的预期退出码为 116，标准输出为 `PASS 16 TLS reentry checks`。

## 打包验证

[17 个包的静态检查和 9 次签名激活](windows.json)均使用 Mbed TLS。UWP 保留平台密钥接口，Store 和 Phone 显式指定 `--crypto-backend portable`。核对了输入程序集、包内三个样本和目标 API 导入。下表中的进程退出码顺序与 CPU 一致。Windows 11 10.0.26300.0 上逐次核实了进程包名、AppContainer 令牌、完整断言输出、`Main=0` 和卸载。退出码 1 的记录保留 `cleanExit=false`。

| 探针 | 包 | CPU | 每包通过项 | 进程退出码 |
| --- | --- | --- | ---: | --- |
| TlsReadiness | UWP | x86、x64 | 86 | 0、1 |
| TlsReadiness | Store 8.0 | x86、x64 | 86 | 1、1 |
| TlsReadiness | Store 8.1 | x86、x64 | 86 | 0、1 |
| TlsReentry | UWP、Store 8.0、Store 8.1 | 分别为 x64、x86、x64 | 16 | 1、1、1 |

其余八个 TlsReadiness 包仅交叉构建，覆盖 UWP ARM32、ARM64，Store 两代 ARM32 和 Phone 两代 x86、ARM32。此次未在原版 Windows 8.x、Windows RT 或手机上运行。
