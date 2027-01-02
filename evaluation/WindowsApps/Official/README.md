# UWP 上的 dotnet/runtime 库测试

[官方 AES 转换器](AesTransforms/README.md)另有 8 个原始用例。五个 AppContainer 签名包覆盖默认 CNG、WinRT 和显式便携实现。下文已有统计单独计算。

这里直接调用九个上游 `[Fact]`，另附 WindAOT 自有的 I/O 回调压力探针。两组分开计数。下列 PC 对照来自 CoreCLR 或[桌面对照宿主](../console_host.py)。宿主重链接已打包项目的目标文件，替换应用入口，沿用生成代码和运行时。该组没有激活 AppX，未验证 AppContainer 内的网络授权或环回策略。

另在 Windows 10 ARM32 上[激活 UWP 和两代 Store](../ArmLab/README.md#修复后复测)，每份各通过 8 个无需 TCP 的 Fact。三份都取得正确包身份、AppContainer 令牌和进程码 0。首轮 Store 8.0 的两项空输入 HMAC 失败保留在[原始记录](../ArmLab/arm32-initial.json)中。

## 上游来源与断言

[清单](manifest.json)固定为 [dotnet/runtime ee358105](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff)，与 [BclTests](../../BclTests/README.md) 一致。[准备脚本](stage.py)核对六份原文件的 SHA-256，按从 1 开始、两端都包含的行段复制完整测试、辅助方法和断言，补齐外层类型及命名空间的右括号。下载的数据只放在工作目录。上游源码保留 [MIT 许可](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/LICENSE.TXT)。

为避免引入未选测试的依赖，准备步骤省略其他成员、不使用的引用和 X509 类上的浏览器排除属性。测试入口由脚本生成，直接调用指定的静态方法或新建测试类实例。异步 Fact 用 `GetAwaiter().GetResult()` 等待。未运行 xUnit 自动发现或其他平台的条件筛选。xUnit 断言和两个 xUnit v3 依赖均来自 [pilot.json](../../BclTests/pilot.json) 固定的三个 nupkg，逐包校验。在线和本地缓存两种准备路径已比对源码及 DLL。

| 上游文件 | 入选数 | 具体行为 |
| --- | --- | --- |
| [IncrementalHashTests](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/tests/IncrementalHashTests.cs#L307-L379) | 6 | SHA-256 和 HMAC-SHA256 在重置后追加空输入、连续重置、释放后再次操作的行为 |
| [ChainPolicyTests](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Security.Cryptography/tests/X509Certificates/ChainPolicyTests.cs) | 2 | 默认策略、验证时间和忽略标志，含原始 `AssertDefaultState` |
| [ParameterValidationTest](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Net.Security/tests/FunctionalTests/ParameterValidationTest.cs) | 1 | [TestHelper](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Net.Security/tests/FunctionalTests/TestHelper.cs#L90-L107) 在 IPv4 环回的临时端口异步接受并建立连接。上游 [AssertExtensions.Throws](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/Common/tests/TestUtilities/System/AssertExtensions.cs#L91-L99) 同时核对异常类型与 `encryptionPolicy` 参数名 |

## UWP 的九个用例

| SDK 10.0.26100.0 | PE 和静态包检查 | CoreCLR | 桌面宿主 |
| --- | --- | --- | --- |
| [x64 修复前的 Mbed TLS](before.json) | 通过 | 9/9 | 8/9，建立异步连接时拒绝绑定，未执行 SslStream 断言 |
| [x64 默认禁用 TLS](disabled.json) | 通过 | 9/9 | 9/9 |
| [x64 显式 Mbed TLS](mbedtls.json) | 通过 | 9/9 | 9/9 |
| [x86 默认禁用 TLS](disabled-x86.json) | 通过 | 9/9 | 9/9 |
| [x86 显式 Mbed TLS](mbedtls-x86.json) | 通过 | 9/9 | 9/9 |

2027-01-02 重新构建了相同九个用例。后四行使用同一份 IL，旧的失败记录保留原始摘要。重复运行不增加用例数。该参数错误发生在握手之前，故禁用 TLS 时同样应抛出 `ArgumentException`。这组结果不验证 TLS 握手、信任链构建或完整哈希测试向量。导出时 xUnit 的类型格式化、集合比较及反射辅助代码出现保守警告。入选断言在当前输入下均可执行。

[核验脚本](check.py)比较 CoreCLR 输入与导出记录的四份 DLL 摘要，复核 AppX 中的 EXE、清单、PE 和导入表，再运行两个入口。脚本单独确认宿主的退出码提示。返回码为零且逐条成功文本的顺序、数量和名称全部相符才算通过。脚本只应用于可信的本地构建。

## 复现

在 PowerShell 7 中从仓库根目录执行。使用当前构建的 `$tool`、锁定的 `$pack` 和 [Windows 工具链](../README.md)。默认按固定版本下载文件。离线可为 `stage.py` 指定 `--source` 指向保留原始 LF 的 runtime 检出目录、`--packages` 指向三个固定 nupkg 所在目录。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))).FullName
$tests = 'evaluation/WindowsApps/Official'
py -3 -B "$tests/stage.py" --work $work
dotnet build "$work/src/OfficialFacts.csproj" -c Release --source "$work/empty-feed" -o "$work/il"
foreach ($arch in 'x64','x86') {
  foreach ($provider in 'disabled','mbedtls') {
    $extra = @()
    if ($provider -eq 'mbedtls') { $extra = @('--tls-provider', 'mbedtls') }
    $export = "$work/$provider-$arch"
    dotnet $tool "$work/il/OfficialFacts.dll" --platform windows --windows-model uwp `
        --windows-sdk 10.0.26100.0 --target $arch --runtime-pack $pack `
        --windows-package WindAOT.OfficialFacts @extra -o $export
    py -3 -B "$export/windows/build.py" --diagnostics --jobs 3
    py -3 -B "$tests/check.py" --work $work --export $export `
        --arch $arch --provider $provider --out "$work/$provider-$arch.json"
  }
}
```

## 独立的 UWP I/O 回归

UWP SDK 的应用分区公开 [CreateThreadpoolIo](https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-createthreadpoolio)、[StartThreadpoolIo](https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-startthreadpoolio)、[CancelThreadpoolIo](https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-cancelthreadpoolio) 和 [CloseThreadpoolIo](https://learn.microsoft.com/en-us/windows/win32/api/threadpoolapiset/nf-threadpoolapiset-closethreadpoolio)。[SDK 实测](../Capabilities/sdk.json)中 UWP x86、x64 的声明、导入库及 WACK 表均命中。ARM 两种目标只有声明和导入库证据。旧式 `BindIoCompletionCallback` 在 UWP 不可用。

只有 UWP 上的 `ThreadPoolBoundHandle` 和 `PreAllocatedOverlapped` 选择 CoreLib 的 [Windows 线程池 I/O 实现](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/ThreadPoolBoundHandle.WindowsThreadPool.cs)。它在分配时登记操作，撤销没有发出完成通知的登记，并在引用释放后关闭绑定。真正取消已提交的接收操作还要依赖 `CancelIoEx`。原生回调入口注册 GC 线程，调用托管完成逻辑，记录完成计数，并在未处理的托管异常越过原生边界前报告并终止。常规任务调度和等待仍由 WindAOT 管理。

[自有探针](Io/Program.cs)在环回套接字上连续挂起并完成 32 次接收。在挂起期间触发 GC，检查工作线程标志、`AsyncLocal`、字节内容及完成计数，再取消一次接收并关闭仍有接收请求的套接字。[核验脚本](Io/check.py)还会核对 PE 导入和生成的回调入口。`--fault` 会额外运行一个故意在回调内抛出异常的隔离进程，预期非零退出并报告原始异常。

[执行记录](Io/io.json)中的 x86、x64 正常对照均退出 0。两种故障进程均输出 `InvalidOperationException` 并退出 3221226505。x64 另有 `OnNativeIOCompleted` 栈帧，x86 没有可解析的原生栈帧。ARM 仅进行交叉构建和静态核验。

```powershell
dotnet build "$tests/Io/UwpIo.csproj" --artifacts-path "$work/io-obj" -o "$work/io-il" -c Release
$il = "$work/io-il/UwpIo.dll"
foreach ($arch in 'x86','x64','arm64','arm32') {
    $version = '10.0.26100.0'
    $extra = @()
    if ($arch -eq 'arm32') {
        $version = '10.0.22621.0'
        $extra = @('--sdk-root', $armSdk, '--sdk-lib-root', $armLib, '--vc-tools', $armVc,
                   '--vclibs', $armVclibs)
    }
    $export = "$work/io-$arch"
    dotnet $tool $il --platform windows --windows-model uwp --windows-sdk $version `
        --target $arch --runtime-pack $pack --windows-package WindAOT.UwpIo -o $export
    py -3 -B "$export/windows/build.py" --diagnostics --jobs 3 @extra
}
py -3 -B "$tests/Io/check.py" --il $il --out "$work/io.json" --fault `
    "$work/io-x86" "$work/io-x64" "$work/io-arm64" "$work/io-arm32"
```

ARM32 所需的 `$armSdk`、`$armLib` 和 `$armVc` 见 [SDK 核对说明](../../../docs/WINDOWS-APP-BCL.md#复现-sdk-检查)。`$armVclibs` 指向匹配的签名框架包 `Microsoft.VCLibs.arm.14.00.appx`。只复测 PC 时可省略两个 ARM 构建及对应的路径参数。
