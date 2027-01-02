# 在本机重复运行签名 AppX

仅用于自己构建、检查过的 PC 测试包。先检查目标 SDK、PE 导入和清单，再在交互式用户的 Windows 10/11 上运行。系统必须允许部署可信开发包，脚本不会开启开发者模式、添加回环豁免或更改网络设置。原有的开发注册流程仍为默认。

## 本机签名身份

在仓库根目录以日常开发用户运行。首次创建和首次信任为显式选项。之后运行 `Activate.ps1 -TestSign` 即可，无需为每个包创建、导入或删除证书。

```powershell
$apps = "evaluation/WindowsApps"
& "$apps/TestSigner.ps1" -Create -Trust
& "$apps/TestSigner.ps1"   # 仅查看身份、指纹、有效期和信任状态
```

[TestSigner.ps1](TestSigner.ps1) 在当前用户的 My 存储中建立五年期 `CN=WindAOT Development` 非 CA 签名证书。私钥为不可导出的 RSA 3072，限数字签名和代码签名 EKU。若身份不唯一、已过期或用途不符，脚本停止。仅把公开 DER 保存到 `%LOCALAPPDATA%\WindAOT\WindowsApps\<指纹>.cer`。首次 `-Trust` 通过系统 certutil 提权，把这张叶证书加入本机 TrustedPeople。机器上的用户将信任这张叶证书签署的相应代码。不会加入 Root，也不提供 HTTPS 或 SslStream 的信任根。[微软的包签名说明](https://learn.microsoft.com/en-us/windows/msix/package/create-certificate-package-signing)

```powershell
# $appx 是已复核的未签名 ChainUsage AppX，$out 是新的证据目录。
& "$apps/Activate.ps1" -TestSign -Appx $appx -Out $out -Arguments portable
# 需要 VC11/VC12 时另传 -Framework <匹配架构的原版签名 VCLibs AppX>
py -3 -B "$apps/evidence.py" --export $export --activation $out --output "$out/report.json"
```

[运行器](Activate.ps1)用 SDK SignTool 对副本签名，摘要算法为 SHA-256。原包和构建记录保持不变。系统安装签名包，运行器检查已安装的版本、发布者和进程包全名，收集诊断文件并卸载本次注册的包及临时框架。拒绝覆盖已安装的同名测试应用或替换现有框架。[复核脚本](evidence.py)重新检查原始 PE、签名副本、载荷、身份、入口结果和卸载记录。签名副本保留在临时证据目录，若包含测试私钥需在复核后清理。不要将私钥、签名包或机器证书提交到仓库。

停用此身份时先按 `Thumbprint`、`Sha256` 和发布者核实。仅移除本机 TrustedPeople 中该指纹的叶证书、原开发用户个人存储中对应的证书及私钥和上述同指纹的公开文件。移除机器信任需要管理员权限。日常测试保留身份。

当前签名流程还在激活返回的进程上查询 `TokenIsAppContainer`。查询失败或值为 0 时停止测试。回执中的 `tokenIsAppContainer=true` 表明实际读取了该标志。此前仅核实包身份的旧回执不补写该值。

签名的非窗口测试在激活返回后立即打开进程，使用同一个句柄查询令牌和包名、等待结束并读取退出码。若短程序在取得句柄前已退出，即使留下 `Main=0` 也不能证明包身份。Store 8.0 x86 的 `TlsReentry` 首次运行曾在按 PID 枚举时错过进程，改用句柄后复测取得身份、令牌和 16 项断言，进程退出码为 1。

## 本轮结果

[Windows 11 10.0.26300.0 的八份签名激活记录](signed-pc.json)均验证了包身份、测试输出、`Main=0` 和卸载。八次进程退出码均为 1，`cleanExit=false`。入口和进程结果分开保留，不能据此确认进程正常退出。可对照[窗口生命周期记录](WindowClose.md)。这些是现代 Windows 上的兼容运行，未覆盖原生 8.x 操作系统。

| 包 | 目标 | 断言 |
| --- | --- | --- |
| [ChainUsage](ChainUsage/README.md) | UWP、Store 8.0、Store 8.1 各 x86 和 x64 | 每包 20 项，含根、中间证书与叶证书的用途限制 |
| [AppSecurity](Security/README.md) | UWP x64、Store 8.0 x64 | 分别 84、101 项，含内存双向流 TLS 1.2、1.3 和 ALPN |

内存流握手不需要联网。联网的 [HTTP 探针](Http/Managed/README.md)另行核实 AppContainer 令牌与部署清理。传输差异和 TCP 对照见[网络验证](Network/README.md)。
