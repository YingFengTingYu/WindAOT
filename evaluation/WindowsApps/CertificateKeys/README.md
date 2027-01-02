# 8.x 证书与私钥关联

[探针](Program.cs)在内存中用同一把临时 RSA 密钥签发两张证书。一张省略公钥算法参数，另一张包含 DER `NULL`。Windows .NET 11 的 `GetKeyAlgorithmParameters()` 分别返回 `null` 和 `05 00`。两者的公钥值相同，但 `RSA.ExportSubjectPublicKeyInfo()` 总会写入 `NULL`，逐字节比较整个结构会误拒第一张证书。

在 8.x 显式选择 `--crypto-backend portable` 时，[证书适配器](../../../internal/DnSecurity/AppCertificate.cs)检查 RSA 算法及参数，再比对 PKCS#1 公钥。EC 仍比对包含曲线参数的完整公钥信息。测试检查两种 RSA 证书及 P-256 证书，要求拒绝另一把密钥、保留原始 DER、仅在副本上关联私钥，并用原证书公钥验签。测试不读取证书库，不写出密钥，也不判定证书是否受信任。

在仓库根目录运行以下命令。Windows .NET 11 参考运行通过 11 项检查。

```powershell
$out = Join-Path $env:TEMP ("WindCertKeys-" + [guid]::NewGuid())
dotnet build evaluation/WindowsApps/CertificateKeys -c Release -o "$out/il"
dotnet "$out/il/CertificateKeys.dll" reference
```

按[密钥探针](../CryptoKeys/README.md)设置工具链路径。Store PC 控制台对照使用 `portable-proof`，成功返回 100 加实际通过的检查数。常规参数 `portable` 成功返回 0。

```powershell
dotnet $tool "$out/il/CertificateKeys.dll" --runtime-pack $pack --platform windows --windows-model store `
    --windows-sdk 8.0 --target x64 --crypto-backend portable -o "$out/app"
py -3 -B "$out/app/windows/build.py" --diagnostics --jobs 3 --kits $storeKits --clang $clang
py -3 -B evaluation/WindowsApps/console_host.py "$out/app" --kits $storeKits `
    --argument portable-proof --expected-exit-code 111
```

## 结果

[十份 PE、包和四份激活记录](windows.json)涵盖 Store 8.0/8.1 各 x86、x64、ARM32 和 Phone 8.0/8.1 各 x86、ARM32。所有目标都通过相应 SDK/API 导入检查，无 BCrypt、NCrypt、Crypt32 导入。Store 8.1 x86 关闭 ILDiet 并使用锁定源码包，另外五份 x86/x64 使用官方包，ARM32 使用锁定源码包。

在 Windows 11 上[签名激活](../Signed.md)两代 Store 的四份 x86/x64 包。每份均取得相符的进程包名、11 项断言、`Main=0` 和卸载记录。进程码均为 1。ARM32 与 Phone 在本专项中仅交叉编译。使用 `evidence.py` 向 `--export` 传入全部导出目录，向 `--activation` 传入四份激活目录，复核签名副本和 PE 对应关系。
