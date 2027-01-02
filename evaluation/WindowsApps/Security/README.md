# 打包应用的 X509Chain 和 SslStream

[AppSecurity](PackageEntry.cs) 复用[托管链与密钥断言](../../PortableTLS/Managed/Probe/Program.cs)，在两个线程间用分片内存流建立真实的 TLS 1.2 和 1.3 会话。没有网络请求、联网清单、回环豁免或根证书安装。仅在测试目录生成一次性密钥，测试后连同测试包删除。不要分发测试包。

## UWP

默认仍为 `--crypto-backend auto --tls-provider disabled`。显式选择 `--tls-provider mbedtls` 后，Windows 提供证书对象、随机数与 CNG 密钥，随附的 Mbed TLS 负责构建链、验证对端和传输 TLS 记录。系统 HTTP 的信任策略独立。具体约束见[托管 TLS 策略](../../../docs/MANAGED-TLS.md#支持的策略)。

Windows SDK 10.0.22621.0 和 10.0.26100.0 的 `sspi.h` 在桌面、系统或游戏分区声明认证所需的 `AcquireCredentialsHandleW` 和 `InitializeSecurityContextW`。即使链接库和认证列表有这些符号，应用分区仍不可调用。导出时拒绝 `--tls-provider system`。禁用模式在托管入口拒绝认证，异步状态机保留的桌面导入也显式失败。安全探针和[导入测试](../test_imports.py)检查这些限制。

2027-01-02 的[包及 PE 摘要](uwp.json)使用同一份 .NET 11.0.1 目标实现集合。x86 还验证了关闭 ILDiet 的路径。ARM 使用对应架构的 SDK 导入库和 VCLibs，未套用 PC 的 WACK 列表。

| SDK、架构与选择 | 静态核验的 PE 导入 | 无包身份的 Windows 桌面对照 |
| --- | ---: | --- |
| 26100 x64，默认 | 321，WACK x64 | 4 项通过，拒绝建立链、客户端和服务端认证，无传输写入 |
| 26100 x64，Mbed TLS | 305，WACK x64 | 74 项通过 |
| 26100 x86，Mbed TLS | 300，WACK x86 | 74 项通过 |
| 22621 ARM32，Mbed TLS | 300 | 仅交叉编译 |
| 26100 ARM64，Mbed TLS | 304 | 仅交叉编译 |

74 项包含 RSA、ECDSA 密钥往返，链元素和聚合状态，签名错误、非 CA、有效期边界、策略拒绝，同步和异步握手，双向 33001 字节传输及 `close_notify`。错误主机名、错误根和过期叶证书必须给出相应验证标志。客户端专用 EKU 还可能由服务端在出示证书前拒绝，此项只断言无法认证。桌面 CoreCLR 的 `stock` 对照通过 34 项。Mbed TLS 导出报告一处框架反射警告，来自 `AsnDecoder.ReadNamedBitListValue` 的动态类型特性查询。未在 AppContainer 激活这些包，不能据此推断历史系统的密钥存储权限。

### 单独选择 X509Chain

以下三组 UWP x64 对照使用相同的程序，先检查导出记录、CMake 缓存、生成的原生调用、PE 和包，再在桌面验证行为。[组合记录](chain-choice.json)与[系统链专项](../SystemChain/README.md)分开统计。

| `--chain-provider` | `--tls-provider` | 激活参数 | 结果 |
| --- | --- | --- | --- |
| `mbedtls` | `disabled` | `chain` | 27 项便携链和 3 项禁用流检查通过 |
| `system` | `mbedtls` | `mixed` | 18 项系统链和 47 项便携流及密钥检查通过 |
| `disabled` | `mbedtls` | `stream` | 拒绝独立构建链，47 项便携流及密钥检查通过 |

三组均用下文的 `check.py --controls` 复核。TLS 握手始终由流后端验证。切换独立链不能放宽主机名、有效期、信任根和用途要求。

## Windows Store 和 Phone 8.x

默认不启用便携证书。显式选择 `--crypto-backend portable` 才会在经验证的 .NET 11 IL 实现中接入[单证书 PAL](../../../internal/DnSecurity/AppCertificate.cs)。Mbed TLS 检查 DER，框架 ASN.1 解码器读取元数据。TLS 对端验证和独立链验证都使用原始 DER。显示名称的选取参照 [CertGetNameStringW](https://learn.microsoft.com/en-us/windows/win32/api/wincrypt/nf-wincrypt-certgetnamestringw)，不参与域名校验。根证书由调用方提供，样本中的私钥只供本地测试。

- [证书检查](Certificates.cs)覆盖文件、DER、单个 PEM、版本、名称、序列号、摘要、扩展、复制与私钥关联。拒绝截断、尾随内容、多段 PEM、错误密钥和已释放输入。
- 可从公开 BCL 方法取得 [RSA 与 ECDsa 密钥](../CryptoKeys/README.md)。证书只导出 DER。[扩展和名称测试](../CertificateInfo/README.md)覆盖类型化扩展、备用名称和 DER、PEM 内容识别。Windows `CERT_CONTEXT`、持久化密钥、系统证书存储、PFX 加载与导出、多值 X.500 名称显示不可用，相关路径抛出 `PlatformNotSupportedException`。未提供通用系统 OID 注册表。
- 再选 `--tls-provider mbedtls` 后，使用与 UWP 相同的链和握手验证。只支持显式根、`NoCheck` 和禁用下载的策略，不能用来满足系统根或吊销检查要求。支持的协议、选项及拒绝清单见[验证策略](../../../docs/MANAGED-TLS.md#支持的策略)。
- 两个 Phone SDK 的库含 `GetCPInfo`，但应用分区头文件和公开清单均排除它。框架查询明确失败，锁定的 `Marshal.GetSystemMaxDBCSCharSize` 自行使用失败回退值 2。Store 和 UWP 仍用实际系统查询。8.x 不提供的桌面令牌查询在框架调用边界拒绝。

2027-01-02 的[包、PE 和控制台结果](legacy.json)使用 11.0.1 源码实现包。默认 ILDiet，Store 8.0 x86 特意关闭 ILDiet。四个 PC 对照每个通过 74 项链、密钥和握手检查以及 17 项证书检查。另用 Store 8.0 x64 复核只选择便携密码库的配置。PC 是无包身份的重链接运行，表内未计设备激活。

| 系统和配置 | x86 / x64 / ARM32 的 PE 导入数 | PC 桌面对照 |
| --- | --- | --- |
| Store 8.0，便携密码库与 TLS | 230 / 232 / 223 | x86、x64 各 91 项 |
| Store 8.1，便携密码库与 TLS | 225 / 228 / 222 | x86、x64 各 91 项 |
| Phone 8.0 Native，便携密码库与 TLS | 229 / 无此目标 / 222 | XAP 交叉构建 |
| Phone 8.1 WinRT，便携密码库与 TLS | 222 / 无此目标 / 219 | AppX 交叉构建 |
| Store 8.0，只选便携密码库 | 未测 / 226 / 未测 | 21 项，含禁用链与流 |

检查脚本会核对导出策略、真实 PE、证书内容、包哈希和缺失导入。Store 8.1 的旧 CRT 可能无重定向输出，Store 对照用 `-proof` 后缀让程序在所有检查通过后返回 100 加实际检查数。常规模式成功返回 0。CoreCLR 的 `reference` 对照通过 47 项，其中 13 项与便携证书行为一致。

## 复现

按[准备工具链](../README.md)配置工具、锁定运行时包和相应 Windows SDK。使用独立的空目录。以下命令以 UWP x64 为例。

```powershell
$root = Join-Path $env:TEMP ("app-security-" + [guid]::NewGuid())
$fixtures = Join-Path $root 'tls-fixtures'
dotnet run --project evaluation/PortableTLS/Managed/Fixtures -c Release -- $fixtures
dotnet build evaluation/WindowsApps/Security -c Release -o $root
dotnet "$root/AppSecurity.dll" stock
$common = @('--platform','windows','--windows-model','uwp','--windows-sdk','10.0.26100.0',
            '--target','x64','--runtime-pack',$pack,'--content',$fixtures)
dotnet $tool "$root/AppSecurity.dll" @common -o "$root/default"
dotnet $tool "$root/AppSecurity.dll" @common --tls-provider mbedtls -o "$root/opt"
py -3 -B "$root/default/windows/build.py" --diagnostics
py -3 -B "$root/opt/windows/build.py" --diagnostics
py -3 -B evaluation/WindowsApps/Security/check.py "$root/default" "$root/opt" --out "$root/report.json" --controls
```

去掉 `--controls` 只检查包、PE、分派和测试数据。控制组仅适用于本机刚构建的可信 PC 项目。另在已配置开发部署的设备上，用系统激活应用并向入口传 `portable` 或 `disabled`，检查 LocalState 中的断言和退出码。

8.x 将目标、SDK 和工具链切换到相应的 [Store 或 Phone 目标](../README.md#8x-目标)。Store 的审核脚本还需传入构建时的 `--kits`。例如使用下列命令复现 Store 8.0 x64。

```powershell
dotnet "$root/AppSecurity.dll" reference
dotnet $tool "$root/AppSecurity.dll" --runtime-pack $pack --platform windows --target x64 `
  --windows-model store --windows-sdk 8.0 --content $fixtures --crypto-backend portable `
  --tls-provider mbedtls -o "$root/store"
py -3 -B "$root/store/windows/build.py" --kits $storeKits --clang $clang --diagnostics
py -3 -B evaluation/WindowsApps/Security/check.py "$root/store" --kits $storeKits --controls --out "$root/store.json"
```

使用正式应用入口时，8.x 传 `legacy` 或 `legacy-disabled`，不带 `-proof`。

## Windows 打包应用的 ALPN

显式选用 Mbed TLS 时可以给控制脚本加 `--alpn`。正式包入口用 `portable-alpn`（UWP）或 `legacy-alpn`（8.x 便携密码库）。TLS 1.2、1.3 各验证三种情形。双方重叠时按服务端优先级选择 `h2`，服务端未设置列表时两端返回默认协议，双方没有交集时两端都必须报告认证失败。前两项还要求成功收发 33,001 字节并正常关闭。传入内嵌 NUL 的协议名在写入前被拒绝。另有[独立服务端的 TCP 对照](../Network/TlsTcp/README.md)。

[14 个包和 6 项桌面对照](alpn.json)分别记录所用的运行时实现、裁剪、二进制摘要和导入统计。两种 PC 架构都覆盖 UWP 与两代 Store。Store 8.1 在控制台没有输出时也须返回 `100 + 101`，该模式只用于桌面对照。ARM32 的独立包内记录见[来宾结果](../ArmLab/README.md)。

| 目标 | x86 / x64 / ARM32 / ARM64 的导入数 | 桌面对照 |
| --- | --- | --- |
| UWP | 305 / 310 / 305 / 309 | x86、x64 各 84 项 |
| Store 8.0 | 229 / 231 / 222 / 无 | x86、x64 各 101 项 |
| Store 8.1 | 224 / 227 / 221 / 无 | x86、x64 各 101 项 |
| Phone 8.0 Native | 228 / 无 / 221 / 无 | 仅交叉编译 |
| Phone 8.1 WinRT | 221 / 无 / 218 / 无 | 仅交叉编译 |

公共流的回归使用相同 [Probe](../../PortableTLS/Managed/Probe/Streams.cs) 和 [check_wire.py](../../PortableTLS/Managed/check_wire.py)。Win32 x86（关闭 ILDiet）及 x64 的显式 Mbed TLS 各通过链 27 项、流策略 27 项、密钥 4 项及进程间互操作 112/112。Win32 x64 默认后端通过链 18 项和 96/96。Linux x64（WSL Ubuntu、GCC 15.2、便携密码库和 Mbed TLS）通过相同的 27、27、4 项和 `--pair native-native` 的 40/40，没有在 Linux 运行 CoreCLR 对照。这些便携分支仍拒绝非空 ALPN 列表。

## 官方 ReadyToRun 实现包

2027-01-02 另用锁定的 Microsoft.NETCore.App.Runtime.win-* 11.0.1 复测。复现时省略上面的 `--runtime-pack $pack`。[九份静态记录和六份桌面对照](readytorun.json)使用官方包的托管程序集集合摘要。UWP x86 和 Store 8.1 x86 关闭 ILDiet，其余保持默认。

| 目标 | x86 / x64 / ARM64 的 PE 导入数 | 无包身份的 Windows 桌面对照 |
| --- | --- | --- |
| UWP | 305 / 310 / 309 | x86、x64 各 74 项 |
| Store 8.0 | 230 / 232 / 无此目标 | x86、x64 各 91 项 |
| Store 8.1 | 225 / 228 / 无此目标 | x86、x64 各 91 项 |
| Phone 8.0 Native / Phone 8.1 WinRT | x86 分别 229 / 222 | 仅交叉编译 |

[ReadyToRun](https://learn.microsoft.com/en-us/dotnet/core/deploying/ready-to-run) 的独立程序集可以同时包含 IL 和原生代码。仅对 Windows 打包应用的显式便携适配验证两份实现的文件摘要、目标机器、CLR 标志和[固定版本的原生头](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/inc/readytorun.h)。私有副本只输出 IL，原始运行时包只读。ARM32 仍使用锁定的源码实现包。`dotnet run --project evaluation/RuntimePacks -c Release -- --windows-app-r2r` 验证三个架构和错误摘要、来源、架构、复合映像等拒绝路径。
