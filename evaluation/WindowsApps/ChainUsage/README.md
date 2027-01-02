# 便携 X509Chain 的应用策略

打包应用选择 `--chain-provider mbedtls` 时，[独立链](../../../internal/DnSecurity/ChainPal.cs)在 Mbed TLS 选出的路径上检查 [ApplicationPolicy](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chainpolicy.applicationpolicy)。沿用 Windows [CERT_USAGE_MATCH](https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/ns-wincrypt-cert_usage_match) 默认的 AND 逻辑。请求多个 OID 时，每项都必须由整条路径允许。没有 EKU 扩展或扩展含 `2.5.29.37.0` 时，该证书不增加用途限制。请求列表中的 `2.5.29.37.0` 本身也是一个需要匹配的 OID。

从根向下累积限制。受限证书及其下级元素记录 `NotValidForUsage`，保留过期、签名错误等原有状态。每次构建都重算，不能通过 `ExtraStore` 提升信任。仍需显式自定义根、禁用下载、`NoCheck` 和 `NoFlag`。不支持的 `CertificatePolicy`、忽略标志、吊销要求或超出当前范围的扩展会被拒绝。此处不进行 Windows 系统链的替代路径搜索，也不改变 TLS 对端策略。UWP 另有[系统链](../SystemChain/README.md)。

## 复现

[生成器](../../PortableTLS/Managed/Fixtures/Program.cs)的 `--usage` 模式只输出临时公开 DER 证书，不更改证书存储。固定根和中间证书的主体名及公钥，仅更改用途以比较状态。[探针](Program.cs)复用同一链对象，逐个检查元素和聚合状态。以下命令在仓库根目录执行，`$tool` 是已构建的 WindAOT CLI。

```powershell
$dir = Join-Path $env:TEMP ("WindUsage-" + [guid]::NewGuid().ToString("N"))
dotnet build evaluation/WindowsApps/ChainUsage -c Release -o "$dir/il"
dotnet run --project evaluation/PortableTLS/Managed/Fixtures -c Release -- "$dir/il/usage" --usage
dotnet "$dir/il/ChainUsage.dll" system
dotnet $tool "$dir/il/ChainUsage.dll" --platform windows --windows-model uwp --target x64 `
  --windows-sdk 10.0.26100.0 --content "$dir/il/usage" --chain-provider mbedtls -o "$dir/app"
py -3 -B "$dir/app/windows/build.py" --jobs 3 --diagnostics
py -3 -B evaluation/WindowsApps/Security/check.py --usage --controls --out "$dir/usage.json" "$dir/app"
```

8.x 追加 `--crypto-backend portable` 并指定正确的[应用模型、SDK、工具链](../README.md)。用 `--kits` 为 Store 的桌面对照传入历史工具链根目录。可以一次传入多个导出目录，先复核所有 PE、后端配置、AppX 或 XAP 及证书载荷，再执行可信的 PC 对象。Store 的 `portable-proof` 参数只供桌面对照使用。包内激活参数为 `portable`。

Windows .NET 11 对照通过 16 项，涵盖服务器、客户端和私有 OID，多项交集，缺少 EKU、任意用途、逐层限制、重置及同时过期和用途错误。便携链另要求拒绝忽略用途、额外证书策略、离线吊销和畸形 OID，共 20 项。TLS 在本探针中保持禁用。

## 结果

[独立链的 14 份静态核验和 6 份桌面对照](usage.json)记录每个目标的托管输入、PE、包和后端。UWP x86、Store 8.1 x86 关闭 ILDiet。Store 8.1 的 CRT 可能不输出重定向文本，两个 Store 版本的桌面入口都要求返回 120，即 100 加通过的断言数。

| 目标 | x86 / x64 / ARM32 / ARM64 的导入数 | 桌面对照 |
| --- | --- | --- |
| UWP | 218 / 223 / 218 / 222 | x86、x64 各 20 项 |
| Store 8.0 | 225 / 225 / 217 / 无 | x86、x64 各 20 项 |
| Store 8.1 | 220 / 221 / 216 / 无 | x86、x64 各 20 项 |
| Phone 8.0 Native | 225 / 无 / 217 / 无 | 仅交叉编译 |
| Phone 8.1 WinRT | 218 / 无 / 214 / 无 | 仅交叉编译 |

另用 [AppSecurity](../Security/README.md) 验证便携 TLS 与链同时启用的情况。[联合记录](combined.json)中，UWP x64 桌面对照通过 84 项，Store 8.0 x64 通过 101 项。六个独立链包和两个联合包在[本机签名激活](../Signed.md)后也完成相同断言，八个进程码均为 1。UWP 和两代 Store 的 ARM32 独立链包均完成 20 项，联合包另见 [ARM32 来宾](../ArmLab/README.md#修复后复测)记录的 UWP 超时和 Store 退出码。

[离线扩展与错误路径](../OfflineExtensions/README.md)另测未识别扩展、证书策略、SCT、未实现的约束和链对象复用。[联网测试](../Network/TlsWeb/README.md)验证六个签名 PC 包的真实公有证书链。
