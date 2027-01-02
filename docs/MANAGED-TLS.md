# 原版 .NET 11 证书链与流式 TLS

适用于从当前源码构建的 WindAOT。除打包的 Windows 应用等特殊配置外，系统实现是默认选项。新 Mbed TLS 适配使用运行时源文件，必须由用户显式选择，当前只覆盖下表和策略小节列出的范围。

## 选择

| 目标与用途 | 命令行 | 托管行为 |
| --- | --- | --- |
| 已验证的平台包，包括 Apple 系列 | 省略两个选项，或 `--tls-provider system` | 原版框架与该目标的平台实现，仍需要目标原生依赖。打包的 Windows 应用见下文 |
| Linux，独立动态 OpenSSL PAL | `--crypto-backend openssl --tls-provider openssl` | 原版 OpenSSL 链处理器和流实现，保留上游版本检查 |
| Windows 桌面、具备加密 PAL 的 Android | `--tls-provider mbedtls` | 平台证书对象和密钥，实现链与流的 Mbed TLS PAL |
| UWP | 默认 `disabled`，可选 `--tls-provider mbedtls` | 平台 CNG 密钥和证书对象，Mbed TLS 处理自定义根链和流。[安全探针和静态审计](../evaluation/WindowsApps/Security/README.md) |
| UWP 的系统证书链 | `--chain-provider system` | 框架的 `X509Chain` 走系统 Crypt32。保持 TLS 原有选择。[系统链策略和 SDK 布局验证](../evaluation/WindowsApps/SystemChain/README.md) |
| Store、Phone 8.x | 默认平台后端，可选 `--crypto-backend portable` | [密码原语和平台随机源](../evaluation/WindowsApps/Crypto/README.md)、[RSA 和 ECDsa](../evaluation/WindowsApps/CryptoKeys/README.md)、DER/PEM 单证书。只选密码后端时托管链和流保持禁用 |
| Store、Phone 8.x 的离线证书链和 TLS | `--crypto-backend portable --tls-provider mbedtls` | 复用 UWP 的 Mbed TLS 验证策略和流适配。8.x 没有系统证书上下文，[证书与密钥](../evaluation/WindowsApps/Security/README.md)由进程持有 |
| Linux，显式便携实现 | `--crypto-backend portable --tls-provider mbedtls` | 便携密钥接口和 Mbed TLS PAL。Linux x64 已运行链、策略、密钥和双端握手测试 |
| Linux，已有便携加密调用 | 只写 `--crypto-backend portable` | 保留已有独立 curl 传输，未选择托管链和 TLS，调用明确失败 |
| 禁用 | `--tls-provider disabled` | 拒绝托管链与认证，禁止内置 curl 使用 HTTPS，含重定向。Linux 还可用 `--crypto-backend disabled` 禁用该组密码调用 |

MSBuild 属性为 `WindAOTCryptoBackend`、`WindAOTTlsProvider` 和 `WindAOTChainProvider`。`--crypto-backend system` 等同于 `auto`，`--crypto-backend mbedtls` 等同于 `--crypto-backend portable`。切换后端时重新导出到新目录。目标不匹配、未审核的依赖及与导出不同的 CMake 值会中止处理。独立第三方网络库由各自的使用方配置。

打包的 Windows 应用允许用 `--chain-provider` 单独选择公开 `X509Chain` 的后端。未指定时跟随 `--tls-provider`。`system` 只适用于 UWP，`mbedtls` 在 8.x 还需要 `--crypto-backend portable`，`disabled` 使 `X509Chain.Build` 抛出 `PlatformNotSupportedException`。例如 UWP 使用 `--chain-provider system --tls-provider mbedtls` 时，独立链可采用系统策略，流的握手仍由 Mbed TLS 按下述离线策略验证，不能从独立链推断系统已信任该连接。CMake 使用 `DN2CPP_CHAIN_PROVIDER`，导出记录中的系统托管链显示为 `framework`。

打包应用可直接使用锁定的官方 .NET 11.0.1 Windows x86、x64 和 ARM64 [ReadyToRun 实现包](../evaluation/WindowsApps/Security/README.md#官方-readytorun-实现包)。仅当选择托管便携适配时，转换器从已校验的两份安全程序集读取 IL。ARM32 需要相应架构的源码实现包。外部混合模式程序集仍不接受改写。

`--portable-http` 或 `WindAOTPortableHttp=true` 只选择便携 HTTP 传输。`false` 和省略该属性都保留目标原有的选择。随附的 curl 可以在 Windows 桌面（Vista 起）、Apple、Android 和 Linux 使用 Mbed TLS 处理 HTTPS。选择动态 OpenSSL 或禁用 TLS 时，curl 只支持明文 HTTP，也拒绝跳转到 HTTPS。打包的 Windows 应用默认使用 `--tls-provider disabled`，各自的 HTTP 宿主单独处理网络请求。

Linux 的便携密钥实现对应 `CryptoNative_*`。Apple 框架调用 `AppleCryptoNative_*`，Windows 桌面、UWP 和 Android 使用各自的平台密钥接口。Apple 可以选择便携 HTTP，托管证书链和流目前只接受 `system` 或 `disabled`。例如在 macOS 上可同时使用 `--portable-http --tls-provider system`。

直接构建 [dn2cpp 运行库](../runtime/cmake/dn2cpp_security.cmake) 时，在新的 CMake 构建目录中，`DN2CPP_CRYPTO_BACKEND` 的 `AUTO`、`OPENSSL`、`PORTABLE`、`DISABLED` 分别默认配对 `DN2CPP_TLS_PROVIDER` 的 `SYSTEM`、`OPENSSL`、`UNAVAILABLE`、`DISABLED`。打包的 Windows 目标默认使用 `AUTO` 和 `DISABLED`。UWP 另接受 `AUTO` 和 `MBEDTLS`。`UNAVAILABLE` 表示未选择托管链和流，仅供原生构建使用。只要便携密钥、托管适配器或 curl HTTPS 其中之一需要 Mbed TLS，构建就会包含同一份随附库。只为 curl 的 HTTPS 编译内嵌 CA 证书包。

检查报告 `summary.json` 和每个目标的 `windaot.json` 都记录解析结果，包含未传选项时的默认值。`cryptoBackend` 记录原生加密配置，`cryptoPolicy.provider` 记录密钥和密码运算的提供方。`chainPal` 与 `sslStreamPal` 记录证书链和流的托管分派，`nativeTls` 对应生成工程中的 `DN2CPP_TLS_PROVIDER`。例如系统默认值为 `auto`、`platform`、`framework`、`framework`、`system`。这些字段描述构建选择，实际部署仍需验证原生依赖和目标设备行为。

## 支持的策略

* `X509Chain` 要求 `CustomRootTrust`、明确的 `NoCheck`、`DisableCertificateDownloads = true`、`NoFlag`，且没有额外的证书策略。可用 `ExtraStore` 提供中间证书。只有显式提供的可信自签 CA 可以作为根。检查签名、有效期、CA 和路径约束，保留路径顺序、证书副本和每个元素的状态。支持当前时间及原生时间类型可表示的指定时间，结束时刻按排他边界处理。
* Windows 打包应用的独立便携链支持 [ApplicationPolicy](../evaluation/WindowsApps/ChainUsage/README.md)。在 Mbed TLS 选出的路径上，从根到叶逐级检查所有请求的用途。缺少所需用途时返回 `false`，保留 `NotValidForUsage` 和其他失败。此策略不负责搜索其他候选路径。其他平台的便携链及便携 TLS 握手仍拒绝额外的应用策略。
* 客户端必须给出可验证的 ASCII DNS 主机名和上述离线自定义根策略，使用当前时间和对端提供的中间证书。要求 SAN、有效的服务器用途及真实证书链。IP 身份、系统根库、额外下载、用户回调和请求吊销检查不予放行。
* Windows 打包应用显式使用 Mbed TLS 时，链和对端认证共用[离线扩展策略](../evaluation/WindowsApps/OfflineExtensions/README.md)。可携带非关键 AIA、CRL 分发点、证书策略和嵌入式 SCT。未实现的约束、无法识别的关键扩展和重复策略仍拒绝。该策略不下载证书、不提供吊销或 CT 日志验证。两条公有证书链的[真实 TLS 请求](../evaluation/WindowsApps/Network/TlsWeb/README.md)覆盖了 UWP 与两代 Store 的 x86 和 x64 签名包。
* 客户端和服务端均须指定 TLS 1.2、TLS 1.3 或两者，要求加密，关闭 `AllowRenegotiation` 和 `AllowTlsResume`。使用库提供的 AES-GCM 套件，TLS 1.2 限 ECDHE。服务端使用带可导出 RSA 或 ECDSA 私钥的 `X509Certificate2`，本轮验证了直接由受信根签发的服务端证书。此路径不支持客户端证书认证、证书选择回调、证书上下文、自定义密码套件或签名策略。协商结果使用 `NegotiatedCipherSuite`，旧密码算法属性和通道绑定会抛出不支持异常。
* Windows 打包应用显式选用 Mbed TLS 后可在两端设置 `ApplicationProtocols`。双方均提供列表时，服务端按优先顺序选取共同协议，没有交集则握手失败。对端不协商时 `NegotiatedApplicationProtocol` 为默认值。[ALPN](https://www.rfc-editor.org/rfc/rfc7301#section-3) 的协议名按字节传递，每项 1 至 255 字节，含长度前缀的列表最多 65,533 字节，实际握手还受 TLS 记录容量限制。[Mbed TLS 的配置接口](https://mbed-tls.readthedocs.io/projects/api/en/v3.6.4/api/file/ssl_8h/) 使用以 NUL 结尾的字符串，带内嵌零字节的标识符会被明确拒绝。其他平台的便携流仍拒绝非空协议列表。协商协议名不会自动提供 HTTP/2 传输。见[包测试](../evaluation/WindowsApps/Security/README.md)和[独立 TLS 对端](../evaluation/WindowsApps/Network/TlsTcp/README.md)。
* 无法执行所选策略时使用 `PlatformNotSupportedException` 或拒绝认证。请求系统信任、在线或离线吊销时应使用真正具备该能力的后端。不得为适配此实现而关闭应用原有验证。TLS 数据只在认证后交付，收到 `close_notify` 才视为正常结束。底层流意外终止会使会话失败。
* 同步或异步的零长度读取等待可交付的明文或 `close_notify`，不消费下一次读取的数据。先处理已缓存的记录，再检查取消。等待底层读取时由调用方取消，可保留不完整的密文继续读。握手和写入中途失败仍会使会话失效。同一时刻只允许一个读者和一个写者。
* curl 的 HTTPS 与托管流有独立生命周期。使用便携 HTTP 传输时，无法执行的托管证书策略、客户端证书或流回调在发送前报错。需要这些策略时选择能执行策略的框架传输。

## 实现与目标包

[选择器](../src/WindAOT.IL/Targets/CryptoProvider.cs) 在目标包核验后决定分派。[适配器](../src/Dn2Cpp.Transpiler/SecurityOverlay.cs) 仅在选择 Mbed TLS 后才提取编译器内嵌的 [DnSecurity](../internal/DnSecurity) 并验证原版框架的私有签名、字段与构造逻辑。Cecil 只在本次导出的私有目录写入修改过的 IL，更新 MVID 并清除强名称签名标志。包内 DLL 不变。启用和关闭 ILDiet 走同一入口。外部包也必须通过这组契约，禁止应用替换适配程序集。更新 .NET 时须重新核对这组私有接口。

[原生接口](../runtime/core/security/security_pal.h) 使用不透明上下文和带边界的字节缓冲区。托管侧持有底层 Stream、取消与对象寿命，原生侧执行链检查、TLS 状态机和证书配对。底层 I/O 期间不固定托管缓冲区。Windows 使用线程锁回调，Unix 使用 pthread，指定验证时间仅对当前线程的同步链验证生效。原生库不链接 evaluation 下任何实验源文件。真实 OpenSSL 路径保持 [GetVersionLookup](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/OpenSslX509ChainProcessor.cs#L1468-L1487) 的版本要求。便携密钥接口返回的版本零表示没有使用 OpenSSL。

Android 的静态导入和延迟导入共同写入 `generated/android-crypto-imports.txt`。内置包当前提供 armeabi-v7a、arm64-v8a、x86_64 三个对应实现。独立宿主需要同时打包 `libSystem.Security.Cryptography.Native.Android.so` 和对应 JAR，并在加载应用前由 Java 执行 `System.loadLibrary("System.Security.Cryptography.Native.Android")`。生成的 Activity 自动处理。多 ABI 使用一份经逐类比对的 Java 支持。SDK 捕获走原有 XA 初始化和锁定的 NativeAOT 静态归档，禁止双重加载。重建旧版内置包以获得新清单所需的 PAL 文件。

## 验证范围

Windows x64 使用 MSVC Release。开启和关闭 ILDiet 时均通过下表的 Windows Mbed TLS 测试。Android 15 API 35 使用 WHPX x86_64 模拟器，应用库用 NDK r27d、API 24 编译。下表的数字为用例数，多个配置之间存在重复输入。

| 已执行的测试 | Windows x64 | Android x86_64 |
| --- | ---: | ---: |
| Mbed TLS 托管证书链 | 27/27 | 27/27 |
| TLS 选项、取消和拒绝 | 27/27 | 27/27 |
| 密钥导入、导出与证书匹配 | 4/4 | 4/4 |
| Mbed TLS 与 Windows 原版 .NET 双向、两端 WindAOT | 112/112 | 112/112 |
| 系统链与系统流对照 | 18/18、96/96 | 未测 |
| 独立 Activity 冷启动及链验证 | 不适用 | 27/27，退出码 0 |

每组 112 项包含 24 项成功互传、64 项客户端证书拒绝、8 项服务端因自身证书用途不符拒绝握手、16 项截断拒绝。同步和异步都使用分片传输及跨记录负载。Android shell 测试为避免 Windows adb 的文本转换，仅在测试管道上对密文做可逆十六进制编码。Windows 禁用模式另验证了 4 项链和认证拒绝，以及本机 HTTP 直连、跳转和自定义策略。Android ARM32/ARM64 已检查导出和依赖，未验证设备运行。

Linux x64（WSL Ubuntu 26.04，GCC 15.2，Release）使用显式便携密钥和 Mbed TLS，链、策略和密钥测试分别通过 27、27 和 4 项，两个原生程序之间的 `SslStream` 互操作通过 40/40。另用[同一托管 HTTP 探针](../evaluation/WindowsApps/Http/Managed/README.md)验证了 curl 回环请求、两个版本策略、回显和取消。

[复现步骤与测试代码](../evaluation/PortableTLS/Managed/README.md) 使用临时测试证书，不安装任何系统信任根。

另见 [Windows 应用包的读取、取消和重入测试](../evaluation/WindowsApps/TlsReadiness/README.md)。本轮 Windows x86、x64 便携后端各复跑链、选项、密钥和互操作，分别通过 27、27、4、112 项。Windows x64 默认后端复跑系统链与互操作，分别通过 18、96 项。

在仓库根目录可运行以下配置检查，无需目标 SDK 或测试证书。它们分别检查托管分派、原生配置矩阵和 MSBuild 实际传给驱动的参数。原生配置测试模拟目标标记，不代表在目标设备上完成了 TLS 握手。

```powershell
dotnet run --project evaluation/RuntimePacks -c Release -- --crypto
cmake -P evaluation/PortableTLS/Managed/check_providers.cmake
pwsh -File evaluation/DeploymentBuild/Check.ps1 -Out artifacts/tls-msbuild
```
