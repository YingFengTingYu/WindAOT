# Windows 应用包的密码原语探针

[Program.cs](Program.cs) 只使用 .NET 公共 API。无命令行参数。断言失败会抛异常。通过时依次输出各组检查结果并正常返回。

8.x 的可选 Mbed TLS 提供程序还支持 [RSA 和 ECDsa 密钥、编码与签名](../CryptoKeys/README.md)，均通过原版框架的工厂和编码路径。仅启用密码原语或密钥不会改变 `SslStream` 和 `X509Chain` 的默认禁用状态。

| 目标 | 托管构建选项 | 覆盖范围 |
| --- | --- | --- |
| UWP 系统 BCrypt | 默认 | 全量。仅在系统报告支持时检查 SHA3-256 和 HMAC-SHA3-256 |
| Store 8.x、Phone 8.1 的 WinRT | `-p:SystemSubset=true` | 系统随机数、SHA-256 和 HMAC-SHA256 的分段及复用、AES ECB/CBC/GCM/CCM、PBKDF2-SHA256 |
| Phone 8.0 Native 系统 CRT | `-p:RandomOnly=true` | 37 字节随机数及非整字尾部 |
| 8.x 的可选 Mbed TLS | 默认 | WinRT 探针的所有断言，另测哈希快照、HMAC 克隆、AES CFB8/128 及 SHA3 |

已知答案包括 RFC 4231 用例 1、NIST SP 800-38A 和 AES-GCM 全零测试向量。CBC 检查跨块原位解密和 IV 更新。认证加密检查错误标签、空消息以及失败时清空输出。随机数断言仅检查调用和输出，不能评估熵质量。

## 旧版 WinRT 的空输入

Windows 10 ARM32 构建 15035 的原生对照中，`CreateFromByteArray(0, …)` 返回 `S_OK` 和空指针，影响 Store 8.0 的空消息 HMAC 以及两代 Store 的空消息 CCM。改为通过目标 [WinMD](../Capabilities/sdk.json) 中的 `IBufferFactory.Create(0)` 构造有效的零长度输入。直接调用系统 WinRT 的同机对照确认 HMAC 签名有 32 字节，GCM、CCM 的标签有 16 字节，错误标签均返回 `0x80070017`。空消息仍需验证标签。

2027-01-02 的[修复后八份 PE 记录](empty.json)覆盖两代 Store 的三个架构和 Phone 8.1 的两个架构。四个 Store x86/x64 桌面对照均退出 0，8.1 无重定向输出。宿主 x64 三个原生后端还用 Python 的 HMAC 结果逐项核对空密钥、空消息和重置后的状态。[ARM32 包内复测](../ArmLab/README.md#修复后复测)的两代 Store 系统密码库和各 8 项上游用例均通过，四份包的入口和进程码均为 0。

## 本机复现

需要 Windows x64、带 x64 C++ 工具和 Store 库的 Visual Studio、Windows SDK、Python 3.11 以上。以下命令从仓库根目录执行，不注册应用包。

```powershell
py -B evaluation/WindowsApps/Crypto/check.py --sdk 10.0.26100.0
```

[check.py](check.py) 用当前 SDK 编译并直接调用 8.0 WinRT、8.1 WinRT、Mbed TLS 三组适配器。在测试进程内用 Python 标准库交叉检查 MD5、SHA1、SHA2 及其 HMAC，包括空密钥和长密钥。Mbed TLS 还检查 SHA3-256/384/512 及其 HMAC。检查包含短缓冲区、失败后输出字节数、无效迭代次数和错误认证标签。WinRT 检查还要求不支持的哈希克隆保留原状态。宿主 Mbed TLS 使用仓库原始配置，链接本机的 `bcrypt.lib` 用于库自身的熵函数。单测的 `windaot_BCryptGenRandom` 分别使用本机 WinRT 和 CRT。

下面的旧版应用包测试还需 .NET 11、CMake、Ninja、相应的 SDK 和一份锁定的运行时包。设置 `$pack`、`$storeKits`、`$phoneKits` 为相应目录，`$clang` 为 clang-cl.exe 路径。分离安装的 Phone 工具可能需要把 VC11 主机运行库目录加入当前进程的 PATH。

```powershell
$out = Join-Path $env:TEMP ('WindCrypto-' + [guid]::NewGuid().ToString('N'))
dotnet build src/WindAOT -c Release -o "$out/tool"
dotnet build evaluation/WindowsApps/Crypto -c Release -p:SystemSubset=true -o "$out/subset"
dotnet build evaluation/WindowsApps/Crypto -c Release -p:RandomOnly=true -o "$out/random"
dotnet build evaluation/WindowsApps/Crypto -c Release -o "$out/full"
dotnet "$out/full/Crypto.dll"

dotnet "$out/tool/windaot.dll" "$out/random/Crypto.dll" --runtime-pack $pack `
    --platform windows --windows-model phone80 --windows-sdk 8.0 --target x86 `
    --windows-package WindAOT.Crypto.Test.wp80 -o "$out/wp80"
py -B "$out/wp80/windows/build.py" --diagnostics --jobs 3 --kits $phoneKits --clang $clang

foreach ($variant in 'subset', 'full') {
    $backend = if ($variant -eq 'full') { 'portable' } else { 'auto' }
    dotnet "$out/tool/windaot.dll" "$out/$variant/Crypto.dll" --runtime-pack $pack `
        --platform windows --windows-model store --windows-sdk 8.0 --target x64 `
        --windows-package "WindAOT.Crypto.Test.$variant" --crypto-backend $backend -o "$out/store-$variant"
    py -B "$out/store-$variant/windows/build.py" --diagnostics --jobs 3 --kits $storeKits --clang $clang
    py -B evaluation/WindowsApps/console_host.py "$out/store-$variant" --kits $storeKits
}
```

[控制台宿主](../console_host.py) 核对包和可执行文件后重链接同一次构建的对象文件。只传入自己生成的可信导出。Mbed TLS 全量探针应输出 `SHA3-256 and HMAC-SHA3-256 passed`。更换为 `--windows-sdk 8.1` 可测试 8.1 分支。

## SDK 边界与证据

- Store 8.0 的 `IMacAlgorithmProvider` 只提供 `CreateKey`。该路径暂存消息，完成时调用 `CryptographicEngine.Sign`，内存用量随消息长度增长。Store 8.1 及 Phone 8.1 使用 `IMacAlgorithmProvider2.CreateHash`。WinRT 不提供增量哈希克隆，AES-GCM/CCM 适配只接受 16 字节标签。其余标签长度及 CFB 可选用 Mbed TLS。
- Phone 8.0 Native 的 `Windows.winmd` 不含 `Windows.Security.Cryptography`。Marketplace 的 `AllowList.xml` 只在 `RestrictedAPI` 中列出 `BCryptGenRandom`，而 `PublicAPI` 允许系统 `msvcr110.dll`。WP80 的 x86 和 ARM 导入库均包含 `rand_s`。调用失败不会回退到普通伪随机数。
- [应用包构建步骤](../README.md) 可使用上述 `Crypto.dll`。核对输出 `package.json` 的 `image.imports`。8.x 不应出现直接 `bcrypt.dll` 导入，UWP 保留系统 BCrypt。控制台测试不验证 AppContainer、旧版系统行为或真机 ABI。设备执行和包认证需单独记录。

## 2027-01-02 本机检查

Windows 11 x64 上，.NET 11.0.1 的三种托管探针和 `check.py` 的三组原生适配器均通过。Store 8.0 x64 的 WinRT 探针通过 AppX 静态检查和控制台测试。Phone 8.0 x86 的随机数探针通过 XAP 静态检查，导入 `msvcr110.dll!rand_s`。两者均无直接 `bcrypt.dll` 导入。UWP x64 全量探针使用 SDK 10.0.26100.0、v145 和最低版本 10.0.19041.0 生成未签名的 AppX。其 PE 中的 17 个 BCrypt 导入通过 `SupportedAPIs-x64.xml` 审核。

另外，Store 8.0/8.1 的 x86、x64、ARM32 和 Phone 8.0/8.1 的 x86、ARM32 共 10 组工具链，分别编译了 `LegacyRandom.cpp` 及系统和 Mbed TLS 两种配置下的 `LegacyHash.cpp`。这 30 次检查只证明目标头文件与适配器能编译。本次未激活任何 AppX 或 XAP。

显式 `--crypto-backend portable` 的六份完整包都记录了 `provider=mbedtls`、`chainPal=disabled`、`sslStreamPal=disabled`、`nativeTls=disabled`，没有导入 BCrypt、NCrypt 或 Crypt32。ARM32 使用 v143 前端和历史 VC11/12 CRT。x86、x64 使用 clang-cl 和对应历史 SDK。

| SDK | CPU | 导入数 | 应用 API 检查 | 无包身份的控制台 |
| --- | --- | ---: | --- | --- |
| Store 8.0 | x86 | 209 | WACK 6.2 | 全部断言通过 |
| Store 8.0 | x64 | 209 | WACK 6.2 | 全部断言通过 |
| Store 8.0 | ARM32 | 198 | WACK 6.2 | 未运行 |
| Store 8.1 | x64 | 204 | WACK 6.3 | 退出码 0，未捕获 stdout |
| Phone 8.0 | x86 | 208 | Marketplace PublicAPI | 未运行 |
| Phone 8.1 | ARM32 | 194 | WACK PublicAPI | 未运行 |
