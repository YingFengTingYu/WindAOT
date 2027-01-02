# 8.x 便携证书检查

显式选择 `--crypto-backend portable`，不启用 TLS 或链验证。原来 `GetCertContentType` 会进入系统的 `CryptQueryObject`。现在对于 DER、单证书 PEM 和相应文件，复用与 `LoadCertificate` 相同的完整解析过程。无法识别的输入会报告错误。此方法不判定证书是否受信任，也不提供 Crypt32 的多种容器格式识别。

[样本](Fixtures.ps1)的 CN 与两个 DNS SAN 均不同，还包括邮箱、UPN 和 URI。由 PowerShell 7（.NET 9 以上）在当前进程生成一次性 RSA 密钥，只把公开证书的 DER 和无私钥的 PFX 写到新目录。不会更改系统证书库。

2027-01-02 桌面 CoreCLR 通过 14 项，含 PFX 中仅有同一公开证书的断言。四份 Store PC 桌面对照各通过 18 项，覆盖名称、SAN 优先级、五种类型化扩展、PEM 集合、内容识别、异常输入、系统存储和四种 PFX 加载入口的显式拒绝。最后五项要求 `PlatformNotSupportedException`。运行器使用 `portable-proof`，通过后返回 100 加实际断言数，避免旧 CRT 无标准输出时误判。常规激活参数为 `portable`。

[十个目标的记录](portable.json)覆盖两代 Store 的 x86、x64、ARM32 和两代 Phone 的 x86、ARM32。Store 8.0 x64、Store 8.1 x86 以及两个 Phone x86 采用官方运行时包，其余采用锁定的源码包。Store 8.1 x86 关闭 ILDiet。所有 PE 均未导入 Crypt32、BCrypt 或 NCrypt。另在[ARM32 来宾](../ArmLab/README.md#修复后复测)中运行两代 Store 包，均完成 18 项检查并返回 0。8.0 的进程码为 1，8.1 缺少进程证据。Phone 仅交叉构建。

## 复现

按[工具链说明](../README.md)设置 `$tool`、`$storeKits` 和 `$clang`。对其他目标替换 SDK、架构、运行时包和工具链。传给检查器的目录必须是本地刚生成的可信输出。

```powershell
$here = 'evaluation/WindowsApps/CertificateInfo'
$out = Join-Path $env:TEMP ('WindCert-' + [guid]::NewGuid())
dotnet build $here -c Release -o "$out/il"
& "$here/Fixtures.ps1" -OutputDirectory "$out/il/certificates"
dotnet "$out/il/CertificateInfo.dll" reference
dotnet $tool "$out/il/CertificateInfo.dll" --platform windows --windows-model store `
    --windows-sdk 8.0 --target x64 --crypto-backend portable --content "$out/il/certificates" -o "$out/app"
py -3 -B "$out/app/windows/build.py" --kits $storeKits --clang $clang --diagnostics
py -3 -B "$here/check.py" "$out/app" --kits $storeKits --out "$out/report.json"
```

检查器先复核全部包，再执行 Store PC 的无包身份对照。省略 `--kits` 只做静态检查。
