# 便携 X509Chain 的离线扩展处理

[生成器](Fixtures/Program.cs)用 .NET 11 临时软件密钥创建本地根、中间 CA 和测试叶证书。只向新目录写入 23 份公开 DER，逐份重载，核对扩展 OID、关键标志、原始值和数量，并用实际签发公钥验证签名。根不安装。AIA 与 CDP 使用 `offline.invalid`，测试不下载证书或吊销信息。

[探针](Program.cs)使用 `CustomRootTrust`、`NoCheck`、禁用下载、服务器 EKU 和明确提供的中间 CA。Windows .NET 11.0.1 的 `reference` 运行通过 12 项。每次成功都核对三层路径的 DER 和空错误列表。未知根、仅客户端用途与过期叶证书必须给出对应错误，最后复用同一链对象验证正常路径。

| 样本 | 检查内容 |
| --- | --- |
| `aia`、`cdp`、`policies`、`sct`、`metadata` | 分别带有非关键 AIA、CRL 分发点、证书策略、嵌入式 SCT 或私有元数据。SCT 使用测试占位数据，仅检查离线扩展处理，不校验 CT 日志 |
| `all`、`issuer-meta` | 同一叶证书含五种扩展，另测中间 CA 同时带多种扩展 |
| `names`、`constraints`、`mapping`、`inhibit` | 中间 CA 分别携带名称约束、策略约束、策略映射或 inhibitAnyPolicy。特意标记为非关键，验证便携策略仍拒绝这些未实现的限制 |
| `microsoft`、`must-staple` | 叶证书携带 Microsoft Application Policies 或 TLS Feature 中的 status_request |
| `critical`、`duplicate` | 未识别的关键私有扩展，或同一非关键私有扩展出现两次。重复项由 ASN.1 写入器追加，随后重新签发 |
| `duplicate-policy`、`truncated-sct` | 重复的策略 OID、长度不一致的 SCT 列表 |

便携模式另外检查 12 项。上述十个限制或异常样本应返回 `false` 或抛出 `PlatformNotSupportedException`。只有 `critical` 与 `duplicate` 也允许提供程序在解析时抛出 `CryptographicException`。另外，即使证书已包含指定的策略 OID，显式要求 `CertificatePolicy` 或要求离线吊销检查仍必须抛出 `PlatformNotSupportedException`。

## 复现

在仓库根目录运行，按[应用工具链说明](../README.md)准备 `$tool`、`$pack` 和对应 SDK。

```powershell
$out = Join-Path $env:TEMP ("WindOffline-" + [guid]::NewGuid())
$src = "evaluation/WindowsApps/OfflineExtensions"
dotnet build $src -c Release -o "$out/il"
dotnet run --project "$src/Fixtures" -c Release -- "$out/il/offline"
dotnet "$out/il/OfflineExtensions.dll" reference

$common = @('--runtime-pack',$pack,'--platform','windows','--target','x64',
            '--content',"$out/il/offline",'--chain-provider','mbedtls')
dotnet $tool "$out/il/OfflineExtensions.dll" @common --windows-model uwp `
    --windows-sdk 10.0.26100.0 -o "$out/uwp"
py -3 -B "$out/uwp/windows/build.py" --diagnostics --jobs 3
py -3 -B evaluation/WindowsApps/console_host.py "$out/uwp" --argument portable

dotnet $tool "$out/il/OfflineExtensions.dll" @common --windows-model store `
    --windows-sdk 8.0 --crypto-backend portable -o "$out/store"
py -3 -B "$out/store/windows/build.py" --kits $storeKits --clang $clang --diagnostics --jobs 3
py -3 -B evaluation/WindowsApps/console_host.py "$out/store" --kits $storeKits `
    --argument portable-proof --expected-exit-code 124
```

激活参数为 `portable`，成功返回 0，预期输出 `PASS 24 offline extension checks`。`portable-proof` 仅供无包身份的 PC 控制台对照，成功码为 100 加通过项数。这里单独测试证书链，不启用托管 TLS。

## 范围与实测

[实现](../../../runtime/core/security/mbedtls/policy.cpp)仅改变 Windows 打包应用显式 Mbed TLS 的离线路径。AIA 与 CDP 仅检查外层非空序列，不访问地址。证书策略沿用 Mbed TLS 的解析并检查 OID 唯一性，不提供颁发策略匹配。嵌入式 SCT 检查封装、列表和每项长度，不验证 CT 日志。每张证书至多处理 32 个附加扩展和 32 个策略 OID。重复项、格式错误或超限均拒绝。

除明确处理的扩展外，id-ce、PKIX、Microsoft、Netscape 和嵌入式 SCT 所在分支的其他扩展仍拒绝，包含未实现的名称与策略约束、TLS Feature、预证书毒丸。仅可忽略剩余范围内库不识别的非关键扩展。规则依据 [RFC 5280 §4.2](https://www.rfc-editor.org/rfc/rfc5280.html#section-4.2)、[策略标识唯一性](https://www.rfc-editor.org/rfc/rfc5280.html#section-4.2.1.4)、[RFC 6962 §3.3](https://www.rfc-editor.org/rfc/rfc6962.html#section-3.3) 和 [TLS Feature](https://www.rfc-editor.org/rfc/rfc7633.html)。不清除验证错误，也不更改系统提供程序。

[构建与签名记录](windows.json)使用同一个 IL 和同一批 DER。Windows 11 10.0.26300.0 上，UWP、Store 8.0 和 Store 8.1 的 x86、x64 各有一份签名包，在 AppContainer 内均通过 24 项，Main 返回 0。UWP 两份和 Store 8.1 x64 进程码为 0，另三份为 1。每次均核实令牌、包身份、签名副本与卸载。ARM 与 Phone 只作交叉编译和 PE 检查。实际 TLS 对端见[联网验证](../Network/TlsWeb/README.md)。
