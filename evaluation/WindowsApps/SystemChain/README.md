# UWP 的 Windows 系统证书链

[探针](SystemChainEntry.cs)使用公开的 `X509Chain.Build`，显式选择 `--chain-provider system`，保留禁用的 `SslStream` 后端。链和 TLS 的提供程序分别从导出记录复核。测试不建立 TLS 连接，不向系统证书存储写入证书，也不修改信任或撤销策略。所有证书来自隔离测试目录。自定义根、额外证书和例外标志仅设置在当前托管策略实例上。

## 验证范围

- 复用 [PortableTLS 的系统链用例](../../PortableTLS/Managed/Probe/Program.cs)，包含 RSA 和 ECDSA 叶证书、中间证书、顺序与 DER、重置、错误根、损坏签名、过期时间、非 CA 签发者等 18 项。
- 新增 10 项。系统信任拒绝随机生成的未知签发者，`ExtraStore` 可补全路径但不能授予信任。服务器和客户端 EKU 分别校验。启用当前链的用途或时间例外后，仍需保留原始状态。撤销检查只针对无吊销信息的测试叶证书，要求离线模式报告 `RevocationStatusUnknown`。所有策略均禁止下载缺失证书。
- [结果](system.json)包含同一份 IL 的 CoreCLR 基线和 UWP x86、x64 的[桌面入口对照](../console_host.py)。对照复用应用的编译产物。核对每条断言的输出和顺序，三个进程均须返回 0。ARM 只交叉构建和静态核验。没有激活 AppX，未验证 AppContainer 的证书存储权限、真实受信任站点、在线撤销或旧版 Windows 的运行行为。

## 应用分区和 ABI

[检查脚本](check.py)从最终 PE 收集 Crypt32 和 CNG 导入。它沿用 [SDK 探针](../Capabilities/sdk.py)的 `H`、`L`、`A` 计数规则，并要求每个导入的 DLL 与导出名在同一份 `WindowsApp.lib` 中成对匹配。UWP x86 和 x64 另核对各自的 WACK 清单，ARM 的 `?` 代表没有对应清单。SDK 10.0.26100.0 的 x86、x64、ARM64 和 10.0.22621.0 的 ARM32 均独立打包并检查 SDK 声明、库和结构体布局。

本次 PE 中 `crypt32.dll` 的 14 个入口和 `ncrypt.dll` 的 4 个入口都通过了检查，包括链引擎的创建和释放，以及构建链和验证策略的入口。SDK 10.0.26100.0 的 `um/wincrypt.h` 第 18661 行开始的应用分区包含 `CertCreateCertificateChainEngine`、`CertFreeCertificateChainEngine` 与 `CertGetCertificateChain`，第 20361 行开始的应用分区包含 `CertVerifyCertificateChainPolicy`。[微软链引擎文档](https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/nf-wincrypt-certcreatecertificatechainengine)和[链策略文档](https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/nf-wincrypt-certverifycertificatechainpolicy)

负对照 `CryptAcquireContextW` 在 x86、x64 为 `-LA`。它出现在库和清单中，应用分区没有声明。检查脚本拒绝任何导入该入口、桌面身份模拟入口或 SSPI 库的结果。出现 NCrypt 导入只说明框架保留了相应处理逻辑，测试不使用持久化密钥容器。

[框架实现](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/ChainPal.Windows.BuildChain.cs)向系统传入带 `cbSize` 的结构。脚本分别从每个项目提取生成的 C++ 声明，用该目标的编译器核对实际使用字段的大小和偏移。[链引擎配置](https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/ns-wincrypt-cert_chain_engine_config)的托管布局到 `hExclusiveTrustedPeople` 为止，长度等于 SDK 中 `dwExclusiveFlags` 的偏移。[链参数](https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/ns-wincrypt-cert_chain_para)只核对到 `pftCacheResync`，不对未使用的强签名参数或扩展字段作兼容性结论。

## 复现

在仓库根目录执行 PowerShell 7。按[工具链说明](../README.md)配置 `$tool` 和 `$pack`。ARM32 构建所需的 `$armVc`、`$armSdk`、`$armLib` 见 [SDK 检查说明](../../../docs/WINDOWS-APP-BCL.md#复现-sdk-检查)，`$armVclibs` 指向匹配的签名框架包 `Microsoft.VCLibs.arm.14.00.appx`。只复测 PC 可省略两个 ARM 目标和对应的参数。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))).FullName
$dir = 'evaluation/WindowsApps/SystemChain'
$il = "$work/il/SystemChain.dll"
$sdk = "${env:ProgramFiles(x86)}/Windows Kits/10"
dotnet build "$dir/SystemChain.csproj" -c Release --artifacts-path "$work/obj" -o "$work/il"
dotnet build evaluation/PortableTLS/Managed/Fixtures/Fixtures.csproj -c Release `
    --artifacts-path "$work/generator-obj" -o "$work/generator"
dotnet "$work/generator/Fixtures.dll" "$work/identities"
$fixtures = (New-Item -ItemType Directory -Path "$work/il/fixtures").FullName
Get-ChildItem -LiteralPath "$work/identities" -File -Filter '*.der' | Copy-Item -Destination $fixtures
foreach ($arch in 'x64','arm64','x86','arm32') {
    $root = $sdk
    $version = '10.0.26100.0'
    $extra = @()
    if ($arch -eq 'arm32') {
        $root = $armSdk
        $version = '10.0.22621.0'
        $extra = @('--sdk-root', $armSdk, '--sdk-lib-root', $armLib, '--vc-tools', $armVc,
                   '--vclibs', $armVclibs)
    }
    $export = "$work/export-$arch"
    dotnet $tool $il --platform windows --windows-model uwp --target $arch --windows-sdk $version `
        --winmd "$root/UnionMetadata/$version/Windows.winmd" --runtime-pack $pack --compact-console `
        --chain-provider system --windows-package WindAOT.SystemChain --content $fixtures -o $export
    py -3 -B "$export/windows/build.py" --diagnostics --jobs 3 @extra
}
py -3 -B "$dir/check.py" --il $il --out "$work/system.json" `
    --arm-vc $armVc --arm-sdk-root $armSdk --arm-sdk-lib-root $armLib `
    "$work/export-x64" "$work/export-arm64" "$work/export-x86" "$work/export-arm32"
```

通用生成器还会在临时 `identities` 目录产生测试私钥。仅将公开 DER 文件放入 `fixtures`，不要将 `identities` 打包。检查脚本只用于本地可信构建。
