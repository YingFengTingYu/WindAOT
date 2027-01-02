# Windows 打包应用的 BCL 与原生运行时

同一架构的桌面和打包应用读取同一份[锁定的 .NET 11 实现](BCL.md)。实际可用范围还取决于生成代码、应用分区、导入库、包清单和设备系统。下面按应用模型列出具体调用路径。`已接入` 表示 WindAOT 有相应实现，`部分` 表示仅覆盖列出的用法，`未接入` 表示 WindAOT 缺少该能力，`分区缺失` 指目标应用分区缺少列出的原生入口。每项的运行证据另列。

## 目标和证据范围

| 应用模型 | 本次检查的 SDK 和 CPU | 编译分区与输出 | 已有运行证据 |
| --- | --- | --- | --- |
| UWP | 10.0.26100.0 的 x86、x64、ARM64，10.0.22621.0 的 ARM32 | `WINAPI_FAMILY_APP`，AppX | Windows 11 的 x86、x64 和 [Windows 10 ARM32 来宾](../evaluation/WindowsApps/ArmLab/README.md)。ARM64 和 Mobile 专项目标仅交叉构建 |
| Windows Store 8.0 | 8.0 的 x86、x64、ARM32 | `WINAPI_FAMILY_APP`，AppX | Windows 11 的 x86、x64 和 Windows 10 ARM32 来宾。未在原版 8.0 或 RT 激活 |
| Windows Store 8.1 | 8.1 的 x86、x64、ARM32 | `WINAPI_FAMILY_APP`，AppX | Windows 11 的 x86、x64 和 Windows 10 ARM32 来宾。未在原版 8.1 或 RT 激活 |
| Windows Phone 8.0 Modern Native | Phone 8.0 的 x86、ARM32 | `WINAPI_FAMILY_PHONE_APP`，XAP | 部分 ARM32 程序在 [WPR 兼容层](../evaluation/WindowsApps/PhoneRunner.md)执行。未验证手机安装或 XDE |
| Windows Phone 8.1 WinRT | Phone 8.1 的 x86、ARM32 | `WINAPI_FAMILY_PHONE_APP`，AppX | 交叉构建。未验证手机安装或 XDE |

表中运行证据按平台汇总，不能推及每个 API。本轮 x86、x64 执行记录区分[无包身份的桌面对照](../evaluation/WindowsApps/console_host.py)与 Windows 11 10.0.26300.0 的[签名包激活](../evaluation/WindowsApps/Signed.md)。后续回执另查进程令牌，分别记录 Main 结果和系统退出码。ARM32 来宾运行签名 AppX，独立记录包身份、令牌、Main、进程退出和卸载。Phone 的 x86 对应模拟器目标。这里排除 Silverlight、XNA、手机 CLR 和桌面全信任扩展。UWP 的 `universal`、`desktop`、`mobile` 是清单设备族，不能据此把应用切换到 Win32 桌面分区。

### 如何读 SDK 记录

[可复现的 SDK 探针](../evaluation/WindowsApps/Capabilities/sdk.py)在 14 组目标上检查 201 个原生名称，并从 6 份 [Windows.winmd](../evaluation/WindowsApps/Capabilities/winmd.ps1) 查找 30 个成员。每个 CPU 分别核对头文件和库，WinMD 按 SDK 区分。[逐项结果](../evaluation/WindowsApps/Capabilities/sdk.json)的 `nativeTargets` 给出每行三字符组的目标顺序，`winmdTargets` 给出每行 `Y` 或 `-` 的 SDK 顺序。

| 标记 | 含义 |
| --- | --- |
| 第一位 `H` | 对应前端按应用分区能对该名字取地址。也可能是头文件内联适配器。`inputs[目标].missingHeaders` 记录所选 SDK 和 CRT 缺少的候选头文件 |
| 第二位 `L` | 在 `inputs[目标].libraries` 列出的目标架构库中找到代码导入。其他候选库及其精确匹配情况见 `otherLibraries`、`otherSymbols` |
| 第三位 `A` | 至少一个选中库的目标 DLL 和导出名符合清单，含 Phone `PublicAPI` 的 `AcceptAll`。`n` 表示只找到同名清单项，`?` 表示 UWP ARM 没有适用的本机清单 |
| `-` | 该项检查没有命中。WinMD 只检查指定类的成员名，不检查重载、契约版本或设备实现 |

Store 用 WACK 的 `SupportedAPIsXML-6.2.0.xml` 和 `6.3.0` 版本，Phone 8.0 用 Marketplace `AllowList.xml`，Phone 8.1 用本机 WACK 10 的 `AllowList81.xml`。只有 UWP x86、x64 使用对应 CPU 的 WACK 表。Store 的 VC11、VC12 CRT 另核对随包框架导出，因而 `rand_s` 等在 Store 显示 `HL-` 仍可链接。`inputs[目标].vclibs` 记录本次核对的 Store 和 Phone 8.1 框架哈希，Phone 8.0 用系统 CRT。

清单可能包含晚于目标 SDK 的名称。例如 Store 8.0 的 `WaitOnAddress` 为 `--n`，8.1 的同名调用为 `HLA`。Phone 8.1 的结果为 `HL-`，有声明与导入库，但不符合该应用公开清单，不能直接导入。最终应用仍需通过 [PE 检查](../src/WindAOT/templates/windows/verify_windows.py)，包括实际导入的 DLL、导出、架构及框架验证。即使是 `HLA`，也不能据此推断旧系统的导出、沙箱授权、设备运行或商店认证。

## 文件、目录与映射

| 操作 | UWP | Store 8.0 / 8.1 | Phone 8.0 / 8.1 |
| --- | --- | --- | --- |
| 包安装目录、应用本地目录与同步文件读写 | 已接入，走 `CreateFile2` | 已接入，框架打开文件走 `CreateFile2` | 已接入，同样走 `CreateFile2` |
| 递归枚举、模式筛选、关闭游标 | 已接入，按活动句柄解析子目录 | 已接入，登记目录路径，首次查询不受支持时用 `FindFirstFileExW` | 已接入，与 Store 共用适配器 |
| 线程池重叠 I/O、按线程取消 | 部分，系统有 `CreateThreadpoolIo`，旧式回调绑定和 `CancelSynchronousIo` 不支持 | 分区缺失，拒绝重叠打开和线程池 I/O | 分区缺失，同左 |
| WinRT 异步存储 | 有 `StorageFile.OpenAsync` 和 `FileIO.ReadBufferAsync` | 两代均有这两个入口 | 两代均有 `StorageFile.OpenAsync`，仅 8.1 的 WinMD 有所查 `FileIO` 方法 |
| 无名、文件支持的 `MemoryMappedFile` 与 `CreateViewAccessor` | 已接入，使用锁定框架的 Windows 实现 | 部分，使用 `CreateFileMappingFromApp`、`MapViewOfFileFromApp` | 分区缺失，合法路径的打开请求抛出 `PlatformNotSupportedException` |
| 命名映射、跨进程共享、`CreateViewStream` | 框架路径保留，包命名空间及跨进程权限未验证 | 未接入，当前限文件映射子集 | 无上述映射基础入口 |

[文件分派](../src/Dn2Cpp.Transpiler/CppEmitter.cs)只匹配目标框架的模块、签名和调用约定。应用自己的 P/Invoke 不能借用这些适配器。[文件查询适配器](../src/WindAOT/templates/windows/WindowsFiles.cpp)处理 `FileFullDirectoryInformation`，文件查询覆盖 Basic、Standard 和 AttributeTag。外部句柄的 `FileModeInformation`、任意 NT 目录打开选项都不在这条路径内。[8.x 目录实现](../src/WindAOT/templates/windows/WindowsDirectories.cpp)在一次枚举开始后保持原有游标。保存应用数据应取 `ApplicationData.LocalFolder`，包安装目录用于读取资源。Store 的原生文件访问还受目录和设备类型约束。[微软 CreateFile2 文档](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-createfile2)

UWP 的[相对打开适配器](../src/WindAOT/templates/windows/WindowsFiles.cpp)遇到访问被拒时，核对已登记目录的卷序列号与 128 位文件 ID 后再复用路径。8.x 的 `FindFirstFileExW` 备用路径没有该身份校验。见[递归枚举与异步 FileStream](../evaluation/WindowsApps/Files/README.md)。8.x 提供 `GetOverlappedResultEx` 及 WinRT 异步文件操作。当前同步适配器没有把这些接口组合成 .NET 的任意异步流、取消或 `FileSystemWatcher` 实现。UWP 有 `ReadDirectoryChangesW`，这个符号也只能说明系统入口存在。

[映射分派](../src/WindAOT.IL/Contracts/CoreIntrinsics.TypeMaps.cs)在 ILDiet 和 C++ 生成阶段保持一致。UWP 继续使用框架的 SafeHandle、视图和刷新逻辑。Store 两代走[文件映射 PAL](../runtime/core/platform/windows/dn2cpp_mmap_windows.cpp)，路径重载保留 UTF-16，支持 `Open` 和 `OpenOrCreate` 的 `Read` 与 `ReadWrite`，还支持读写 `CreateNew`、`Create`。以 `CreateFile2` 完成原子创建或覆盖，创建失败不会把同名旧文件当作新文件删除。合法参数、重复创建、覆盖及清理见[实际 LocalFolder 测试](../evaluation/WindowsApps/Mapping/README.md)。视图按系统分配粒度对齐，显式 `Flush` 检查失败并对锁冲突有限重试。刷新视图不保证物理介质持久化。[微软 FlushViewOfFile 文档](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-flushviewoffile)

Phone 的 `WindowsPhoneCore.lib` 与公开清单包含 `CreateFileMappingFromApp`、`MapViewOfFileFromApp`、`FlushViewOfFile` 和 `UnmapViewOfFile`。两代 Phone 的 `minwin/memoryapi.h` 仍将它们限于 PC 应用。四个目标均为 `-LA`，最终 PE 也显式排除这些导入。

## 网络、套接字与 HTTP

生成清单时，`--windows-internet-client` 或 `WindAOTWindowsInternetClient=true` 请求 AppX 的 `internetClient` 或 Phone 8.0 XAP 的 `ID_CAP_NETWORKING`。默认不声明。已有 UWP 项目沿用自己的清单。回环、入站监听和局域网访问各自受系统隔离策略约束。

| 操作 | UWP | Store 8.0 / 8.1 | Phone 8.0 / 8.1 |
| --- | --- | --- | --- |
| IP 地址、主机名和正向解析 | 系统 Winsock 路径，验证了 IPv4 同步和异步 | [WinRT 适配](../evaluation/WindowsApps/Network/Forward/README.md)使用本机名称和端点对，支持取消和地址族筛选 | 同 Store。Phone 未公开宽字符 `GetAddrInfoW` 等桌面入口 |
| PTR、完整的主机记录、命名 IPv6 作用域 | 保留系统主机查询。数字作用域可用，命名作用域缺少接口索引转换入口 | 未接入 PTR 和完整主机记录。命名作用域同 UWP | 同 Store。端点对不能表示 PTR |
| `Socket`、`TcpClient` 和 `NetworkStream` | 已验证同步 IPv4 UDP、异步 TCP 连接、收发和取消。用系统线程池执行完成回调 | [出站 TCP](../evaluation/WindowsApps/Network/Tcp/README.md)接入 WinRT `StreamSocket`。监听、半关闭、Socket 选项、UDP、原生句柄等未接入 | 默认 Winsock 保留同步 IPv4 UDP，缺失的线程池 I/O 明确拒绝。`--windows-socket-provider streamsocket` 可复用 Store 出站 TCP。两条路径均只交叉验证 |
| `HttpClient`、HTTPS | 默认 Windows.Web.Http。SDK 和最低系统均达到 10.0.20348.0 时用 WinHTTP | `StreamSocket`，使用系统 TLS | 与 Store 共用 HTTP 请求和响应实现 |

[网络审计](../evaluation/WindowsApps/Network/README.md)将 SDK 未公开的调用与尚未封装的 WinRT 功能分开。Store 8.0 清单没有所查 Winsock 调用，8.1 虽有部分同名项，所选 SDK 仍缺少可用的头文件和导入库。Store 的 TCP 适配异步等待占用工作线程，允许一读一写并行。取消中途写入无法撤回已交付数据。Phone 的 Winsock 序号必须同时匹配实际架构的导入库、DLL 和公开清单。

常规 UWP 主机查询继续使用系统 Winsock。[跨模型 DNS 分派](../src/Dn2Cpp.Transpiler/Compilation.WindowsDns.cs)在全部打包模型拒绝 .NET 11 的 `Dns.ResolvePtr`、`Dns.ResolveAddresses` 与 `DnsResolver.Resolve*` 新入口。正向解析通过不能证明支持这些记录级 API。

[三种 HTTP 传输](../evaluation/WindowsApps/Network/HttpBridge/README.md)均保留 HTTP 404 及正文。对端信任失败抛出 `HttpRequestException`。无法执行的自定义证书回调、吊销要求、链策略或目标名称在发出请求前抛出 `PlatformNotSupportedException`。8.0 的系统 TLS 版本由可用的 `StreamSocket` 接口和系统协议决定。切换下节的托管流后端不会改变系统 HTTP 的证书验证。

UWP 的 Windows.Web.Http Cookie 隔离需要 UniversalApiContract v2（10586），在 10240 明确拒绝。关闭代理时 UWP 分别传递过滤器选项或 WinHTTP 直连模式，8.x 由 StreamSocket 选择，无法保证强制直连。响应版本仍需满足调用方策略。

[本机联网记录](../evaluation/WindowsApps/Http/Managed/README.md)中，六个 PC 模型与架构组合加一份 x64 WinHTTP 均通过 HTTP 明文 GET 与 HEAD。UWP 三组用 `RequestVersionOrHigher` 通过 HTTPS 及 HTTP/2 协商。两代 Store 的系统 HTTPS 请求在响应头完成前遇到 EOF，未通过。另用 [TcpClient 与 SslStream](../evaluation/WindowsApps/Network/TlsWeb/README.md) 分别完成 TLS 1.2 和 1.3，六组共 12 次均收到 HTTP/1.1 200，保留每次的实际退出码。

## 密码运算、证书链与 TLS

所有打包目标保持 `--crypto-backend auto`、`--tls-provider disabled`。独立链默认跟随流选择。禁用时，`X509Chain.Build` 和 `SslStream` 的认证方法显式抛出 `PlatformNotSupportedException`。解析证书、构建证书链、验证 TLS 对端和系统 HTTP 使用的策略各有独立边界。

| 目标 | 默认的密钥和密码原语 | 可选后端 | SDK 缺口与当前实现限制 |
| --- | --- | --- | --- |
| UWP | 框架的 Windows 证书对象、BCrypt 和 CNG 密钥 | `--chain-provider system` 可用系统链。选择 `--tls-provider mbedtls` 保持平台密钥接口 | 应用分区缺少 Schannel 流所需的桌面 SSPI 声明和旧 CSP 入口。导出拒绝系统流。不保证早期 Windows 的 SHA3 或持久化密钥权限 |
| Store 8.0 | WinRT 随机数、哈希、HMAC、PBKDF2 和 AES | `--crypto-backend portable` 启用随附的 Mbed TLS、密钥及单证书适配 | 应用分区没有配套的 BCrypt、NCrypt 与 Crypt32 链入口。8.0 的 WinRT HMAC 暂存消息，内存随输入增长 |
| Store 8.1、Phone 8.1 | 同上。WinRT 的 `IMacAlgorithmProvider2` 支持分段 HMAC | 与 Store 8.0 复用 | WinRT 路径未提供增量哈希克隆，GCM 和 CCM 限 16 字节标签。未接入 WinRT 私钥容器 |
| Phone 8.0 Native | 仅通过系统 CRT 的 `rand_s` 取随机数，失败即报错 | 与 Store 8.0 复用 | WinMD 没有 `Windows.Security.Cryptography`，`BCryptGenRandom` 属于 RestrictedAPI。默认没有完整的哈希、对称算法或密钥后端 |

[密码原语](../evaluation/WindowsApps/Crypto/README.md)覆盖已知答案、重复使用、原位操作、认证失败和输出清零。8.x 便携实现复用应用模型的系统随机源，不直接导入桌面 CNG。[密钥](../evaluation/WindowsApps/CryptoKeys/README.md)支持 RSA 2048、3072、4096 位，PKCS#1、PSS、OAEP 和 ECDsa P-256、P-384、P-521。与桌面 .NET 的签名、密钥编码和加解密互操作检查单独记录。

[上游 AES 转换测试](../evaluation/WindowsApps/Official/AesTransforms/README.md)在五个签名包中各通过 8/8。另见[证书与私钥关联](../evaluation/WindowsApps/CertificateKeys/README.md)和[官方框架回归](../evaluation/WindowsApps/Official/README.md)。

8.x 的[单证书实现](../internal/DnSecurity/AppCertificate.cs)读取 DER 和单证书 PEM，使用 Mbed TLS 解析并通过框架读取 ASN.1 元数据。支持[类型识别、SAN 和扩展](../evaluation/WindowsApps/CertificateInfo/README.md)、提取 RSA 和 ECDsa 公钥及关联相符私钥。系统 `CERT_CONTEXT`、PFX 导入导出、持久化密钥和完整的系统证书存储未接入。可显示名称不能代替 TLS 身份校验。

8.x 四种应用模型均缺少所查的 `CertGetCertificateChain` 和 `CertVerifyCertificateChainPolicy` 声明与导入库入口。WinMD 中，Store 8.1、Phone 8.1 有 `Certificate.BuildChainAsync`，两种 8.0 均没有该入口。[CertificateChain.Validate](https://learn.microsoft.com/en-us/uwp/api/windows.security.cryptography.certificates.certificatechain.validate) 返回链级结果，无法直接得到 .NET 的逐元素状态。当前没有将它接为系统链后端。

| 需要的操作 | 显式选择 | 验证语义 |
| --- | --- | --- |
| UWP 用 Windows 构建链 | `--chain-provider system` | [系统链](../evaluation/WindowsApps/SystemChain/README.md)保留 Crypt32 的系统信任、自定义根、用途、验证时间、例外标志及撤销结果。离线检查缺少吊销信息时保留未知状态。此选项不会自动为流提供系统信任 |
| 仅构建便携离线链 | `--chain-provider mbedtls`，8.x 另加 `--crypto-backend portable` | 要求 `CustomRootTrust`、`NoCheck`、禁用下载、无忽略标志和额外证书策略。支持[应用策略和逐项 EKU 检查](../evaluation/WindowsApps/ChainUsage/README.md)。允许 `ExtraStore` 中的中间证书，不能靠它建立信任 |
| `SslStream` TLS 1.2 或 1.3 | `--tls-provider mbedtls`，8.x 另加 `--crypto-backend portable` | 同步和异步双向收发，支持 [ALPN](../evaluation/WindowsApps/Network/TlsTcp/README.md)，校验 SAN、用途、有效期和签名链。要求显式离线信任、ASCII DNS 名和加密，服务端私钥必须可导出。拒绝不支持的回调、吊销、额外策略、重协商、会话恢复和客户端证书要求 |

独立链的选择不会放宽 TLS 验证。外层流意外截断视为失败，正常关闭要求 `close_notify`。无法满足的策略会拒绝认证或报告不支持。应用需要系统信任或吊销检查时，应保留这些要求。参见[详细策略](MANAGED-TLS.md#支持的策略)、[后端选择器](../src/WindAOT.IL/Targets/CryptoProvider.cs)和[正反例](../evaluation/WindowsApps/Security/README.md)。

[离线扩展对照](../evaluation/WindowsApps/OfflineExtensions/README.md)覆盖非关键 AIA、CRL 分发点、证书策略和嵌入式 SCT。未实现的约束、关键扩展和重复策略仍拒绝。每包 24 项，六个 PC 包均通过。离线策略不提供吊销或 CT 日志验证。[零长度读取](../evaluation/WindowsApps/TlsReadiness/README.md)另测认证数据就绪、取消和截断。

## 线程、同步与运行时

| 能力 | 已接入的路径 | 缺口和模型差异 |
| --- | --- | --- |
| 线程、任务和等待 | [线程实现](../runtime/core/dn2cpp_tasks.cpp)使用 C++ 线程、调度队列、条件变量和定时等待。UWP 的 [ThreadPoolBoundHandle 与 PreAllocatedOverlapped](../evaluation/WindowsApps/Official/README.md#独立的-uwp-io-回归)将完成回调交给系统线程池，任务和等待仍使用 WindAOT。所有 WinMD 均有 `ThreadPool.RunAsync` 和 `ThreadPoolTimer.CreateTimer` | `CreateThread` 与 `Sleep` 在 Phone 8.1 公开。Phone 8.0 和 Store 8.x 缺少所查原生声明，仍可通过各代 CRT 运行工作线程 |
| 事件与多对象等待 | [同步实现](../runtime/core/dn2cpp_threading.cpp)使用 `CreateEventExW`、`WaitForSingleObjectEx` 和 `WaitForMultipleObjectsEx`。各目标都有 SRW 锁和 `InitOnceExecuteOnce` | 对外部 Windows 句柄做阻塞等待时，STA 路径显式拒绝。应放到 MTA 工作线程。STA 的多对象 `WaitAll` 和超过 63 个对象的等待即使零超时也拒绝。其他外部句柄可用零超时轮询 |
| GC、终结器和回调 | Store 与 Phone 8.x 生成协作式 GC 检查点，在安全等待期间允许扫描。已有工作线程、等待根和终结器回归 | 长时间停在未配合的原生调用中可能推迟收集。UWP 的 COM 跟踪引用与清理有[专门限制](WIND.md)，8.x 不提供同等 TrackerSupport |
| 原生回溯 | [Windows PAL](../runtime/core/platform/windows/dn2cpp_pal_windows.cpp)对 UWP x64、ARM64 和 Store 8.1 x64 用 `RtlCaptureStackBackTrace` 和展开表解析入口 | Store 8.0 与 Phone 直接返回零帧，x86、ARM32 缺少本实现使用的入口解析路径。此处只描述原生回溯，不涵盖所有托管异常信息 |

[普通入口](../evaluation/WindowsApps/EntryLifetime/README.md)返回时先等待前台线程，再触发 `ProcessExit`。应用 STA 在分派循环中进入 Main，等待前台线程期间可处理待分派事件。Store 8.x 的 STA 定时休眠和前台等待使用系统条件变量。托管视图与 Direct3D 不启用前台等待，含强制使用 Direct3D 的 Phone 8.0。PC 上 30 次签名激活均观察到正确的前台标记、事件顺序和托管退出码。15 次请求 0 中仅 3 次进程码也为 0。另 15 次请求 17 均未在进程码中保留 17。尚未验证等待期间前台线程请求 UI 回调的场景。

[线程、全球化及反射对照](../evaluation/WindowsApps/BclBehavior/README.md)在 UWP x64、Store 8.0 x86 和 8.1 x64 的桌面入口通过，Phone 8.0 ARM32 和 8.1 x86 仅静态核对。各次导出均有 9 个未识别的反射位置，其中用户代码 7 个。[EventSource 并发测试](../evaluation/WindowsApps/EventSourceIdentity/README.md)只验证身份表的共享锁和读取一致性。本分支身份表仍持有强引用，测试未覆盖事件投递和监听器。

## 进程、时间、区域性与动态加载

| 能力 | WindAOT 状态 | 应用模型边界 |
| --- | --- | --- |
| 进程架构与路径 | [架构属性](../src/Dn2Cpp.Transpiler/MethodCompiler.ProcessArchitecture.cs)按目标 CPU 和指针宽度生成。8.x 在成功取得 `Package.InstalledLocation` 后结合程序名确定路径，UWP 用 `GetModuleFileNameW` | 判断 32 位进程所在系统时，UWP 用 `IsWow64Process`，8.x 经 `GetNativeSystemInfo` 判断 AMD64、IA64，未覆盖 ARM64。8.x 的工作目录以包路径为基准，修改目录不支持 |
| 系统版本 | [版本适配器](../src/WindAOT/templates/windows/WindowsRuntime.cpp)按 `AnalyticsInfo.VersionInfo.DeviceFamilyVersion` 读取 | 只有所查 UWP 元数据声明此契约。8.x 包在新系统上可尝试激活，缺少契约时报告失败，不用构建版本替代 |
| 进程启动与诊断 | 打包应用的 `dn2cpp_pal_run_process` 返回 `ERROR_NOT_SUPPORTED`，这是工具辅助入口。未验证 `System.Diagnostics.Process.Start` 的完整调用链 | UWP 两套 SDK 有 `CreateProcessW`、`GetProcessTimes` 和 `ProcessDiagnosticInfo.GetForCurrentProcess`，实际权限另计。8.x 缺少这些分区入口。所有所查 WinMD 有 `Launcher.LaunchUriAsync`，它按 URI 激活处理程序，不能提供任意子进程的管道和退出码 |
| 环境、注册表与控制台 | [8.x PAL](../runtime/core/platform/windows/dn2cpp_pal_windows.cpp)的 `getenv` 返回空指针。Store 与 Phone 框架的注册表适配器返回拒绝访问，环境字符串保留未展开的变量。`--diagnostics` 可将输出写至本地目录 | 8.x 无所查进程环境和桌面注册表分区调用。UWP 新 SDK 有相关入口，但未验证任意注册表或主机环境访问。诊断日志没有交互式控制台语义 |
| 日期、计时与时区 | [DateTime](../runtime/core/intrinsics/dn2cpp_system_datetime.cpp)以系统时钟读取 UTC，[Windows 时区实现](../runtime/core/platform/windows/dn2cpp_windows_timezone.cpp)按年查询本地规则 | 各目标均有 `QueryPerformanceCounter`、`GetTickCount64` 和 `GetTimeZoneInformationForYear`。8.x 缺少 `GetSystemTimePreciseAsFileTime` 分区声明。[TickCount 与 TickCount64](../evaluation/WindowsApps/Clock/README.md)按 .NET 11 规则排除休眠时间。Phone 8.0 缺少可导入的 `QueryUnbiasedInterruptTime`，公开 getter 抛出平台不支持异常，内部超时仍可计时。未验证完整时区枚举和跨版本夏令时历史 |
| 全球化 | [导出器](../src/WindAOT/Arguments.cs)默认启用 invariant，显式请求关闭会被拒绝。完整区域性后端未接入 | 所有目标有 `GetLocaleInfoEx`、`CompareStringEx` 等 NLS 入口。Phone 8.0 的 `LCMapStringEx` 只有库符号，两代 Phone 缺少可用的 `EnumSystemLocalesEx`、`EnumTimeFormatsEx`。Phone 8.0 的 WinMD 缺少所查 `ApplicationLanguages` 和 `DecimalFormatter` 成员，其他五套 WinMD 有这些成员 |
| 反射、动态代码 | 预先保留的类型、成员、注解和描述文件可用于反射。[RuntimeFeature](../src/Dn2Cpp.Transpiler/CoreIntrinsics.ConstFoldedGetters.cs)的动态代码支持和编译属性均为 false | 动态生成并执行 IL 受 AOT 实现限制。静态分析无法恢复已裁掉的成员。原项目的 XAML、CsWinRT 和描述文件路径仅在 UWP 有专项验证 |
| 原生库加载 | [NativeLibrary 路径](../runtime/core/dn2cpp_marshal.cpp)将 `__Internal` 指向自身映像，普通候选名通过 `LoadPackagedLibrary` 解析，拒绝带路径的候选和非零桌面搜索标志 | 各 SDK 均核对了声明与导入，未在全部系统上执行动态加载。Phone 由 `PhoneAppModelHost.dll` 提供。构建脚本拒绝向载荷任意追加 DLL。[微软 LoadPackagedLibrary 文档](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-loadpackagedlibrary) |

## 可复核的测试

- [WindowsProbe](../evaluation/WindowsApps/Managed/Program.cs)及[构建与激活记录](../evaluation/WindowsApps/verified-20261231.json)检查独立线程、异常、GC 活动根、等待根和 `WaitAny`、`WaitAll`。已有 Windows 11 激活记录将 Main 返回值和进程退出码分别保存。
- [文件与终结器记录](../evaluation/WindowsApps/storage-20261231.json)覆盖 Unicode、递归枚举、交错目录游标和终结器。`UwpFiles` 要求主机版本为 10。`WindowsStorage` 不依赖该契约，适合旧系统验证。映射另见[独立回归](../evaluation/WindowsApps/Mapping/README.md)。
- [UWP 原项目记录](../evaluation/WindowsApps/Projects.md)区分了 x86、x64 运行和 ARM 交叉构建，包含 AppContext、反射注解、链接描述文件与 COM 测试。Phone 兼容层的[存储和终结器诊断包](../evaluation/WindowsApps/PhoneRunner.md)改过局部静态初始化，不能计入正式包的设备运行结果。

[签名包](../evaluation/WindowsApps/Signed.md)首批八个 PC 包核对了进程包身份并通过所有托管断言，进程码均为 1。后续专项回执增加令牌检查。进程码 1 不作为严格正常退出，即使它与 Main 返回值不同。

[离线 ARM32 来宾两轮](../evaluation/WindowsApps/ArmLab/README.md)分别有 18/22 和 20/21 份包通过托管断言，完整进程证据并正常退出分别为 9 和 11 份。第二轮 Store 两代 TLS 及证书均通过 101/101，进程码为 1。UWP 在 TLS 1.3 ECDSA 异步握手后读内存管道超时，仅通过 82/84。另有六份包在进程查询时未取得令牌与退出码。来宾未配置网络。

### 复现 SDK 检查

在仓库根目录使用 PowerShell 7 和 Python 3.11 以上。`$storeKits` 和 `$phoneKits` 分别指向含相应 Kits 及历史工具链的父目录，两者可以相同。Phone 8.1 复用 Store 侧 VC12。`$armVc` 指向 v143 的 `VC/Tools/MSVC/<版本>`，另给出 22621 头文件根目录和含 `um/arm`、`ucrt/arm` 的库目录。参见[构建工具说明](../evaluation/WindowsApps/README.md#8x-目标)。

```powershell
py -3 -B evaluation/WindowsApps/Capabilities/sdk.py `
  --store-kits $storeKits --phone-kits $phoneKits --clang $clangCl `
  --arm-vc $armVc --arm-sdk-root $armSdk --arm-sdk-lib-root $armLib `
  --out "$env:TEMP/windows-app-sdk.json"
```

比较本次输出与仓库快照时先核对 `inputs` 里的编译器、分区头文件 `winapifamily.h`、WinMD、导入库和清单摘要。脚本不注册或启动应用。

### 与后续主线的集成检查

本分支从 `71c73705` 开始。将运行时提交 `29796964` 和后续主线 `663dabcd` 用 `git merge-tree --write-tree` 组合，在临时副本验证。仅 [dn2cpp_eventsource.cpp](../runtime/core/intrinsics/dn2cpp_eventsource.cpp) 有四处文本冲突。保留主线的弱引用和锁内读写，在主线版本中仅将 `IdentityMutex` 的函数体替换为下列两行，使所有线程复用同一个锁。

```cpp
DN2CPP_LOCAL_STATIC(std::mutex&, gate, dn2cpp_never_destroyed<std::mutex>());
return gate;
```

临时副本通过原生和 Phone 导入检查、CMake 后端配置、TargetProfiles、RuntimePacks 的 `--crypto` 与 `--windows-app-r2r`。EventSource 的 UWP x64 桌面入口连续五次通过 4 线程、257 个实例的检查。另构建 Store 8.1 x64 STA 与 UWP x64 MTA 的 EntryLifetime，分别核对 202 和 200 个导入。签名包各运行返回 0 和 17 的两种参数，四次前台退出顺序和托管返回值均符合预期，实际进程码均为 1。这些结果只对应临时组合，没有改写功能分支历史或合入主线。
