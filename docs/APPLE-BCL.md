# Apple BCL 能力与验证

适用于从源码构建的 WindAOT 和锁定的 .NET 11.0.1。各平台共享 Darwin 代码，应用仍须选择与 RID、SDK 和部署版本匹配的原生 PAL。下文的“运行”指在所列环境调用了目标 API 并核对结果。“链接”只说明产物通过链接和 ABI 检查。旧记录与本轮记录分开列出。默认版本及其覆盖方法见 [Apple 构建指南](APPLE.md#选择一个目标)。

## 如何判断可用范围

表中“已运行”限于后文记录的环境和输入。平台限制包括目标 .NET 程序集主动拒绝的功能。空栏表示本轮未单列其他限制，不能据此推定其余 API 都可用。

| 能力 | 已运行 | WindAOT 实现边界 | 平台、SDK 或沙箱限制 | 尚未实测 |
| --- | --- | --- | --- | --- |
| [X509Chain](#证书密钥与-tls) | 默认信任、显式根、Mbed TLS 离线自定义链和失败状态 | 可选后端未实现系统根、吊销、下载与额外证书策略 | 需要 Apple 证书对象和匹配的加密 PAL | 企业根、设备管理策略 |
| [SslStream](#证书密钥与-tls) | 系统 TLS 1.2、显式 Network.framework 客户端和可选 Mbed TLS 1.2 / 1.3 | Mbed TLS 不支持 ALPN、客户端认证、验证回调、会话恢复。服务端须能导出私钥 | 默认协议能力取决于系统实现。Network.framework 服务端 SNI 对照有失败 | 公网互操作、后台恢复 |
| [GSS 名称属性](#自带-bcl-的静态导入) | macOS 和 Mac Catalyst 上的原版及自建 PAL 均返回不可用，并清除认证标志 | 仅对齐产品版缺少可选接口时的行为 | Apple GSS 不提供本次检查的 RFC 6680 查询。tvOS 和 watchOS 没有该 PAL | Kerberos 身份认证、域环境和 PAC |
| [密码与密钥](#平台密码运算) | 摘要、HMAC、密钥派生、AEAD、密钥包装、RSA、EC 和 X25519 | Apple 保留系统密钥，独立 Mbed TLS 算法自测未接管托管密码调用 | 目标 Apple GCM 限 16 字节标签，托管 CCM 不可用 | Secure Enclave、钥匙串访问组 |
| [文件和目录](#文件与目录) | 编码、异常、时间戳、链接、异步读写和桌面 FSEvents | 精简包的文件能力取决于 I/O PAL | 移动程序集不提供文件监听，应用受容器权限约束 | 跨容器、iCloud、文件提供器 |
| [内存映射](#内存映射) | 文件和匿名映射、共享视图、写时复制及释放顺序 | 依赖目标框架与 System.Native | Unix 不支持按名称打开映射 | 跨应用、超大文件、可执行映射 |
| [Socket](#socket-和框架-http) | DNS、TCP、UDP、包信息、事件与取消及可用时的 Unix 域流 | 精简 PAL 在缺少所需网络 API 的 SDK 上不提供 Socket | iOS 和 tvOS 目标程序集禁用 Unix 域套接字 | 多播、局域网授权、网络切换 |
| [HTTP](#框架-http2) | 框架 HTTP/1.1、HTTP/2、重定向、取消、流回调。另测 [curl](#可选-curl-传输) 和独立 CA | curl 不支持托管流回调或自定义链策略。托管 Mbed TLS 不协商 h2 | 系统 TLS 1.3 客户端在本机需显式启用 Network.framework | HTTP/3、外部代理、真机 HTTP/2 |
| [线程与同步](#线程事件和同步) | 并发 Join 与退出回收、优先级、线程池最小值、栈根、内存屏障、事件、等待、监视器、信号量、线程局部存储 | 线程池基数固定。精简 I/O 包没有可用的跨进程互斥实现 | Unix 不支持命名事件。watchOS 使用信号暂停线程 | 跨沙箱互斥、设备后台调度 |
| [全球化](#全球化与日历) | ICU、混合模式、规范化、排序、日期、纪年、IANA 时区及不变模式 | 不变模式不提供完整文化数据 | 混合模式不支持数字排序。数据版本随系统变化 | 动态切换系统时区、全部文化和历法 |
| [进程与控制台](#进程与控制台) | macOS 子进程和终端、Mac Catalyst CPU 时间、移动进程身份与控制台查询 | 不额外模拟缺失的平台操作 | 移动进程时间和交互式终端受限 | 沙箱内启动外部进程、访问其他应用 |
| [反射](#反射与裁剪) | 特性、委托、闭合泛型、按引用写回、异常和两种发现策略 | AOT 依赖保留的元数据与可达实例化 |  | 任意动态泛型组合 |
| [Legacy](#精简-io-pal) | 10.9 目标的 x64 程序在 Rosetta 运行。旧收包路径在当前 Mac 和 iPad 模拟器实跑 | 精简包可选 CommonCrypto，没有完整全球化、GSS 或证书 PAL | 需要匹配的 SDK、C++ 库和链接器 | 三种旧 iOS 未签名应用均待真机验证 |

## 完整包的验证范围

[本轮逐目标记录](../evaluation/Apple/BclResults.json)使用 SDK 27.3。主矩阵对应 `7c976556` 的运行时和 ApplePal 输入，另列重建包、MSBuild 和真机的摘要。旧 SDK 的后续补充见[单独记录](../evaluation/Apple/LegacyBclResults.json)。同一平台既有签名实跑也有未签名产物时分别计数。

| 目标 | 主矩阵最低版本 | 运行环境 | 每种 GC 的官方用例数 |
| --- | --- | --- | ---: |
| macOS arm64、x64 | 14.0 | macOS 27.2，x64 经 Rosetta | 每个 252 |
| Mac Catalyst arm64、x64 | 17.0 | macOS 27.2，x64 经 Rosetta | 每个 252 |
| iOS 和 tvOS 模拟器，各 arm64、x64 | 15.0 | arm64 为 27.2，x64 为 26.5 | 每个 250 |
| watchOS 模拟器 arm64、x64 | 9.0 | arm64 为 27.3，x64 为 26.5 | 每个 250 |
| visionOS 模拟器 arm64 | 1.0 | visionOS 27.3 | 250 |
| iOS、tvOS 设备 arm64 | 15.0 | 主矩阵检查未签名 IPA。另有 [iPhone 签名实跑](#iphone-真机) | 未执行 |
| watchOS 设备 arm64_32、arm64 | 9.0、26.0 | 未签名 IPA、扩展和 ABI | 未执行 |
| visionOS 设备 arm64 | 1.0 | 未签名 IPA 和 ABI | 未执行 |

16 个目标分别使用系统 TLS 和可选 Mbed TLS，32 份产物均完成编译、链接和目标检查。11 个可运行目标的应用各用两种 GC 运行两个后端，合计 44 次。模拟器内的 ApplePal 按应用安装运行，官方用例另以原生进程运行。11 个目标的 IPv6 回环全部通过。Unix 域流在桌面、watchOS 和 visionOS 模拟器可用，iOS 和 tvOS 模拟器按目标框架契约拒绝。

线程池修复后用同样的部署版本、CoreLib 和 PAL [复测全部 16 个目标](../evaluation/Apple/BclRegression.json)。运行时为 `9d8210d7`，测试输入为 `ab511471`。32 份产物重新链接，11 个可运行目标的 44 次应用测试均通过，另在 macOS 与 Mac Catalyst 通过 16 次文件监听复测。新增断言覆盖线程池最小值、反射获取的动态代码标志和文件复制冲突。相比主矩阵，12 个移动目标两个后端的导入清单均只新增 `SystemNative_CopyFile`，桌面目标没有变化。此组的 10 份设备 IPA 均未签名，未计入真机或官方用例次数。

另以重建的完整 PAL 验证较低部署版本。macOS arm64、x64 设为 12.0，Mac Catalyst arm64 设为 14.0，x64 设为 13.1。两个后端和两种 GC 合计 16 次通过。实际主机均为 macOS 27.2，不能据此认定已在这些最低版本上运行。

## 自带 BCL 的静态导入

[清点工具](../evaluation/RuntimePacks/AppleImports.cs)按 RID 解析实际使用的共享层和 CoreLib，读取 181 个程序集的 P/Invoke 元数据。它按库名和入口去重，核对对应静态库中各 Mach-O 成员定义的符号。结果如下，分子为匹配项，分母为声明项。横线表示该平台的程序集没有相应声明。

| .NET 11.0.1 的包与架构 | System.Native | 全球化 | Net.Security | Apple 密码 |
| --- | ---: | ---: | ---: | ---: |
| macOS arm64、x64，锁定的微软 PAL | 229/229 | 37/37 | 22/22 | 131/131 |
| Mac Catalyst arm64、x64，微软 PAL | 209/209 | 55/55 | 22/22 | 116/116 |
| iOS arm64 和两种模拟器，微软 PAL | 204/204 | 55/55 | 22/22 | 116/116 |
| tvOS arm64 和两种模拟器，微软 PAL | 204/204 | 55/55 | — | 116/116 |
| watchOS arm64、arm64_32 和两种 64 位模拟器，自建完整包 | 204/204 | 55/55 | — | 116/116 |
| visionOS arm64 设备和模拟器，原有包 → 重新构建的完整包 | 204/204 | 55/55 | 21/22 → 22/22 | 116/116 |

原有 macOS 12 和 Mac Catalyst 13.1 / 14 自建完整包也只有 21/22 个 GSS 导入可匹配。缺少的是 `NetSecurityNative_GetNameAttribute`，声明来自 System.Net.Security。它用于查询 GSS 名称属性，独立于证书链与 TLS。只含托管程序集的 RID 须另外提供对应的归档。

按[完整包配方](../tools/Bcl/Apple/README.md#gss-名称属性)重建 macOS 12、Mac Catalyst 13.1 / 14、iOS 15（含两种模拟器）及 visionOS 1.0 的九个切片后，GSS 均为 22/22。每个切片均强制链接所有归档成员，并链接独立的属性查询探针。四个桌面切片在当前 Mac 上与微软原包逐项对照，均报告不支持查询，属性不存在且未经认证，缓冲区长度和指针归零。macOS 另核对两个入口的解析地址。原包的 x64 桌面链接仍有 OID 对齐警告，重建包使用系统 OID，严格链接通过。另重建 tvOS 15 arm64 模拟器和 watchOS 9 arm64_32 设备包，确认全成员链接通过且未加入 GSS。此结果不代表已登录域或取得 Kerberos 身份。

[精简 I/O 包](#精简-io-pal)只检查 System.Native 时，macOS 10.9 匹配 226/229，缺少 `MkDirAt`、`OpenAt`、`UnlinkAt`。iOS 7 的 ARMv7、ARM64 以及 tvOS 9、watchOS 2 设备补齐接口枚举和网络统计后均由 191/204 增至 204/204。后两者的 Intel 模拟器也各有 204/204。设备包中九项协议统计和连接查询仍返回 `ENOTSUP`。iOS 4 ARMv6 增加[旧收包接口](#旧版-ios-收包接口)后由 132/204 提高到 204/204。这些精简包均不含全球化和 GSS，仅显式选择 `--with-crypto` 时会加入精简密码归档。

复测时传入一个源码包或外部包的根目录。报告包含包和归档摘要、最低版本、缺失入口及其声明程序集。

```sh
dotnet build evaluation/RuntimePacks -c Release -m:1 -o artifacts/pack-audit
dotnet artifacts/pack-audit/RuntimePacks.dll --apple-imports "$PACK" > artifacts/apple-imports.json
```

计数不包括 Apple 系统框架、压缩库或 minipal 的内部依赖。裁剪和内建实现会移除一部分声明，生成器也会为运行时额外引入入口。针对实际应用需继续检查导出目录中的 `generated/apple-pal-imports.txt`，并通过[导出时校验](../src/WindAOT/Targets/AppleRuntimePack.cs)、链接和运行。符号存在不能说明 ABI、系统权限或调用语义符合预期。

## 证书、密钥与 TLS

| 能力 | 实现 | 限制 |
| --- | --- | --- |
| 系统证书链与流 | 默认 `system`，保留所选 .NET Apple BCL 和系统信任 | TLS 版本与行为取决于具体系统后端。Network.framework 的客户端结果不能推及服务端 |
| 选用 Mbed TLS | `--tls-provider mbedtls` 或 `WindAOTTlsProvider=mbedtls`，六个 Apple 平台共用 DnSecurity 和同一份原生库 | 要求完整 Apple 加密 PAL。支持离线显式 CA、证书链检查、DNS SAN、TLS 1.2 和 1.3。系统信任、吊销、用户回调、客户端认证、ALPN 等超出范围的策略会被拒绝 |
| 平台证书与密钥 | `--crypto-backend auto`，保留 Apple 证书对象、系统密码运算及钥匙串 | Mbed TLS 服务端需能导出所用的 RSA 或 ECDSA 私钥。不可导出密钥不能走这条路径 |
| 禁用托管链与流 | `--tls-provider disabled` 拒绝链构建和认证，内置 curl 仅支持明文 HTTP | 应用自行使用的原生网络库有独立配置 |
| 精简历史 PAL | [系统随机数和 RandomNumberGenerator](#精简包的安全随机数)，可选 [CommonCrypto](#精简包的-commoncrypto) | 无证书导入接口的精简包显式选择托管 Mbed TLS 时导出失败。独立的原生 Mbed TLS 测试不能验证托管 TLS |

选择后端后应重新导出。检查 `windaot.json` 中的 `cryptoBackend=auto`、`cryptoPolicy.provider=platform`，以及 `chainPal`、`sslStreamPal`、`nativeTls` 三项。按 [完整策略契约](MANAGED-TLS.md#支持的策略) 配置应用。需要系统根库或吊销检查时请使用能执行原有策略的系统后端。

### 本轮原生验证

2027-01-02，在 Apple Silicon、macOS 27.2、Xcode 27.3、.NET SDK 11.0.101 上，用同一份 [Probe](../evaluation/PortableTLS/Managed/Probe) 的 IL 生成目标程序。测试仅用临时身份、匿名管道与进程内信任，不安装根。命令见 [ApplePal](../evaluation/ApplePal/README.md#可选-mbed-tls-与禁用模式)。

| 运行目标与模式 | 链 / 策略 / 密钥 | TLS 1.2 | TLS 1.3 |
| --- | --- | --- | --- |
| macOS arm64 系统默认 | 18 / 未执行 / 4 | 48 | 显式 Network.framework 客户端到 Node 16 |
| macOS arm64 Mbed TLS，ILDiet 开关各一轮 | 27 / 27 / 4 | 56 | 双端 WindAOT 20、原版 .NET 客户端 16、独立 Node 服务端 16 |
| Mac Catalyst arm64，Mbed TLS | 27 / 27 / 4 | 56 | 双端 WindAOT 20、原版 .NET 客户端 16、独立 Node 服务端 16 |
| iOS 27.2 arm64 模拟器进程，Mbed TLS | 27 / 27 / 4 | 56 | 双端 WindAOT 20、原版 .NET 客户端 16、独立 Node 服务端 16 |
| tvOS 27.2、watchOS 27.3、visionOS 27.3 arm64 模拟器进程，Mbed TLS，每端 | 27 / 27 / 4 | 56 | 双端 WindAOT 20、原版 .NET 客户端 16、独立 Node 服务端 16 |
| macOS arm64 禁用 | 链与认证拒绝、零写入共 4 | 未握手 | 未握手 |

表内为每轮通过的断言或互操作用例数。另用 [Apple 取熵测试](../evaluation/ApplePal/entropy.c) 检查了系统取熵、空缓冲区和系统调用失败的返回值。握手包括成功传输及预期拒绝，两端会检查证书身份、SNI、数据或拒绝原因。Mbed TLS 接收端还检查无关闭通知的截断。额外对照中，原版 .NET 11.0.1 使用 Network.framework 作 TLS 1.3 服务端，首组 RSA 同步握手已协商版本，但服务端的 `TargetHostName` 未通过 SNI 断言。该方向单列失败，未从测试中删除断言。

Mac Catalyst 的 TLS 1.3 错误用途用例中，服务端会拒绝自己的客户端专用证书。原版 .NET 的 Network.framework 客户端偶尔先收到传输 EOF。测试只在双方均未认证、未写入应用数据且服务端明确报告 Mbed TLS 握手失败时接受这种结果。它不计作客户端检查了证书用途。客户端用途检查另由 Node 提供错误证书并要求 Mbed TLS 返回相应错误位。同步及异步服务端拒绝另复跑了 20 次。

管道测试的错误用途用例现在区分客户端报告的用途错误（Mbed TLS 的错误位掩码 4096 或原版 .NET 的 `NotValidForUsage`）和 Mbed TLS 服务端在发证前报告的握手失败（`-0x6e00`）。仅两端报错不足以通过。[诊断回归](../evaluation/PortableTLS/Managed/test_wire.py)的四组检查及 macOS arm64 的 58 项托管断言、108 项握手复测通过。与原版 .NET TLS 1.2 服务端配对时，WindAOT 客户端的同步与异步用例都报告了用途位。

macOS arm64 还用 `--portable-http` 同时链接了 curl 与同一份 Mbed TLS，链、策略、密钥和 108 项 TLS 交互通过。这组管道测试没有调用 HTTP 处理器。模拟器管道测试通过 `simctl spawn` 启动，应用沙箱需另测。

### HTTPS 应用回环

[ApplePal 应用](../evaluation/ApplePal/README.md#在应用内验证-mbed-tls)使用 `SocketsHttpHandler`、`HttpClient` 和 `SslStream`。完整包的 11 个可运行目标在两种 GC 下均通过系统 TLS 1.2、自签身份默认拒绝和显式信任对照。Mbed TLS 版本验证显式 CA、证书链、SNI、TLS 1.2 和 1.3。macOS arm64 另有 MSBuild 导出实跑。该检查限于本机 HTTP/1.1 回环，不覆盖外部 DNS、代理、HTTP/2、HTTP/3 和公网信任。

### iPhone 真机

2027-01-02 在 iPhone 16e、iOS 27.2 上运行了同一份 ApplePal.dll 的两个开发签名应用。Xcode 27.3，arm64，最低 iOS 15.0。分别核验导出清单中的输入摘要、Mach-O、Swift 导入和开发签名。两次构建依次使用同一个专用探针标识。安装和开发者信任就绪后，用 `devicectl` 启动应用并捕获输出，最后卸载探针并确认设备未保留该应用。

| 真机应用 | 全停顿 GC | 增量 GC | HTTPS 请求 |
| --- | --- | --- | --- |
| 系统 TLS | 通过 | 通过 | TLS 1.2，系统信任拒绝新自签身份，显式根通过 |
| 可选 Mbed TLS | 通过 | 通过 | TLS 1.2 和 1.3，离线显式 CA、双元素链和 SNI |

四次均核对了目标 RID、GC、分项输出、`PASS Apple PAL` 和 `Main returned 0`。覆盖应用容器内文件与映射、IPv4 / IPv6 回环、线程同步、时区、反射、系统密码运算以及移动端不可用的 Unix 域套接字和文件监听。未测试其他真机、外部网络或后台运行。这里的运行结果属于签名构建，不能作为另行生成的未签名 IPA 的运行记录。

### 旧系统上的时间和线程

根据所选 SDK、架构及最低系统版本进行编译探测。缺少可用的 `clock_gettime` 时，协议计时器使用 `mach_absolute_time`。证书有效期仍按墙钟计算。缺少原生线程局部存储的目标通过运行时的 pthread 槽隔离显式验证时间。macOS arm64 在正常路径及强制两项回退时都通过了嵌套、无效时间、跨线程隔离与计时递增检查。强制回退的完整程序也通过了上述 58 项链、策略和密钥检查及 108 项握手检查。

独立安全库和应用现使用同一项 `thread_local` 探测。macOS arm64 的自动选择、强制打开和强制回退均复跑时间与密码自测。下表九个组合重新链接了安全库、时间和密码程序，逐个核对目标架构及最低版本。此处 iOS 4.0、iOS 7.0 和 watchOS 2.0 的 i386 模拟器使用 pthread 槽，其余组合通过了原生线程局部存储探测。

| 最低系统 | SDK | 安全动态库和验证程序均已链接的架构 | 本轮执行 |
| --- | --- | --- | --- |
| macOS 10.9 | 10.13 | i386、x86_64 | x86_64 在 macOS 27.2 上经 Rosetta 运行时钟测试通过 |
| iOS 4.0 | 4.0 | armv6 | 未运行 |
| iOS 7.0 | 9.3 | armv7、arm64 | 未运行 |
| tvOS 9.0 | 9.2 | arm64、模拟器 x86_64 | 未运行 |
| watchOS 2.0 | 2.2 | armv7k、模拟器 i386 | 未运行 |

均检查了 Mach-O 架构、部署版本、SDK、链和 TLS 导出、系统取熵及计时符号。未引用 `clock_gettime`。 另将同一份托管 Probe.dll 交给下文九个实际的旧版精简 I/O 包，显式选择 `--tls-provider mbedtls`。九次均指出缺少 `libSystem.Security.Cryptography.Native.Apple.a`，没有产生导出清单。这里的独立原生库不要求托管 Apple 密码 PAL。完整应用依然需要匹配的该归档。

## 定向官方用例

[固定清单及复跑方法](../evaluation/ApplePal/README.md#官方用例对照)目前覆盖桌面 27 类、252 项用例以及移动目标 26 类、250 项用例。使用固定 .NET 源码的原始测试、SingleFileTestRunner 和试点的 xUnit 2.9.3 依赖，未还原完整 Arcade 构建环境。清单记录源文件和展开后测试名称的 SHA-256。执行时没有过滤单个测试或放宽断言。

第二轮加入 9 个完整源文件，增加 196 项。其中文件名模式匹配 130 项、StreamWriter 刷新 5 项、DelegatingHandler 14 项、日本纪年加月 14 项、不变文化日历 2 项、等待句柄扩展 3 项、ReflectionTypeLoadException 2 项、算法名及 OID 22 项、带密钥哈希对象 4 项。主矩阵中四个桌面目标每种 GC 各通过 252 项，七个模拟器目标每种 GC 各通过 250 项。22 份原生 XML 与各自输入的 CoreCLR 基准逐项一致，均为零错误、零失败、零跳过。合计 5,516 次执行，跨平台和 GC 重复的用例按执行次数计算。这些计数不代表全部 API 通过。另两份未纳入清单的 HTTP 内容测试依赖上游共享 HttpClientHandler 测试工具，在独立运行器中无法单独编译。

用 `check_official.py --both-gcs` 可以复现双轮对照。脚本在同一目标上顺序执行，逐轮核实进程报告的收集器和 XML 中的每个用例。清单项数按一轮计算，多个目标和收集器复用了相同的用例。

另用 [协议标识独立清单](../evaluation/ApplePal/README.md#协议标识的官方用例)对照 `SslApplicationProtocol` 的 26 项协议标识及 5 项复用的试点用例。macOS arm64 与 visionOS 27.3 arm64 模拟器原生进程在两种 GC 下均通过 31 项，与 macOS CoreCLR 逐项一致，零错误、失败或跳过。四个同名的相等性测试各自计数，所需次数和完整名称列表摘要均固定。此组检查协议值的行为，不计作 TLS 握手。

精简包另用[不变区域性的 230 项清单](../evaluation/ApplePal/README.md#精简包的官方用例)。在 macOS arm64 的精简 I/O 和密码包上，两种 GC 运行都逐项匹配 CoreCLR。普通移动清单的 20 项日本纪年用例在不变区域性的 CoreCLR 对照中失败，精简清单在编译前单列排除这些类。没有将失败或跳过算作通过。

另将精简清单做成[可从图标启动的旧 iOS 应用](../evaluation/Apple/LEGACY.md#从图标运行官方用例)。[逐目标记录](../evaluation/Apple/LegacyOfficialResults.json)中，Mac 与 iPad 模拟器的 arm64、x86_64 进程均运行了两种 GC，各 230 项全部通过。三份 iOS 设备 IPA 未签名，i386 的 Mac 程序只验证到链接和 ABI。此前 iPad mini 4 的 [BclAbi 真机记录](../evaluation/Apple/LEGACY.md#ipad-mini-4-真机验证)仅覆盖当时的 ABI 测试。

### 首轮基准与修复

首轮包含 18 个上游测试类、56 个展开后的用例。2027-01-02 的 macOS arm64 CoreCLR 及 WindAOT Release 均为 56 项通过、零错误、零失败、零跳过，两份 xUnit XML 的用例名称和结果逐项一致。覆盖集合、DNS 主机名、套接字句柄及关闭、HTTP 消息调用、认证异常、密码操作清零和元数据、HMAC 属性、时钟、日历、进程退出状态结构、文件事件参数及线程。仅验证命中的 API。例如退出状态结构的测试不启动进程，文件事件参数测试不监听文件。

原先导出在 `System.Threading.Volatile.ReadBarrier` 中断。.NET 11 的 `ReadBarrier` 和 `WriteBarrier` 需由编译器实现。现在直接调用和反射调用都使用 C++11 acquire / release 栅栏。两种调用路径的官方检查通过。对 arm64 反射入口的目标文件反汇编确认分别为 `dmb ishld`、`dmb ish`。macOS x64 通过 Rosetta 复跑，56 项通过。

### 移动控制台和文件监听的边界

iOS 模拟器首次导出在 xUnit 的控制台颜色设置处停止。现在根据 .NET 11 签名程序集中的 `NSLogStream` 识别移动控制台，保留标准输出与错误输出，颜色、清屏、按键等交给目标 `ConsolePal` 处理。重定向查询和 `KeyAvailable` 与目标包内联的返回值一致，均为 false。Mac Catalyst arm64 原生应用在两种 GC 下验证了查询、预期的平台异常及直接和委托两种调用。

Mac Catalyst arm64 运行 56 项通过。iOS 27.2 arm64 模拟器进程运行同一份桌面用例时，54 项通过，`ErrorEventArgs_ctor`、`ErrorEventArgs_ctor_Null` 两项抛出 `PlatformNotSupportedException`。锁定版本的 `System.IO.FileSystem.Watcher` 在移动端提供不支持该平台的占位程序集，上游测试工程仅面向含 macOS 和 Mac Catalyst 在内的桌面目标。按项目适用范围重新生成 54 项清单后，iOS 27.2、tvOS 27.2、watchOS 27.3、visionOS 27.3 的 arm64 模拟器进程与 CoreCLR 的结果完全一致。桌面集合在 iOS 上的两项失败不计作通过。

## 平台密码运算

锁定的 .NET 11 Apple 加密归档同时包含 C 和 Swift 入口。旧代码把 Swift 的可抛错函数当作普通 C 函数，macOS arm64 的 AES-GCM 和 ChaCha20-Poly1305 加密均触发进程异常，AES 密钥包装也失败。现依据框架程序集、模块、调用约定标记和参数形状选择 Swift 声明，使用 Clang 的 [Swift 调用约定和错误参数](https://clang.llvm.org/docs/AttributeReference.html#swift-error-result) 传递上下文和错误。解密错误由系统分类，原版托管代码清空目标并报告异常。密钥包装与加密只检查是否出错。两条路径均释放原生错误对象。另将 HMAC 快照和结束操作对齐到 `pal_hmac.h` 的双参数 ABI。上述处理仅用于框架的 Apple 密码导入，未实现任意用户 Swift P/Invoke。

| 能力 | 本轮结果 | 限制 |
| --- | --- | --- |
| SHA-256、HMAC-SHA256、PBKDF2、HKDF | 已知答案、摘要和 HMAC 的快照、克隆与重置通过。短目标写入失败且不消耗状态 | 不由此推断其他算法或任意大小均通过 |
| AES-GCM、ChaCha20-Poly1305 | 已知答案、空载荷、附加数据、标签和附加数据错误、清空失败输出和恢复通过 | Apple GCM 的标签限 16 字节。该包 `AesCcm.IsSupported` 为 false，创建实例抛出平台不支持异常 |
| AES-KW、KWP、CBC、ECB、CFB8、CFB128 | macOS arm64 的 [AesProbe](../evaluation/PortableTLS/Aes) 中 `kw`、`classic`、`chacha` 与 CoreCLR 输出一致 | 通用 `gcm` 用例后半使用 12 字节标签，两端均拒绝。通用 `ccm` 依赖可用的 CCM，两端均在能力断言处失败。ApplePal 另测上述约束 |
| RSA、ECDSA、ECDH | macOS arm64 的 [PublicKeyProbe](../evaluation/PortableTLS/PublicKey) 40 项、[EcProbe](../evaluation/PortableTLS/Ec) 36 项均与 CoreCLR 一致。两端轮换生成和消费临时身份，RSA 与 EC 每方向各通过三项 | 仅软件密钥。未测 Secure Enclave、应用组授权或不可导出钥匙串项 |
| [X25519 与 P-256](../evaluation/ApplePal/KeyAgreement.cs) | macOS arm64 两种 GC 与 CoreCLR 一致。覆盖双方协商、公钥字节与对象、密钥导入导出、仅公钥不能发起协商、P-256 仅私钥导入后重建公钥 | 进程内临时密钥。没有做第三方互操作认证 |

初轮独立密码程序在 macOS arm64（含关闭 ILDiet）、macOS x64（Rosetta）、Mac Catalyst arm64、iOS 和 watchOS arm64 模拟器进程上都通过了四组检查。watchOS arm64_32 完成链接，未在手表上运行。完整的 [ApplePal 密码回归](../evaluation/ApplePal/Primitives.cs) 加入了克隆、错误附加数据、恢复和平台限制检查。各次应用运行结果另列。

代码生成按锁定的 .NET 11 入口、调用约定和参数形状校验 Swift 导入。缺少约定标记、未知 Swift 入口或 HMAC 结束操作的签名变化都会导致明确诊断。[应用检查器](../evaluation/Apple/check_probe.py)还会核对生成头中的 Swift 调用约定、抛错参数、布尔返回值及 HMAC 双参数声明。最小程序在 macOS arm64 上命中 25 个 Swift 入口，iOS 模拟器 arm64 链接时另有从私钥重建公钥的入口。分别在两个导出目录的临时副本中模拟六类错误声明，均被检查器检出。摘要与 HMAC 在重置后追加数据、获取快照后继续追加的结果也在 Mac 上通过两种 GC。

### 可移植密码方案评估

[原生对照程序](../evaluation/ApplePal/portable_crypto.c) 对随托管 TLS 构建的 Mbed TLS 运行 SHA-256、PKCS5、AES、GCM、CCM、KW 和 ChaChaPoly 自测，另用和 ApplePal 相同的 HMAC-SHA256、PBKDF2、HKDF、AES-GCM 向量检查输出、错误标签和失败后的清零。macOS arm64 的两种计时配置、应用实际使用的静态归档，以及 macOS 10.9 x86_64 目标在 Rosetta 上均通过。上文旧系统表中另外八种组合完成了编译、链接和 Mach-O 版本检查，未执行。

补充验证使用另一个 IV 和非零明文，先确认正常解密，再以错误标签验证指定错误码和整个输出区清零，避免把写回全零明文误判为清零。macOS arm64 独立库自动探测、显式开启线程局部存储和强制 pthread 回退三次均通过。自动探测与显式开启使用了相同的库内容。

这些结果支持今后按算法选择基于字节输入的适配器。对接前仍须验证状态克隆、短缓冲区、错误及清零语义，并保持 Swift 与 C 的调用约定独立。当前 Apple BCL 仍通过系统接口做上述运算，Mbed TLS 自测通过不会打开托管 CCM。Linux 的 `--crypto-backend portable` 使用另一组本机接口，不能直接替代 Apple 的钥匙串、SecKey 或证书对象。该选项仍限 Linux。

## 内存映射

原来的文件映射子集无法转译 `MemoryMappedFile.OpenExisting`。现在六个 Apple 平台通过目标框架 IL 和 System.Native 实现文件映射、匿名映射、流与访问器。Unix BCL 在校验参数后对合法的命名映射请求抛出 `PlatformNotSupportedException`。旧包须包含 I/O PAL。

| 环境 | 结果 |
| --- | --- |
| macOS arm64 | [MappedOpenExisting](../evaluation/MappedOpenExisting/Program.cs) 的 12 组参数及异常、文件视图生命周期，以及 MappedFilePortable、MemoryMappedFileModes、MemoryMappedFileOverloads 的输出逐行匹配 CoreCLR |
| macOS x64 | 关闭 ILDiet 的 MappedOpenExisting 在 Rosetta 下与 CoreCLR 一致 |
| macOS arm64、iOS 27.2 arm64 模拟器安装应用 | 两种 GC 均通过 [ApplePal](../evaluation/ApplePal/Mappings.cs) 的非对齐跨页视图、写回、写时复制、匿名映射共享、只读流、释放映射后继续读取及 `leaveOpen` |
| macOS 10.9 目标，SDK 10.13 | 用精简 I/O PAL 交叉链接 i386 和 x86_64 的 MappedOpenExisting，检查部署版本、SDK 和架构。x86_64 在当前 macOS 的 Rosetta 下通过两种 GC，未在 10.9 上执行 |

ILDiet 与代码生成在选择映射和日历实现时，统一处理内部平台名 `macos`、`osx` 和 `darwin`。CLI、目标包身份与 ILDiet 的请求摘要保持原约定。RuntimePacks 的别名、托管密码与 TLS 路由、Apple 包和 Mach-O 对象检查以及 TargetProfiles 通过。对照下述五组跨平台导出，固定包括 Dn2Cpp.Runtime 在内的内置依赖程序集，生成目录仍逐字节一致。

[跨页用例](../evaluation/ApplePal/Mappings.cs)还在三页文件的第二个边界建立读写和写时复制视图，验证非零文件映射偏移，并回读第一个边界的标记，排除误写前一页。精简包在 Mac arm64 和 Rosetta x64 两种 GC 下各通过三次。32 位程序额外要求创建映射、访问器和流时分别拒绝 4 GiB 的容量或长度并给出正确的参数名。i386、ARMv6、ARMv7 仅完成编译和链接，这三条拒绝路径尚未执行。

范围限本进程可写临时目录。未测试跨应用共享、超大文件或可执行映射。

## 文件与目录

默认 `File.ReadAllText` 原先在读取带 UTF-16 字节序标记的文件时返回了错误文本。现在 Apple 目标的 File.Exists、Delete、ReadAllText、WriteAllText、ReadAllBytes 和 WriteAllBytes 通过目标 CoreLib 调用 I/O PAL。直接调用与方法委托采用同一选择。

| 能力 | 运行证据与边界 |
| --- | --- |
| [编码与异常](../evaluation/ApplePal/FileContents.cs) | macOS arm64 原生程序和关闭 ILDiet 的 macOS x64 在 Rosetta 下均与 CoreCLR 一致。覆盖 UTF-8、两种端序的 UTF-16 和 UTF-32、默认无 BOM 写入、嵌入空字符、截断序列、空文件、目录误用、缺失文件与父目录 |
| 应用内文件和时间戳 | macOS 与 Mac Catalyst arm64 的系统、Mbed TLS 两种构建及 iOS 27.2 arm64 模拟器安装应用的 Mbed TLS 构建均通过两种 GC。在临时目录检查路径、内容、路径及句柄时间戳和清理 |
| 异步和链接 | macOS arm64 的 [AsyncFiles](../evaluation/AsyncFiles) 和 [UnixLinks](../evaluation/UnixLinks) 逐行匹配 CoreCLR。覆盖异步流、随机读写、取消、硬链接、符号链接、失效链接和清理 |
| [复制和覆盖](../evaluation/ApplePal/FileContents.cs) | 在临时目录使用中文路径，检查同名拒绝、保留旧内容、覆盖与截断。macOS 10.9 x86_64 目标经 Rosetta 及 iOS 27.2 arm64 模拟器安装应用各跑两种 GC，均通过。iOS 4.0 ARMv6、7.0 ARMv7 和 ARM64 完成链接，未运行 |
| [文件监听](../evaluation/ApplePal/README.md#文件与监听) | macOS 和 Mac Catalyst arm64 每端两种 GC 各 3 轮，均通过超时恢复、创建、修改、重命名和删除。iOS 27.2 模拟器应用在两种 GC 下均按预期拒绝构造 FileSystemWatcher |
| 旧系统与公共代码 | macOS 10.9 部署、10.13 SDK 的 i386 和 x86_64 用精简 I/O PAL 链接编码与异常测试，后者在 Rosetta 上两种 GC 均通过。Windows x64、Linux x64 和 Android arm64 的相同 IL 在官方包上完成 C++ 导出，核对保留原有 File 路径，未在这三个系统运行 |

未申请额外文件权限，未验证跨应用容器、iCloud 或文件提供器。旧 SDK 的精简包需要 `--with-io`。

原版 CoreLib 的 `File.Copy` 会先尝试 `clonefile`，导致 iPhoneOS 4.0 和 9.3 SDK 无法链接。现在仅对 Apple 目标的框架 CoreLib 使用[部署版本检查](../runtime/core/platform/posix/dn2cpp_setattrlist.cpp)。若 SDK 没有声明或目标早于 macOS 10.12、iOS / tvOS 10、watchOS 3，返回 `ENOTSUP`，由 CoreLib 重试 `SystemNative_CopyFile`。三个旧 iOS 应用和 macOS 10.9 目标的镜像均不依赖 `clonefile`，现代 iOS 模拟器保留该导入。使用相同的运行时辅助程序集复核 Windows x64、Linux x64、Android arm64 的复制和编码用例，改动前后各目标生成的 C++ 和头文件逐字节相同。

文件监听复测时将预先写好的文件与新建文件分开。CoreCLR 的三次对照均观察到准备文件的创建通知被重放，因此超时用例先按待创建的文件名过滤。收紧通知顺序、修改文件名和重命名旧名称的检查后，CoreCLR 连续 10 次、macOS 与 Mac Catalyst arm64 原生应用各 6 次通过。

## 线程、事件和同步

[普通 Thread 的退出与回收](../evaluation/Apple/ThreadLifetime/README.md)在修复前发现两个独立问题。两种 GC 下都能复现两个调用者并发 `Join()` 时，后一个在原生析构函数退出前返回。另一组测试创建了 292 个普通线程，托管断言全部通过，但没有一次信号对象析构。

Darwin 现在在真正完成原生等待后才切换到共享的已完成状态。只有一个调用者接收原生句柄，其他等待者可以在原生线程退出期间超时。等待失败时保留句柄并唤醒等待者。启用 BDWGC 时，普通线程的完成信号在不可达后析构。没有被等待的线程也在此时分离句柄。线程池专用等待线程与原生附加线程保留原有的引用计数路径。

在 macOS 27.2 arm64 上，[临时导出计数](../evaluation/Apple/ThreadLifetime/check_lifetime.py)在两种 GC 下各运行 25 次。每次 807 个普通线程，615 次原生等待，190 至 192 次分离。40 次运行全部析构，另 10 次各有 1 或 3 个信号仍可达。所有已清除弱标记的信号都已析构，没有分离失败。另用临时副本模拟首次原生等待失败，核对抛出 `ThreadStateException` 后重试和重复等待均成功。

[逐目标记录](../evaluation/Apple/ThreadLifetime/Results.json)包含 12 个目标。正常导出的程序在 macOS arm64 上完成 24 次，两种 GC 各 12 次。部署到 macOS 10.9 的 x64 程序经 Rosetta 运行，iPad 模拟器 iOS 27.2 arm64 和 watchOS 27.3 arm64 模拟器均安装应用，三者各完成两次。其余八个目标只验证编译、链接、部署版本与架构，包括 iOS 4 armv6、iOS 7 armv7 与 arm64、macOS 10.9 i386，以及 tvOS 9 和 watchOS 2 的设备与模拟器。

保留的限制包括首位调用者进入原生 `join` 后，如果宿主的线程局部存储析构函数阻塞，等待时间可能超过传入的时限。此处验证的是后续调用者的 `Join(0)` 和 `Join(20)`。没有验证永久阻塞的宿主。未启用 GC 时不会回收不可达信号。如果系统分离失败，终结回调会记录错误并保留仍可连接的句柄，避免 C++ 在线程对象析构时终止进程。

Darwin 的 [ThreadPool 最小值检查](../evaluation/ApplePal/PoolMinimum.cs)同时覆盖直接调用、委托和按签名反射。`GetMinThreads` 在首次提交工作前也可读取，不启动线程。工作线程基数保留进程并发配置和硬件上限，I/O 返回 .NET 11 在 Unix 的兼容配置 1。没有额外的完成端口线程池。`SetMinThreads` 只对原配置返回 true，任何修改返回 false。`GetMaxThreads`、`SetMaxThreads` 和 `GetAvailableThreads` 仍未覆盖。

在 14 个逻辑处理器的 Mac 上，独立程序以 `DOTNET_PROCESSOR_COUNT` 为 1、2、4、65535、0、-1 启动，两种 GC 下分别返回 1、2、4、14、14、14 个基础工作线程。核对了未启动和已启动的计数、重叠的输出参数、非对齐字段及拒绝改动后的状态。锁定 [PoolCounters](../evaluation/PoolCounters/Program.cs) 的输入与依赖，Windows x64、Linux x64、Android arm64 两版编译器各自生成的 8、11、8 份头文件与 C++ 源文件逐字节相同。

原版 xUnit 2.9.3 在默认调度下用 `GetRuntimeMethod` 查找这两个方法。缺失时曾显示零项并因未处理异常退出。修复后在 macOS arm64 上设置 1、2、4 个处理器，两种 GC 各运行一次，六份 XML 均匹配 230 项清单。iOS 27.2 arm64 模拟器安装原版入口后，两种 GC 的 XML 也匹配，另一次无启动参数和附加环境变量的启动报告 230 项和退出码 0。[旧 iOS 设备入口](../evaluation/Apple/LegacyOfficial/Program.cs)仍固定串行运行，以便复现 CoreCLR 对照。

Darwin 上，线程池工作线程在未就绪的普通事件中执行阻塞式 `WaitOne` 时，现在会在等待期间登记已有的阻塞补偿。补偿线程可以连续出队，超时、唤醒或异常退出都会结束登记。原有栈数量上限保持不变。零超时、已就绪事件、任务专用循环和多句柄等待不走新增入口。补偿线程可能被保留供复用。原生库宿主仍须在卸载前释放无限等待的工作线程。

[单工作线程回归](../evaluation/Apple/PoolEvents/Program.cs)分别先入队和先阻塞，要求等待期间处理完 48 个回调，另查超时、自动复位与线程状态。macOS arm64 原实现触发 10 秒队列超时，修复后两种 GC 各连续启动 20 次通过。用同一份官方输入复测默认调度，单工作线程两轮的 xUnit 计时从 34.423、34.404 秒变为 0.044、0.037 秒。此测量仅反映这组阻塞等待。两种 GC 的 1、2、4 个处理器配置均严格匹配 230 项，iPad 模拟器的单处理器配置也通过两轮。另在 Mac 上用相同六种组合运行 [BlockingPool](../evaluation/BlockingPool/Program.cs) 和 [PoolCounters](../evaluation/PoolCounters/Program.cs)。

同一份 PoolEvents 输入也通过 macOS 10.9 目标 x64 的两种 GC（在新 Mac 的 Rosetta 上运行）。macOS 10.9 i386、iOS 4 armv6、iOS 7 armv7 与 arm64、tvOS 9 arm64 与模拟器 x64、watchOS 2 armv7k 与模拟器 i386 只检查了编译、链接、目标版本、架构与导入。未在这些旧系统上运行。

复现时 `tool` 为 WindAOT 路径，`work` 为临时目录，`minimal` 为用 `--minimal --with-io --with-crypto` 构建的 osx-arm64 外部包。

```sh
dotnet build evaluation/Apple/PoolEvents -c Release -m:1 -o "$work/pool-events"
"$tool" "$work/pool-events/PoolEvents.dll" --platform macos --abi osx-arm64 \
  --external-runtime-pack "$minimal" --min-os 14.0 --invariant-globalization true -o "$work/pool-project"
cmake -G Ninja -S "$work/pool-project" -B "$work/pool-build" -DCMAKE_BUILD_TYPE=Release
cmake --build "$work/pool-build" --target app --parallel 2
for mode in 0 1; do
  DOTNET_PROCESSOR_COUNT=1 DN2CPP_GC_INCREMENTAL="$mode" DN2CPP_GC_STATS=1 "$work/pool-build/bin/PoolEvents"
done
```

Unix 的 `EventWaitHandle` 带名称构造重载在 Apple 目标上曾无法导出。现复用 Linux 与 Apple 共有的等待实现。名称为 null 时建立本地事件，成功后才填写 `createdNew`。先校验复位模式，再拒绝包括空串在内的非空引用名称。两种 `OpenExisting` 和两种 `TryOpenExisting` 与 CoreLib 的 Unix 实现一致，求值实参后抛出平台不支持异常，保留传入的输出槽。

| 环境 | 结果 |
| --- | --- |
| macOS arm64 | [构造重载](../evaluation/BclTests/LinuxNamedEventOverloads) 的 10 组输出、四种打开方法、ThreadIds、ThreadLocalValues、UnixWaitHandles 的本地检查均与 CoreCLR 一致 |
| macOS arm64 和 x64 | [同步用例](../evaluation/ApplePal/Synchronization.cs) 验证派生事件、自动与手动复位、WaitAny、WaitAll、输出槽、SemaphoreSlim、Monitor、ThreadLocal。arm64 两种 GC 各启动 30 次通过，x64 关闭 ILDiet 在 Rosetta 下通过 |
| watchOS 27.3 arm64 模拟器 | 安装应用中上述同步用例与线程优先级、GC 栈根检查在两种 GC 下均通过 |
| macOS arm64 命名互斥锁 | 使用 [UnixWaitHandles](../evaluation/UnixWaitHandles) 和 [named_waits](../evaluation/check_linux.py) 在两种 GC 下检查 WindAOT 与 CoreCLR 互换持有者和竞争者的全部四种组合，竞争超时、递归打开和释放后复用均通过。未验证沙箱间共享 |

精简包新增了两个线程间的 64 位读写、低 32 位加法进位、仅高位不匹配和匹配时的比较交换及负数读回。Mac arm64 和 Rosetta x64 两种 GC 各通过三次。静态核对本次独立自测的 ARMv7 产物时，闭包字段位于对象偏移 16，读写调用 libSystem 的原子函数，加法按比较交换的结果重试。ARMv6 的对应操作使用同一把运行时互斥锁。尚未实测两个 32 位切片的线程调度。

公共路径另与分支起点 `71c73705` 构建的独立工具比较。固定同一份应用 IL、官方包和内置依赖 DLL 后，Windows x64 的 LegacyEvents、Linux x64 的 LinuxNamedEventOverloads 以及 Windows x64、Linux x64、Android arm64 的文件编码程序，均产生逐字节相同的 `generated` 目录。Windows 桌面把 Linux 专项程序的带选项重载当成不支持的构造，两版均拒绝导出。上述对照未在其他操作系统运行。

对带名称的派生事件和空名事件分别以 true、false 预置输出参数，每次构造失败都检查原值。macOS 和 Mac Catalyst arm64 的两种 GC 均通过。该方法在 CoreCLR 通过，包含打开和尝试打开重载的 Linux x64 独立输入完成导出。Mac Catalyst 还核对了无参数和带布尔参数的 `Console.ReadKey` 均按移动控制台约定抛出平台不支持异常。

## 进程与控制台

[旧系统版本读取](../runtime/core/platform/apple/dn2cpp_apple_os_version.inc)只处理 CoreLib 的 `NSProcessInfo.operatingSystemVersion`。该选择子在 iOS 8 和 macOS 10.10 之前不可用，检查 Mach-O 导入无法发现这种缺口。低部署目标先查询接收方支持的选择子。有该方法时继续走原始消息发送及回调，没有时在 iOS 上读取 `UIDevice.systemVersion`，在旧 Mac 上查询 CoreServices 的三个 Gestalt 产品版本分量。查询失败为 0.0.0，不以 Darwin 内核版本推断 API 是否可用。应用自己的 Objective-C 导入不变。

[原生回归](../evaluation/ApplePal/legacy_os_version.cpp)用同一对象的已实现和未实现选择子检查普通结构体返回及显式输出缓冲区。Mac arm64 和 Rosetta x64 均先由工作线程查询、再由主线程查询，强制走旧版查询均得到 27.2.0。iPad 模拟器也强制走了 UIDevice 回退。工作线程和主线程均读到预期版本，在 arm64 为 27.2.0，在 x86_64 为 26.5.0。托管 `Environment.OSVersion` 和版本比较的 macOS 10.9 目标 x64 在 Rosetta 上两种 GC 均通过。i386、iOS 4 armv6 和 iOS 7 armv7、arm64 仅完成原生测试及托管程序的编译、链接与 ABI 核对。旧系统实跑待补。[LegacyBcl](../evaluation/Apple/LegacyBcl/Program.cs) 在原有时间组中显式读取版本并检查版本比较。

```sh
xcrun clang++ -std=c++17 -Wall -Wextra -Werror -Iruntime/core \
  -DDN2CPP_APPLE_LEGACY_OS_VERSION=1 evaluation/ApplePal/legacy_os_version.cpp \
  -lobjc -framework Foundation -o "$work/legacy-version"
"$work/legacy-version"
```

Mac Catalyst 的 `Process.TotalProcessorTime` 原先被替换成默认值，在计算两秒后仍为零。所有 Apple 目标现在执行目标 BCL 的原始方法体。[应用检查](../evaluation/ApplePal/Processes.cs) 只访问自身进程。

| 环境 | 验证范围 |
| --- | --- |
| macOS arm64 命令行 | [ProcessTimes](../evaluation/ProcessTimes) 验证自身和子进程的用户态、内核态、总时间和采样一致性。[UnixProcess](../evaluation/UnixProcess/check.py) 验证参数、环境隔离、工作目录、标准流、退出码、ENOENT 以及 FIFO 和 socketpair 在阻塞、非阻塞、读写压力下的八种行为，输出均与 CoreCLR 一致 |
| macOS arm64 终端 | [check_process.py](../evaluation/ApplePal/check_process.py) 的处理器数量与线程优先级，以及 UnixConsole 的重定向、信号、窗口大小和终端还原检查均通过 |
| Mac Catalyst arm64 | 独立进程计时回归与 CoreCLR 一致，应用内两种 GC 均确认进程 ID、CPU 时间推进及各分量相加的一致性。未测试派生子进程 |
| iOS 27.2 模拟器安装应用 | 两种 GC 下进程 ID 与环境值相同。总、用户及内核 CPU 时间和启动时间均按该平台的实现抛出 `PlatformNotSupportedException` |

没有在移动沙箱中尝试启动外部进程，也未验证其他应用的信息访问权限。终端与移动控制台的行为不同，见[移动控制台边界](#移动控制台和文件监听的边界)。

## 全球化与日历

`Calendar.CurrentEra` 原先在 Apple 目标返回不变日历的纪元，显式指定令和年号能通过的日期在使用当前纪年时换算错误。已恢复 `CalendarData.GetCalendarCurrentEra` 与 `JapaneseCalendar.IcuGetJapaneseEras` 的目标程序集逻辑。macOS 使用现有的 ICU 可用性检查。其余 Apple 目标沿用 Foundation 混合模式。显式 `--invariant-globalization true` 仍优先。

- [纪年测试](../evaluation/ApplePal/Eras.cs)检查 2019 年 4 月 30 日和 5 月 1 日的年号、年数、名称，以及当前纪年与目标日历最新纪年的等价性。macOS 和 Mac Catalyst arm64 独立程序匹配 CoreCLR，iOS 27.2 arm64 模拟器进程通过两种 GC。关闭 ILDiet 的 macOS arm64 应用和 tvOS 27.2 arm64 模拟器安装应用也通过两种 GC。
- macOS arm64 的 CultureOrdering 和 CultureCalendars 输出与 CoreCLR 一致。主程序另查 Unicode 规范化、德语和瑞典语排序、中日文日期往返及本地时区换算。混合模式对 `NumericOrdering` 抛出平台不支持异常。系统数据版本会影响可用文化、显示名和历法，未穷举这些差异。
- [时区检查](../evaluation/ApplePal/TimeZones.cs)以 2024 年的洛杉矶和加德满都为例。检查冬夏偏移、跳时拒绝、重复时刻的两种偏移与默认 UTC 换算、UTC+05:45 的 100 纳秒精度往返及未知标识。macOS arm64 分别以 UTC、洛杉矶和加德满都为进程时区，CoreCLR 和原生程序均通过。两种 TLS 构建和两种 GC 还在 iOS 27.2 arm64 模拟器的安装应用中通过。未在运行中切换设备系统时区。
- [不变模式](../evaluation/AndroidGlobalization)在 macOS arm64、iOS 模拟器 arm64 通过。两者的 PAL 导入表与最终镜像均无全球化符号。完整包的链接命令仍列出静态归档。另用没有全球化归档的精简 I/O 包，交叉链接 macOS 10.9 的 i386 和 x86_64 目标，后者在 Rosetta 下通过两种 GC。

## Socket 和框架 HTTP

[应用内网络检查](../evaluation/ApplePal/Sockets.cs)在回环地址上验证 UDP 的空集合轮询、就绪过滤、来源、消息负载、目的地址和接收接口。另在支持 Unix 域套接字时实际绑定、连接、收发、关闭写端和检查路径清理。使用相对路径避免模拟器容器路径超长，随后恢复工作目录。禁用该能力时验证端点构造被拒绝。

| 环境 | IPv4 和 IPv6 UDP | Unix 域套接字 |
| --- | --- | --- |
| macOS、Mac Catalyst arm64 独立进程 | 两者通过 | 与 CoreCLR 相同，绑定、传输和清理通过 |
| iOS 27.2 arm64 模拟器安装应用 | 两种 GC 均通过 | 目标 BCL 明确报告不可用，构造抛出平台不支持异常 |
| watchOS 27.3、visionOS 27.3 arm64 模拟器安装应用 | 两种 GC 均通过 | 这两种模拟器上实际绑定、传输和清理通过。真机沙箱权限未验证 |

macOS arm64 的下列原生程序均与 CoreCLR 输出逐行相同。

- [UnixSockets](../evaluation/UnixSockets) 和 [SocketEvents](../evaluation/SocketEvents) 包括本机 DNS 同步与异步解析、管道取消和重连、TCP、文件发送、UDP 包信息、Unix 域套接字、异步接受取消、事件参数复用及 EOF。
- [HttpLoopback](../evaluation/HttpLoopback) 通过单个连接验证重定向、响应头、二进制 POST、复用和取消。[HttpCallback](../evaluation/HttpCallback) 与 [UnixHttpCallback](../evaluation/UnixHttpCallback) 覆盖流回调、分块、尾部字段、取消、异常和 Unix 域 HTTP。

测试不依赖外网。未验证局域网访问授权、蜂窝网络、组播、网络切换、后台挂起或代理。iOS 和 tvOS 的目标 BCL 主动禁用 Unix 域套接字，不能以模拟器底层是否能创建描述符判断可用性。

### 框架 HTTP/2

[独立框架客户端](../evaluation/ApplePal/README.md#验证框架-http2)和下文的 curl 使用同一个 Node 回环服务端。两者都要求精确版本，核对 98,317 字节二进制 POST 及倒序回包。HTTPS 还要核对双端实际的 HTTP 版本、TLS 版本、SNI 与 `h2` 协商。下表为 macOS arm64 每种 GC 的结果。

| 客户端 | 明文 HTTP/2 | 仅 TLS 1.2 的服务端 | 仅 TLS 1.3 的服务端 |
| --- | --- | --- | --- |
| 系统 SslStream | 通过 | 默认设置下两种身份通过、五组证书拒绝通过 | 仅在客户端显式启用 Network.framework 后两种身份通过、五组证书拒绝通过 |
| 托管 Mbed TLS | 通过 | ALPN 不受支持，明确拒绝 | ALPN 不受支持，明确拒绝 |

系统组与 CoreCLR 的 15 项输出一致。拒绝分别要求链不完整或根不受信、名称不匹配、时间无效和用途错误。Mbed TLS 组要求 `PlatformNotSupportedException` 提及 ALPN，服务端未完成握手，未收到请求。两组均无版本降级。单独保留系统原始环境的对照中，客户端允许 TLS 1.2 和 1.3，连接仅提供 TLS 1.3 的服务端时报告 `bad protocol version`。该组原版 .NET 和 WindAOT 行为一致，未计作证书验证通过。未改变系统开关默认值。

[iPad 模拟器应用](../evaluation/ApplePal/README.md#从已安装的模拟器应用验证-http)复用上述断言，核对容器中实际使用的公开根与进程 GC 模式。iOS 27.2 arm64 和 iOS 26.5 x86_64（Rosetta）在两种 GC 下各通过 [92 项](../evaluation/Apple/HttpResults.json)。每个目标包括系统框架 30 项、托管 Mbed TLS 6 项、精简包 curl 56 项。服务端各收到 28 个正确请求，60 项证书错误和 4 项 ALPN 拒绝均未发出 HTTP 请求。该组未在真机运行。

### 可选 curl 传输

`--portable-http` 使用独立的 curl 传输。HTTPS 默认使用嵌入的 CA 证书包，测试进程可经 `DN2CPP_HTTP_CAINFO` 指定一份完整替代 PEM。没有改动用户信任库，也未关闭主机名或证书验证。此路径不接受任意托管证书策略和流回调。需要按请求定制证书策略时使用支持该策略的框架传输。

[设备内 HTTPS 回环](../evaluation/Apple/LEGACY.md#设备内-https-回环)不依赖 Mac 服务端。测试应用每次在内存中生成独立身份，用 `localhost` 请求正文，再核对访问同一服务的 `127.0.0.1` 被证书名称检查拒绝。第一版在模拟器上遇到客户端已拒绝证书、测试服务端仍在写最后一个握手消息而收到 `EPIPE` 的情况。现在服务端合并发送首轮 TLS 1.2 消息，客户端必须报告名称错误，服务端必须收到致命告警。iOS 27.2 arm64 和 iOS 26.5 x86_64 两个 iPad 模拟器各 13 次冷启动通过，含两种 GC 各 6 次及无额外环境变量启动 1 次。每次都检查了沙箱内临时证书的清理。[逐目标记录](../evaluation/Apple/LegacyHttps/Results.json)还包括 Mac arm64 和 Rosetta 各 6 次启动，三份旧 iOS 设备包仍待真机验证。

在 macOS arm64 上与 `--tls-provider mbedtls` 一同构建，通过 HTTP/1.1 重定向、响应头、二进制 POST、取消、连接复用，以及流回调在连接前被拒绝的检查。[独立 HTTPS 对照](../evaluation/ApplePal/README.md#验证可选-curl-传输)用 TLS 1.2 和 1.3 分别验证 7 组，每种 GC 各通过 14 组。RSA 和 ECDSA 身份经中间 CA 签发，服务端检查协议、SNI、方法及路径。嵌入证书包不信任临时根、替代根错误、名称不匹配、过期、仅客户端用途这五种情况下，客户端报告证书错误，服务端均未收到 HTTP 请求。

使用 `--tls-provider disabled` 另测时，服务端只记录到明文 GET 和返回重定向的两次连接。直接访问 HTTPS、重定向至 HTTPS 及不受支持的托管策略均失败。仅测试了本机回环，未测 HTTP/3、外部代理和系统钥匙串对 curl 的影响。

只传 `--portable-http` 时，托管 TLS 仍为 `system`。curl 使用的 Mbed TLS 同样经 Security 框架取熵，不要求应用打开随机设备文件。macOS arm64 和部署到 10.9 的 x86_64（Rosetta）均在两种 GC 下各通过 14 项 HTTPS 对照。使用各自的真实静态库另验系统取熵和错误传播。10.9 i386 完成链接。三个目标的归档均含 `SecRandomCopyBytes` 导入且未编入默认平台取熵函数。10.9 的两个目标也复核了时钟导入。

进一步使用同一个 Http.dll 对比三组 curl 客户端。arm64 保留默认托管后端和显式选用 Mbed TLS 各一组，10.9 x86_64 目标经 Rosetta 运行默认组。每组在两种 GC 下分别通过 HTTP/1.1 的 14 项与 HTTP/2 的 14 项。后者要求实际协商 `h2`，双向传送并逐字节核对 98,317 字节正文，十个证书错误均在服务端收到请求前中止。此处 ALPN 由 curl 使用，托管 Mbed TLS 的 `SslStream` 仍不接受 ALPN 设置。未测多路复用。

[静态库宿主](../evaluation/ApplePal/README.md#静态库宿主)曾因响应文件遗漏 Security 和 SystemConfiguration 而链接失败。现在从实际选中的 curl 与 Mbed TLS 目标传递框架，源码构建和导入已有运行库的清单一致。在 macOS arm64 默认包上，`system` 和 `disabled` 各用 `.a` 和 `.rsp` 链接成功，前者在两种 GC 下各通过 14 项 HTTP/2 正反例。此项未测移动静态库宿主。

## 反射与裁剪

[应用内反射检查](../evaluation/ApplePal/Reflection.cs)构造闭合泛型，读取自定义特性，实例化对象，调用泛型方法和委托，复用 `MethodInvoker`。被调用方法会触发 GC，检查按引用参数写回及溢出时 `TargetInvocationException` 的内部异常。独立程序的输出与 CoreCLR 一致，macOS arm64 应用通过两种 GC。

macOS arm64 的 GenericReflectionCalls（显式传入项目的 `rd.xml`）、ReflectionInvokers、ReflectionBaseMethods、MappedMethods、MappedConstructors、MethodAttributes 和 AssemblyAttributes 均在两种 GC 下与 CoreCLR 的输出和返回码相同。[ReflectionDiscovery](../evaluation/ReflectionDiscovery)需区分两种契约。默认严格模式传入 `strict`，包括裁剪后缺失元数据的 6 项预期均通过。显式 `--reflection-discovery retained`、无运行参数时，11 项均通过。两种模式都返回 100。用默认生成参数运行要求保留元数据的整套用例会失败。

同一检查还比较直接读取、反射调用 getter、创建委托及读取属性四条路径的 `RuntimeFeature.IsDynamicCodeSupported` 和 `IsDynamicCodeCompiled`。macOS arm64 上的 WindAOT 在系统和 Mbed TLS 配置、两种 GC 下均报告两个 false，独立 CoreCLR JIT 对照的两项均为 true。[InterpreterDelegates](../evaluation/InterpreterDelegates)、[PropertyExpressions](../evaluation/PropertyExpressions) 和 [ExpressionOperators](../evaluation/ExpressionOperators) 的 macOS arm64 原生运行在两种 GC 下均与 CoreCLR 输出及退出码一致。

以上结论只覆盖生成时保留的元数据、可达实例化及这些表达式用例。不能据此推断支持 JIT、Reflection.Emit 或任意运行时泛型组合。

以 `--verbose` 核对 `LegacyBcl` 的导出诊断时，唯一返回默认值的 QCall 是 `DebugDebugger_IsManagedDebuggerAttached`，结果固定为 false。上述反射检查不依赖这个返回值。未据此验证托管调试器。

## 精简 I/O PAL

[旧 iOS 合包测试](../evaluation/Apple/LEGACY.md#一个应用检查两组结果)将带网络与 CommonCrypto 的自测和 230 项官方用例放在同一应用中。三份输入分别在 CoreCLR 上完成两轮。[合包记录](../evaluation/Apple/LegacySuiteResults.json)中，Mac 和 iPad 模拟器复用相同托管输入编译到各自的 64 位目标。17 次原生运行各通过 20 或 22 组自测及 230 项官方用例，含三次未额外设置环境变量的模拟器启动。macOS i386 通过链接与 ABI 检查。分别让日志、XML 和总记录不可写，再分别阻止三个旧文件备份，CoreCLR 和原生程序均拒绝这六种故障。三份未签名 IPA 的完整性、导入、SDK 及 ABI 已核对，ARMv7 的 11 个初始化指针均保留 Thumb 位。尚未在旧 iOS 真机运行。此前的 [iPad mini 4 验证](../evaluation/Apple/LEGACY.md#ipad-mini-4-真机验证)覆盖 BclAbi。

[机器可读记录](../evaluation/Apple/LegacyBclResults.json)区分设备、模拟器、Mac 与原生检查。应用输入、目标映像、未签名包和日志的摘要分别记录。

面向旧 iOS 的 [LegacyBcl 测试包和复现步骤](../evaluation/Apple/LEGACY.md#旧-ios-的托管-bcl-测试)把检查延伸到 UIKit 中实际运行的文件、线程、反射、内存映射、随机数和回环网络。基础版 12 组和网络版 18 组都已在现代 iPad 模拟器以两种 GC 实跑。iOS 4.0 ARMv6、7.0 ARMv7、7.0 ARM64 三个设备包只验证到未签名 IPA。此前 iPad mini 4 的真机记录只涉及 `BclAbi`。

由[固定源码和工具链](../tools/Bcl/Apple/README.md#历史-sdk-的基础接口)显式使用 `--minimal --with-io` 重建。保留原来的基础包、完整包和最低系统版本设置。两种单调计时入口、墙钟、文件时间、线程、低级监视器和动态库查询都进入精简 I/O 包。Socket 取决于 SDK 的 kqueue、网络接口和数据包信息 API。跨进程互斥的上游占位实现返回错误。

2027-01-02 对下表的九个切片核对了每个 Mach-O 对象、部署版本、SDK、全成员强制链接、外部包清单及原生导入。另逐个链接[独立 C 程序](../evaluation/ApplePal/legacy_io.c)。各切片均无 `clock_gettime`、`utimensat` 或 `futimens` 导入。移动端无 `fork`、`vfork`、`execve` 或 `sendfile` 导入。

| 目标和部署版本 | SDK | 每切片两个归档的对象总数 | 连接路径 | C 程序 |
| --- | --- | ---: | --- | --- |
| macOS 10.9 i386、x86_64 | 10.13 | 33 | `connect`，无 `connectx`、`disconnectx` | i386 链接，x86_64 在当前主机的 Rosetta 运行 |
| iOS 4.0 ARMv6 | 4.0 | 32 | `connect`，IPv6 使用 RFC 2292 | 链接，线程 ID 走 Mach |
| iOS 7.0 ARMv7、ARM64 | 9.3 | 32 | `connect`，无 `connectx`、`disconnectx` | 链接 |
| tvOS 9.0 ARM64、模拟器 x86_64 | 9.2 | 32 | `connectx` | 链接 |
| watchOS 2.0 ARMv7k、模拟器 i386 | 2.2 | 32 | `connectx` | 链接 |

x86_64 上直接检查了两个线程的 ID 区别、低级监视器超时、系统时间与单调计时单位、kqueue 的建立和关闭，以及 `SystemNative_Connectx` 在普通连接时将已发送字节数从非零哨兵改写为零，随后验证恰好收到一个字节和 EOF。此处未在历史系统上开机执行。示例假设 `external` 指向上述 x64 外部包，`tc` 为含 ld64-305 的 Command Line Tools 10.13 目录。

精简 PAL、Mbed TLS 和 nghttp2 共同使用[同一份 Darwin 纳秒换算](../runtime/core/platform/apple/dn2cpp_apple_monotonic.h)。合并重复实现后重新生成并验证上表九份外部包，逐一抽取 `libaotminipal.a` 的 `legacy_ticks.o` 与对应原件比较，全部逐字节一致。九个 C 程序重新链接，x86_64 再次通过运行检查。

```sh
libs="$external/targets/osx-x64/native"
xcrun clang -target x86_64-apple-macos10.9 -isysroot "$tc/SDKs/MacOSX10.13.sdk" \
  -fuse-ld="$tc/usr/bin/ld" -mlinker-version=305 -Werror=unguarded-availability \
  -Wl,-fatal_warnings -std=c11 -DCHECK_PLAIN_CONNECT evaluation/ApplePal/legacy_io.c \
  "$libs/libSystem.Native.a" "$libs/libaotminipal.a" \
  -framework Foundation -framework CoreFoundation -framework Security -o "$work/legacy-io"
"$work/legacy-io"
```

只有部署目标早于 `connectx` 且已包含网络接口时才传 `-DCHECK_PLAIN_CONNECT`。其余切片检查线程和时钟接口。旧 iPhoneOS 4.0 SDK 构建 ARMv6 的 C 归档时需为链接器指定 `-nodefaultlibs -lgcc_s.1 -lSystem`。完整应用还需要[匹配的 C++ 静态库](../evaluation/Apple/LEGACY.md)。

再用同一批精简包和 `--invariant-globalization true` 导出托管程序。macOS 10.9 目标的 [UnixSockets](../evaluation/UnixSockets) 在 i386、x86_64 都链接成功，后者在 Rosetta 下两种 GC 的全部输出与 CoreCLR 相同。iOS 7.0 两种架构、tvOS 9.0 和 watchOS 2.0 的设备与模拟器用 [Sockets](../evaluation/ApplePal/Sockets.cs) 单独构建，核对 Socket 和事件端口导入。iOS 4.0 ARMv6 使用[同步](../evaluation/ApplePal/Synchronization.cs)和[内存映射](../evaluation/ApplePal/Mappings.cs)子集。上述移动目标只做链接和检查。设备包核对未签名 IPA 内容，旧模拟器包使用本地临时签名。watchOS 同时核对 WatchKit 外壳和扩展中的实际代码。ARMv7 编译器报告 64 位原子操作在四字节对齐处可能较慢，未在设备上测量。

iPhoneOS 9.3、AppleTVOS 9.2 和 WatchOS 2.2 的设备 SDK 缺少 `net/if_types.h`。增加[结构与链接探测](../tools/Bcl/Apple/io.cmake)后，四个设备切片各新增四个对象，原有 28 个对象摘要未变，独立重建的归档一致。接口地址和单接口统计可以链接。固定版源码在缺少 `netinet/tcp_var.h` 时，TCP、UDP、IPv4、ICMPv4/v6 全局统计和四个连接或监听查询均返回错误。当时的 iPhoneOS 4.0 包只有 26 个对象，后续单独验证了它的 Socket 路径。

[接口类型与布局检查](../evaluation/ApplePal/legacy_interfaces.c)在上述九个目标均通过链接，在 macOS x86_64 的 Rosetta 上执行，验证类型映射、回环地址、索引和 MTU。可用上方命令替换 C 源文件并去掉 `-DCHECK_PLAIN_CONNECT` 复测。[回环接口回归](../evaluation/ApplePal/Interfaces.cs)在 macOS 和 Mac Catalyst arm64 的独立原生程序上匹配 CoreCLR。精简 macOS 10.9 的 i386 通过链接，x86_64 两种 GC 在 Rosetta 上匹配 CoreCLR。检查接口索引、MTU、回环地址、前缀、字节计数以及不能获取 DHCP 状态和发送丢弃计数时的异常。不记录主机适配器列表或非回环地址。

当查询期间网络接口消失时，精简包只遍历 `sysctl` 实际返回的完整记录。首次以此修复重建九个切片时，入口数不变，九个 I/O 程序和当时八个带网络的接口程序通过链接。macOS 10.9 目标另链接[受控返回值测试](../evaluation/ApplePal/legacy_interface_records.c)，i386 未运行，x86_64 在 Rosetta 上通过空列表、截断、无匹配、忽略地址记录、选择正确接口和零记录长度检查。测试程序单独替换 `sysctl`，实际回环测试使用系统接口。均未修改 SDK 或上游源码。

精简 macOS 包不能直接导出默认 [HttpLoopback](../evaluation/HttpLoopback)。补齐 `SystemNative_GetNativeIPInterfaceStatistics` 后，在 x86_64 上复测，导出明确报告缺少 `libSystem.Net.Security.Native.a` 的 `NetSecurityNative_AcceptSecContext`。完整包的同一程序还保留了 Apple 加密和 GSS 依赖。未用空实现绕过导入检查。

### 旧版 iOS 收包接口

iPhoneOS 4.0 SDK 单独包含 `net/if.h` 会因缺少套接字结构而失败。它也只提供 RFC 2292 的 IPv6 数据包信息接口。`--minimal --with-io` 优先使用 RFC 3542。只有常规探测失败、iOS 部署版本至少为 4.0 且 DNS、kqueue、收发消息、地址和接口查询等旧 API 通过编译链接时，才选择旧路径。IPv6 用 SDK 的 `IPV6_PKTINFO` 开启接收并识别控制消息。IPv4 沿用固定版 `IP_RECVDSTADDR` 和按地址查询接口的代码，跳过缺失地址、地址长度不足或无名称的记录。全局协议统计仍受 SDK 限制。

ARMv6 的 I/O 包新增六个网络对象。与改动前的归档逐项比较，原有的 26 个对象及可选密码对象均逐字节相同，iOS 7 ARMv7 和 macOS 10.9 x64 两个对照包的所有对象也未变化。[收包测试](../evaluation/ApplePal/legacy_packets.c)和 [I/O 测试](../evaluation/ApplePal/legacy_io.c)在 iOS 4.0 目标链接成功。前者分别核对套接字选项、控制消息、应用数据、地址、端口与回环索引。可在上面的 C 链接命令中替换测试源，ARMv6 的收包测试使用 `-DCHECK_RFC2292`，其他八个目标不加该宏。

真实收发在当前 Mac arm64 和 Rosetta x64 上执行。常规包使用 RFC 3542。另用仅供测试的 PAL 副本选择 RFC 2292，编译时隐藏较新的 IPv4 数据包信息声明，两组均通过。套接字和接口查询使用真实的系统调用。旧设备只做了未签名应用打包和检查，详见 [ARMv6 设备探针](../evaluation/Apple/LEGACY.md#armv6-网络测试)。

macOS arm64 和 iOS 27.2 arm64 模拟器还使用上述旧路径的对照包实跑 `LegacyBcl`，包含 DNS、TCP、UDP、HTTP 和接口查询，两种 GC 各通过 20 组。iOS 4.0 ARMv6 的设备 IPA 检查了这组调用的实际导入。另重建不含 CommonCrypto 的同目标 I/O 包，两个基础归档的 32 个对象内容不受密码开关影响。

### 精简包的安全随机数

旧包的 System.Native 已有安全随机数，.NET 11 Apple 版 `RandomNumberGenerator` 却导入另一个模块。仅当 Apple 加密归档整体缺失、该模块只请求 `AppleCryptoNative_GetRandomBytes`，且调用均来自已核实的框架程序集并符合 C 签名时，按应用编译[既有适配器](../runtime/core/platform/posix/dn2cpp_apple_crypto_random.cpp)。它调用经校验的 `SystemNative_GetCryptographicallySecureRandomBytes`，精简包由 Security 的 `SecRandomCopyBytes` 提供熵。真实加密归档缺符号仍报错。

上表九个外部包通过[随机数导入正反例](../evaluation/RuntimePacks/Program.cs)。没有适配声明、错误模块、附加摘要导入和显式托管 Mbed TLS 均按预期被拒绝。macOS 10.9 x86_64 目标在 Rosetta 上还通过了[原生错误传播测试](../evaluation/ApplePal/legacy_random.cpp)，包括模拟系统随机源失败和无效参数。托管 `Fill` 的空跨度、切片边界、`GetBytes` 和 `GetInt32` 在两种 GC 下通过。iOS 三种旧切片仅完成链接和导入检查。

```sh
dotnet run --project evaluation/RuntimePacks -c Release -- --apple-minimal "$external"
xcrun clang++ -std=c++11 -target x86_64-apple-macos10.9 -isysroot "$tc/SDKs/MacOSX10.13.sdk" \
  -nostdinc++ -isystem "$tc/usr/include/c++/v1" -fuse-ld="$tc/usr/bin/ld" -mlinker-version=305 \
  evaluation/ApplePal/legacy_random.cpp runtime/core/platform/posix/dn2cpp_apple_crypto_random.cpp \
  "$libs/libSystem.Native.a" "$libs/libaotminipal.a" -framework Security -framework Foundation -o "$work/random"
"$work/random"
```

### 精简包的 CommonCrypto

[构建器](../tools/Bcl/Apple/README.md#历史-sdk-的基础接口)可显式选择 `--minimal --with-crypto`。它复用锁定的 .NET 11 HMAC、对称密码与 PBKDF2 代码，随机数走 `SecRandomCopyBytes`。[摘要适配器](../tools/Bcl/Apple/legacy_digest.c)使用 CommonCrypto，保留原有 Swift 调用约定、快照、克隆、重置和错误返回值。无需修改系统密钥库。仅该精简路径无需链接 Network、CryptoKit 和 Swift 运行库。

| 部署目标 | 加密模块的导入匹配 | 归档与原生测试 |
| --- | --- | --- |
| iOS 4.0 ARMv6 | 17/116 | 系统随机数、摘要和 HMAC。设备 SDK 4.0 验证链接 |
| iOS 7.0 ARMv7、ARM64，tvOS 9 ARM64 和 x64 模拟器，watchOS 2 ARMv7k 和 i386 模拟器 | 22/116 | 增加对称密码和 PBKDF2，检查链接与导入 |
| iOS 15 arm64、x64 模拟器 | 22/116 | SDK 27.3 检查链接与导入 |
| macOS 10.9 i386、x64，14 arm64 | 22/131 | i386 仅链接。x64 通过 Rosetta、arm64 本机通过下列原生测试 |

[独立调用方](../evaluation/ApplePal/legacy_digest.c)链接上述 12 份真实归档，检查 MD5、SHA-1、SHA-256、SHA-384、SHA-512 的已有接口，包括空输入、已知答案、非消耗快照、克隆、复用、短缓冲区与非法参数。兼容性测试不改变证书接受规则。每份归档经 `-force_load` 链接，检查最终依赖，未在旧 iOS 设备运行。

```sh
# libs 指向上述 osx-arm64 外部包的 targets/osx-arm64/native
xcrun clang -std=c11 -target arm64-apple-macos14.0 -Werror=unguarded-availability \
  -isysroot "$(xcrun --sdk macosx --show-sdk-path)" -Wl,-fatal_warnings \
  evaluation/ApplePal/legacy_digest.c -Xlinker -force_load -Xlinker \
  "$libs/libSystem.Security.Cryptography.Native.Apple.a" -framework Security -o "$work/digests"
"$work/digests"
dotnet run --project evaluation/RuntimePacks -c Release -- --apple-minimal "$external"
```

[导入回归](../evaluation/RuntimePacks/Program.cs)覆盖上述 12 份精简密码包和 9 份原有 I/O 包。前者校验真实的随机数、摘要与 HMAC 导入，拒绝缺失的 AES-GCM 和证书导入。两者均拒绝 `--tls-provider mbedtls`。托管链和流仍需完整 Apple PAL 创建证书和密钥。仅有同名归档不满足该条件。

应用层的 [LegacyBcl 密码测试](../evaluation/Apple/LEGACY.md#加测系统密码运算)分别调用真实的 SHA-256、HMAC 和可选 PBKDF2、AES-CBC。macOS arm64 本机及 iOS 27.2 arm64 模拟器安装应用在两种 GC 下均通过 14 组基础检查和 22 组扩展检查，包含各自的既有 I/O 测试。旧 iOS 的三种设备架构仍仅核对到未签名包。

### 旧版 HTTP 计时器

精简 macOS 包可显式选择 `--portable-http --tls-provider disabled` 运行明文回环。此前该组合在 10.9 目标上可以链接，但 nghttp2 含有无保护的 `clock_gettime` 弱导入。现在 nghttp2 和 Mbed TLS 共用按部署目标探测的单调时钟，分别取秒和毫秒。在 10.13 SDK 上为 10.9 i386、x86_64 重新导出 [HttpLoopback](../evaluation/HttpLoopback)，检查归档和最终映像都没有该导入。x86_64 在 Rosetta 上的两种 GC 均匹配 CoreCLR，流回调按预期在连接前被拒绝。[单独的计时测试](../evaluation/ApplePal/legacy_http_clock.c)直接链接同一份 nghttp2 归档，在 x86_64 上核对秒数和递增。i386 仅链接。此组只测明文 HTTP，另见[启用 HTTPS 时的 HTTP/2 传输](#可选-curl-传输)。

```sh
# build 为该导出的 CMake 构建目录。tc 和 work 同上。
xcrun clang -target x86_64-apple-macos10.9 -isysroot "$tc/SDKs/MacOSX10.13.sdk" \
  -fuse-ld="$tc/usr/bin/ld" -mlinker-version=305 -Werror=unguarded-availability \
  -Wl,-fatal_warnings -std=c11 -Ithird_party/nghttp2/lib -Ithird_party/nghttp2/lib/includes \
  evaluation/ApplePal/legacy_http_clock.c "$build/native/runtime/libdn2cpp_nghttp2.a" \
  -o "$work/http-clock"
"$work/http-clock"
```

进一步启用默认 TLS 配置导出 `LegacyBcl` 时，旧 SDK 还暴露了两处问题。curl 的计时器可能选中部署目标没有的弱符号，TCP Fast Open 可能引入 `connectx` 和旧链接器无法提供的可用性检查。单调时钟探测失败时，curl 使用自己的 Mach 时钟。低于 macOS 10.11 或 iOS 9 时，仅在 curl 的套接字和选项文件中关闭这项快速连接优化，仍使用普通 `connect`。这两处改动均保留 TLS 和证书验证逻辑。

[归档检查](../evaluation/ApplePal/check_legacy_http.py)覆盖了 macOS 10.9 x64、iOS 7 ARMv7 和 ARM64，及 iOS 15 arm64 模拟器部署目标。前三者的 curl、nghttp2 和 Mbed TLS 都导入 Mach 时钟，无 `clock_gettime`，curl 没有 `connectx`，Mbed TLS 使用 `SecRandomCopyBytes`。检查归档可覆盖被最终链接裁掉的对象。旧 iOS 自测程序的回环只发送明文 HTTP。现代模拟器单独检查了 HTTPS，旧系统的 HTTPS 运行仍待验证。

```sh
python3 -B evaluation/ApplePal/check_legacy_http.py "$project" "$build"
```

同一 [Http.dll 客户端](../evaluation/PortableTLS/Managed/Http) 另在 tvOS 9.0（SDK 9.2）和 watchOS 2.0（SDK 2.2）使用精简外部包与 `--portable-http` 验证。tvOS 的 arm64、x86_64 和 watchOS 的 armv7k、i386 都通过[链接和归档检查](../evaluation/Apple/HttpResults.json)。四个目标的三份归档都使用 Mach 时钟，TLS 使用 Security 随机源。设备 IPA 未签名，模拟器应用为本地临时签名。watchOS 另核对 WatchKit 外壳及扩展的 ABI。均未在这些系统上运行。
