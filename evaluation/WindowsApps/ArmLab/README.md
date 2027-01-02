# Windows 10 ARM32 的 AppContainer 验证

2027-01-02 使用离线 Windows 10 ARM32 预览系统 10.0.15035，QEMU 6.2 的 Cortex-A15，独立系统盘副本。UWP 使用 22621 SDK，Store 使用 8.0 和 8.1 SDK 及各自的 VC11、VC12 应用 CRT。运行时为锁定的 .NET 11.0.1 win-arm 源码实现包。以下是 Windows 10 兼容运行结果，不能据此声称已在 Windows RT、原版 8.x、Phone 或 ARM64 运行。

## 首轮结果

[22 份包和进程记录](arm32-initial.json)中，22 份都成功安装、启动、写回 Main 的结果并卸载。18 份 Main 返回 0，其中 9 份还取得了 AppContainer 令牌、进程码 0 和完整的断言。6 份 Store 应用断言通过但进程码为 1，另外 3 份在激活返回后打开进程时收到 `0x80070057`，缺少令牌与进程码。后两组的严格判定均为失败。首版运行器没有单独读取进程包全名，记录中 `packageIdentityChecked=false`。

| Main 与进程结果 | 测试 ID | 范围 |
| --- | --- | --- |
| 0、0 | Lbasic、Lmap、Lmap81、Lucrypto | 线程、事件、反射、不变区域性，Unicode 映射，UWP 系统密码库 |
| 0、0 | Lfacts、Lfacts81 | UWP 和 Store 8.1 便携密码库，各 8 个上游用例 |
| 0、0 | Lchain、Ldisabled、Luwp | UWP 的系统链 28 项、禁用策略 4 项、便携流和链 74 项 |
| 0、1 | Lf80、Lf81、Lportable、Lkeys、Ls80、Ls81 | 递归文件枚举、便携密码库、密钥和两代 Store 的 91 项证书与 TLS 检查 |
| 0、进程证据不足 | Lcore80、Lcore81、Lmap80 | Store 基础 BCL 与文件映射 |
| 2、2 | Lfacts80 | 6/8，空消息 HMAC 的 `AppendDataAfterHMACClose` 和 `GetHMACTwice` 失败 |
| 1、1 | Lv80、Lv81 | WinRT 系统密码库在认证加密阶段抛出 `CryptographicException`，错误码 `0xC1000001` |
| 1、1 | Lfiles | UWP 能写入并读回 Unicode 文件，递归进入子目录时抛出 `UnauthorizedAccessException` |

同机原生 WinRT 对照定位到[空输入缓冲区问题](../Crypto/README.md#旧版-winrt-的空输入)。[窗口关闭对照](../WindowClose.md)也观察过进程码 1，无法据此推断本次每个进程的退出原因。桌面控制台重链接程序在该 ARM 系统上未进入 Main，四次均为 `0xC000A200`，未计为激活证据。

## 修复后复测

[第二轮 21 份记录](arm32.json)使用新的独立来宾副本。运行器在激活返回后立即打开进程，用 `GetPackageFullName` 对照已安装包，再读令牌及退出码。全部 21 个包均安装、激活、写回结果并卸载。20 个入口通过，其中 11 个取得包全名、AppContainer 令牌与退出码 0。严格检查脚本保留全部结果并返回 1。

| Main 与进程结果 | 测试 ID | 范围 |
| --- | --- | --- |
| 0、0 | Lnewfiles、Lasync | UWP 递归枚举和异步读写。目录规范化路径、打开路径均返回错误 5，文件 ID 成功 |
| 0、0 | E80、E81、LsysFacts80、LsysFacts81 | 两代 Store 系统密码库，含空输入 HMAC、GCM 和 CCM；每代另有 8/8 上游 Fact |
| 0、0 | LchainAfter、LfactsAfter、LbasicAfter、LEkuUwp | UWP 系统链 28 项、上游 8/8、基础 BCL 和应用用途 20 项 |
| 0、0 | LmapAfter | Store 8.0 的 Unicode 文件映射 |
| 0、1 | Lcert80、Lfinal80、Lfinal81 | Store 8.0 证书 18 项，两代 Store 各 101 项 TLS 与证书检查 |
| 0、进程证据不足 | Lnewf80、Lnewf81、Lcert81、LdefaultAfter、LEku80、LEku81 | 两代 Store 文件枚举、8.1 证书、UWP 禁用策略和两代 Store 应用用途。进程查询报 `0x80070057` |
| 1、1 | LfinalUwp | TLS 1.3 ECDSA 异步握手未选择 ALPN 的断言通过，随后读配对内存管道超时，完成 82/84 项 |

首轮四个功能失败点均已通过对应复测。最后一项的异常为 `System.TimeoutException: TLS pipe read`，发生在 20 秒等待上限，原因未确定。[同类 PC 签名包](../Signed.md)的完整断言不能代替本行 ARM32 结果。两轮均未启用虚拟网卡。

## 如何复核

1. 使用独立测试系统、已安装的匹配 VCLibs 和唯一的测试 ID。在主机按[各专项说明](../README.md)生成 `$exports/<ID>`，指定 `--target arm32 --windows-package WindAOT.Bcl.<ID>`，启用 `build.py --diagnostics`。签名前必须通过目标架构、导入库及适用的应用 API 检查。
2. [上游用例](../Official/stage.py)用 `--crypto-only` 选取 8 个无需套接字的 Fact，保留原始源码摘要和断言。第九个 Fact 需要回环 TCP，在[桌面对照](../Official/README.md)单列。TLS 在内存流上握手，测试用的 [Fixtures](../../PortableTLS/Managed/Fixtures/Program.cs) 可附加 `--offline-lab`，让正例和过期负例同时适配来宾的旧时钟及构建机。私钥只存在于本次临时工作目录和临时测试包。
3. 在 `$lab/cases.json` 写入按执行顺序排列的 ID 到激活字符串的映射。运行 `py -3 -B evaluation/WindowsApps/ArmLab/check.py --exports $exports --lab $lab`，保存 `verified.json`。将每个原始 AppX **复制**到 `$lab/Send/<ID>.appx` 后签名，保留原始文件。按 ID 顺序将签名后的 `id` 和小写 `sha256` 对象数组保存为 `signed.json`。
4. 以 Windows ARM32 桌面工具链和 C++/WinRT 头文件编译 [PackageRunner.cpp](PackageRunner.cpp)。使用 `/MT /EHsc /std:c++17 /O1 /link runtimeobject.lib ole32.lib oleaut32.lib advapi32.lib uuid.lib /subsystem:console,10.0`，输出 `Send/Run.exe`。仅处理本次生成、可信的测试包。运行器拒绝覆盖已安装的同名包。
5. 将 Send 内容原样放入测试盘的 IN 目录，在同级创建空 OUT 目录。用下面形式的 `Test.cmd` 依序启动应用。关机后将 OUT 原样取回到 `$lab/results`。核对传输盘上的包、运行器和命令文件与签名前后记录。再次运行 `check.py` 并附加 `--out report.json`。脚本重读原始 PE、AppX 和签名副本，核对启动参数、日志、断言和卸载。任何一项未严格通过都会保留报告并返回 1。

```bat
@echo off
setlocal EnableDelayedExpansion
cd /d "%~dp0"
echo START>..\OUT\run.txt
ver >>..\OUT\run.txt
Run.exe Luwp portable >..\OUT\Luwp.txt 2>&1
echo Luwp !errorlevel! !time! >>..\OUT\run.txt
echo COMPLETE >>..\OUT\run.txt
```

只有复查首版运行器的存档才使用 `--legacy-runner`。首轮先确认未受信任的签名被拒绝，错误码为 `0x800B0109`。两轮分别在一次性来宾副本内为可信应用部署配置测试签名叶证书，与[本机 PC 签名身份](../Signed.md)分开。两轮均未改动原始虚拟机、系统时钟、TLS 根存储和网络隔离。关机后清理副本，并核对原始系统盘 SHA-256。[微软包签名文档](https://learn.microsoft.com/en-us/windows/msix/package/create-certificate-package-signing) [可信应用部署](https://learn.microsoft.com/en-us/windows/application-management/sideload-apps-in-windows)
