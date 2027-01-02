# 官方 AES 转换器回归

[准备脚本](prepare.py)使用与 [BclTests](../../../BclTests/README.md) 相同的 dotnet/runtime 版本 `ee358105ac01d75539f3b08a5afd8230664af4ff`。上游 [System.Security.Cryptography 测试项目](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/tests/System.Security.Cryptography.Tests.csproj#L313-L314)引用 [AesCornerTests.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/Common/tests/System/Security/Cryptography/AlgorithmImplementations/AES/AesCornerTests.cs#L16-L326)。探针直接调用其中全部 8 个 `[Fact]`，使用 `Aes.Create()`、固定 CBC 测试向量及原始 xUnit 断言。

| 方法 | 检查内容 |
| --- | --- |
| `EncryptorReusability` | 同一加密器连续复用 4 次，每次核对密文 |
| `TransformStateSeparation` | 同一 AES 实例创建两组加密器和解密器，交错处理各块并分别核对输出 |
| `MultipleBlockTransformNoPad`、`MultipleBlockTransformPKCS7` | 一次处理两块，随后完成末块，加解密双向核对 |
| `FinalOnlyTransformNoPad`、`FinalOnlyTransformPKCS7` | 仅调用 `TransformFinalBlock` |
| `ZeroLengthTransformNoPad`、`ZeroLengthTransformPKCS7` | 空输入在两种填充模式下的预期输出和解密结果 |

脚本先校验三份原文件的 SHA-256，再按行复制测试、类内辅助方法 `Collect` 以及 [ByteUtils.HexToByteArray](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/Common/tests/System/Security/Cryptography/ByteUtils.cs#L25-L40) 和 [CryptoUtils.Transform](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/Common/tests/System/Security/Cryptography/CryptoUtils.cs#L29-L52)。省略类上的浏览器排除标记和无关辅助方法，补齐外层右括号。保留上游 [MIT 许可](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/LICENSE.TXT)头。三个 xUnit 包及摘要来自 [pilot.json](../../../BclTests/pilot.json)。单独生成的入口按源文件顺序调用各方法，不运行自动发现。任何测试抛出异常均打印 `FAIL`，最终返回 1。

## 复现

从仓库根目录用 PowerShell 7 执行。在线准备只下载锁定的源码和依赖包。离线可同时指定 `--source` 指向保留 LF 的上游检出目录、`--packages` 指向三个 nupkg 所在目录。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = Join-Path $env:TEMP ("WindAes-" + [guid]::NewGuid())
py -3 -B evaluation/WindowsApps/Official/AesTransforms/prepare.py --work $work
dotnet build "$work/src/AesTransforms.csproj" -c Release --source "$work/empty-feed" -o "$work/il"
dotnet "$work/il/AesTransforms.dll"
```

Windows x64 上使用 SDK 11.0.101 和 CoreCLR 11.0.1 实测 8/8。在线与离线生成的源码、项目和依赖 DLL 逐文件一致。只将上面生成的同一份 `AesTransforms.dll` 及其引用交给[应用工具链](../../README.md)。UWP 可用默认后端，Store 8.x 可指定 `--crypto-backend portable`。无需网络、证书、链或 TLS 提供程序。

应用正常启动无参数，全通过时打印 8 行 `PASS` 并返回 0。桌面控制宿主无法读取标准输出时，可传 `--argument proof --expected-exit-code 108`。该参数运行完全相同的 8 项，全部成功才返回 108。CoreCLR 已核对这两种返回值及未知参数返回 2。

## Windows 签名包

[原包、PE 和激活记录](windows.json)对应同一个 IL。Windows 11 10.0.26300.0 上按[签名包流程](../../Signed.md)核实了包身份、AppContainer 令牌、签名副本、空标准错误、8 行输出及卸载。均使用 `--diagnostics`，不申请联网权限。

| 包与架构 | 密钥后端 | 用例通过数 | Main | 进程码 |
| --- | --- | --- | --- | --- |
| UWP x64，SDK 26100 | 默认 CNG | 8/8 | 0 | 0 |
| Store 8.0 x64 | 默认 WinRT | 8/8 | 0 | 0 |
| Store 8.0 x64 | `--crypto-backend portable` | 8/8 | 0 | 0 |
| Store 8.1 x86 | 默认 WinRT | 8/8 | 0 | 1 |
| Store 8.1 x86 | `--crypto-backend portable` | 8/8 | 0 | 0 |

每个包只执行该文件中的 8 项。Store 8.1 默认后端的进程退出未满足严格的 0 码要求。没有在原版 Store 系统上运行这些签名包。
