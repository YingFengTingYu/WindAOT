# Android 安全库的离线回归

这组 WindAOT 探针直接调用公开的 .NET 11 API。[Security.csproj](Security.csproj) 通过 `-p:Probe=...` 分别编译四份程序集。原语不引用证书或 TLS 测试。一组在导出时遇到不支持的导入，仍可独立运行其他组。

| Probe | 传给 Main 的参数 | 检查内容 | Windows x64 CoreCLR 11.0.1 |
| --- | --- | --- | --- |
| [Primitives](Primitives.cs) | 无 | SHA-256、分段及重置、[RFC 4231](https://www.rfc-editor.org/rfc/rfc4231.html#section-4.2) HMAC、PBKDF2、[SP 800-38A](https://csrc.nist.gov/pubs/sp/800/38/a/final) CBC、空输入填充和非零随机字节 | 9/9 |
| [Keys](Keys.cs) | 证书目录 | 导入 RSA 和 P-256 的 PKCS#8 测试密钥，核对证书关联、签名、正常及内容不同的验签 | 6/6 |
| [Chain](Chain.cs) | 证书目录和 `system` 或 `mbedtls` | 自定义根、提供中间证书、逐份核对路径 DER、未知根、过期和历史时刻、应用策略、链复用 | `system` 8/8 |
| [Tls](Tls.cs) | 证书目录 | 一对内存流做 TLS 1.2 握手、核对服务端 DER、双向读写、错误 DNS 名必须认证失败 | 原版纯内存密钥在 Schannel 上报 0x8009030E，Windows 专用临时容器对照 6/6 |

成功时输出各项 `PASS` 及总数并返回 0，失败时在错误输出写明异常并返回 1。上表为 SDK 11.0.101 的主机对照。静态导出、主机运行和 Android 设备结果分开计数。

## 准备与主机对照

以下 PowerShell 7 命令从仓库根目录运行。[复用的生成器](../../PortableTLS/Managed/Fixtures/Program.cs)创建一次性软件密钥和私有测试链。仅在隔离测试环境中使用这些未加密的测试私钥。不要安装测试根或发布测试 APK。结束后清理工作目录和生成的包。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$w = Join-Path $env:TEMP ("WindSecurity-" + [guid]::NewGuid())
$src = 'evaluation/AndroidBcl/Security'
New-Item -ItemType Directory -Path "$w/empty" | Out-Null
foreach ($part in 'Fixtures','Primitives','Keys','Chain','Tls','Schannel') {
    $project = if ($part -eq 'Fixtures') { 'evaluation/PortableTLS/Managed/Fixtures/Fixtures.csproj' } else { "$src/Security.csproj" }
    $probe = if ($part -eq 'Schannel') { 'Tls' } else { $part }
    dotnet build $project -c Release -p:Probe=$probe "-p:SchannelReference=$($part -eq 'Schannel')" `
        "-p:BaseIntermediateOutputPath=$w/$part/obj/" --source "$w/empty" -o "$w/$part/il"
}
dotnet "$w/Fixtures/il/Fixtures.dll" "$w/data"
dotnet "$w/Primitives/il/AndroidPrimitives.dll"
dotnet "$w/Keys/il/AndroidKeys.dll" "$w/data"
dotnet "$w/Chain/il/AndroidChain.dll" "$w/data" system
dotnet "$w/Schannel/il/AndroidTls.dll" "$w/data"
```

仅 Windows 对照启用 `SchannelReference`。它沿用 [PortableTLS 的临时凭证导入](../../PortableTLS/Managed/Probe/Streams.cs#L71-L92)，导入后清零内存中的 PFX，不请求持久化或修改信任设置。Android 使用 `$w/Tls/il/AndroidTls.dll`，直接把 PKCS#8 私钥与证书关联。

## 两种 Android 路径

普通 `net11.0` 程序集由 WindAOT 绑定到目标 Android BCL。以证书链为例，准备只含公开证书的目录，分别导出默认和显式 Mbed TLS 两组。下列 `$tool` 为本分支构建的 windaot.dll，`$pack` 为含对应原生库的源码包。

```powershell
New-Item -ItemType Directory -Path "$w/public" | Out-Null
foreach ($file in 'root','issuer','rsa','ec','other','expired','client-only') {
    Copy-Item -LiteralPath "$w/data/$file.der" -Destination "$w/public"
}
foreach ($provider in 'system','mbedtls') {
    $extra = @()
    if ($provider -eq 'mbedtls') { $extra = @('--tls-provider','mbedtls') }
    dotnet $tool "$w/Chain/il/AndroidChain.dll" --platform android --abi x86_64 --min-os 24 `
        --runtime-pack $pack --invariant-globalization true @extra --android-project "$w/chain-$provider" `
        --content "$w/public" --android-argument public --android-argument $provider
}
```

其余探针替换 DLL 和参数即可。`Primitives` 不需要文件。`Keys` 仅需要 `rsa-direct.der`、`ec-direct.der`、`rsa.pk8` 和 `ec.pk8`。`Tls` 仅需要 `rsa-direct.der`、`rsa.pk8` 和 `root.der`。使用 [Android 工程说明](../../../docs/ANDROID.md)中的构建与宿主流程。四个程序都不使用网络，不安装根。

同源的 `net11.0-android` 宿主可链接 [Program.cs](Program.cs) 和所选一组源码，在同一程序集调用 `Program.Main(string[])`。除原语以外均需 [Certificates.cs](Certificates.cs)，链和 TLS 还需 [Trust.cs](Trust.cs)。使用同一批文件和参数，系统对照传入 `system`。宿主负责在应用私有目录准备文件。Android SDK 捕获使用自己的 XA 初始化和静态归档，不要在该路径再次加载 JNI 共享库。

* [Android ChainPal](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/src/System/Security/Cryptography/X509Certificates/ChainPal.Android.cs#L92-L213) 支持非空自定义信任根。Java PKIX 路径构建失败时可能没有链元素，[原生错误映射](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Security.Cryptography.Native.Android/pal_x509chain.c#L306-L374)可能仅提供 `PartialChain`。因此仅 Android 系统路径允许过期证书以该状态失败，同一证书在明确指定的有效历史时刻还必须通过。
* `system` 组要求服务器 EKU 匹配，客户端专用证书须以 `NotValidForUsage` 失败。当前 [Mbed TLS 适配器](../../../internal/DnSecurity/ChainPal.cs#L26-L40)拒绝显式 `ApplicationPolicy`，对应的 `mbedtls` 组要求抛出 `PlatformNotSupportedException`，共 7 项。模式参数只决定断言，切换实现需在导出时选择 `--tls-provider mbedtls`。Android 密码和证书对象保持平台实现。
* [Android SslStream](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Net.Security/src/System/Net/Security/SslStream.Android.cs#L48-L55) 对显式自定义根采用托管验证。探针禁用证书下载、吊销检查、重新协商和会话恢复，不使用自定义验证回调或 ALPN。

## 源码包的 x86 可选组

[.NET 11 Android SDK 支持的 RID](https://learn.microsoft.com/en-us/dotnet/android/messages/xa0036) 为 android-arm、android-arm64 和 android-x64。WindAOT 的 `android-x86` 使用独立源码构建的 CoreLib 和原有 Android 共享 IL 层。创建时可从 [Microsoft.NETCore.App.Runtime.Mono.android-x86 11.0.1](https://www.nuget.org/packages/Microsoft.NETCore.App.Runtime.Mono.android-x86/11.0.1) 选择两组原生文件。两组都要求 API 24，不导入 Mono 托管程序集、运行时或 `libSystem.Native.so`。r16b 跳过两组，x86 不因此获得官方 SDK 捕获资格。

| `pack.py create` 额外选项 | x86 原生文件 | 单 x86 包校验文件数 |
| --- | --- | ---: |
| 省略 | 无，沿用旧包 | 184 |
| `--android-x86-globalization` | `libSystem.Globalization.Native.so` | 185 |
| `--android-x86-crypto` | JNI 加密 SO 和对应 JAR | 186 |
| 同时传入两项 | 以上三件 | 187 |

缺少全球化组时显式选择 `--invariant-globalization true`。有该组时选择不变模式依旧不导出全球化 SO。库加载时通过 [Android 的 ICU 适配器](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/native/libs/System.Globalization.Native/pal_icushim.c#L198-L232) 查找设备上的 ICU 数据与函数，仍需运行 [AndroidGlobalization](../../AndroidGlobalization/Program.cs) 的 `full` 和 `invariant` 两种模式来验证实际行为。

`pack.py audit` 会复核基线已包含的 x86 组。若基线还没有相应记录，传入与创建时相同的选项即可生成候选记录。审核时核对微软签名、发布版本和既有 Android 层的许可文件。创建时按 [锁文件](../../../src/WindAOT/Targets/net11.0.lock.json) 比对整个归档和所选文件的摘要。正式 NuGet 与本机工作负载的 JAR 容器摘要不同，锁定正式 NuGet 的原始字节。跨 ABI 打包时逐个比较 Java 类。单组可以完整省略，JNI 组只要出现一个文件便要求两件齐全。

从既有四 ABI 无 x86 原生组的源码包 `$old` 复用已锁定的 CoreLib。以下命令在新目录构建双组包。使用空缓存时 `--download` 只向工作目录获取缺少的固定 NuGet 归档。离线时将两处 `--packages` 改为指向已有完整缓存。首次生成完整源码包时按 [BCL 说明](../../../tools/Bcl/README.md)使用相同的创建选项。

```powershell
py -3 -B tools/Bcl/pack.py verify "$old"
py -3 -B tools/Bcl/pack.py create --cores "$old/targets" --target android-x86 `
    --android-x86-crypto --android-x86-globalization --packages "$w/cache" --download "$w/cache" --out "$w/x86"
py -3 -B tools/Bcl/pack.py verify "$w/x86"
py -3 -B "$src/X86Pack/check.py" --source "$old" --packages "$w/cache" --work "$w/matrix"
dotnet build "$src/X86Pack/X86Pack.csproj" -c Release --source "$w/empty" `
    "-p:BaseIntermediateOutputPath=$w/x86-check-obj/" -o "$w/x86-check"
dotnet "$w/x86-check/X86Pack.dll" "$w/matrix/crypto" "$old" "$w/check-output" "$w/matrix/icu" "$w/matrix/both"
```

[打包回归](X86Pack/check.py)验证省略开关的 x86 签名复审重现完整锁记录，四种布局均通过。七个负例包括错误目标、改动三件文件中的任一件、缺少 JNI 组一件和额外文件。脚本只改动新建工作目录里的副本。[独立加载器回归](X86Pack/Program.cs)直接编译目标包解析源码，Windows x64 主机通过 23 项，包括保留托管摘要、默认系统路径与显式 Mbed TLS、缺少对应能力时拒绝、API 23 拒绝、legacy 隔离、161 个加密和 37 个全球化导入匹配、缺失导入拒绝及其余三个 ABI 的 Java 类比对。

旧四 ABI 包校验 205 个文件，加密单组 207 个，双组 208 个。只读核查 `AndroidGlobalization` 的 x86、x86_64 两份导出，完整全球化模式均携带对应锁定库，不变模式均未携带该库或声明其摘要。四份导出都未启用历史工具链，也未打包未用到的加密库。这些是静态及主机验证，未计作 Android 设备执行。
