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
