# Android 网络验证

[Cases.cs](Cases.cs) 只使用本进程监听的临时 IPv4 回环端口、`localhost` 和 IPv6 数字地址，不依赖外部服务。每个用例有 15 秒的异步期限，UDP 另设 5 秒同步超时。主机名和 HTTP 数据不会写入日志。输出依次包含 `START`、`PASS` 或 `FAIL`，最后一行 `PASS Network` 表示所选项全部通过。控制台成功时返回 0，任一失败返回 1。

| Probe | 实际检查 |
| --- | --- |
| `Dns` | 本机名非空，同步和异步正向查询均含 127.0.0.1，数字 ::1 匹配 IPv6，预取消保留令牌 |
| `Udp` | 两个同步数据报套接字，源端点、非零接收偏移和含零字节的载荷 |
| `Tcp` | 异步连接和接受，取消挂起的读取后复用连接，核对实际字节和单向关闭后的 EOF |
| `Http` | `HttpClientHandler`、本地 POST 的请求字节及 201 响应头和正文，服务端读完 GET 请求头后取消挂起请求 |
| `SocketsHttp` | 显式 `SocketsHttpHandler` 运行同一组 HTTP 检查 |
| `All` | 默认执行以上五项。仅构建单项会排除其他用例的源码 |

HTTP 服务端依赖 `TcpListener`。遇到连接或接收异常时先单独运行 `Tcp`。两种处理程序均设置 `UseProxy=false`，使用干净的测试环境，避免原生库另行读取进程的代理设置。

## 普通 net11.0 和应用控制台

从仓库根目录运行。将 `$tool` 和 `$pack` 指向本地构建的 windaot.dll 和锁定的 Android 运行时包。每次生成工程使用新目录。

~~~powershell
$p = 'evaluation/AndroidBcl/Network'
$out = Join-Path $env:TEMP ('WindNetwork-' + [guid]::NewGuid().ToString('N'))
dotnet build "$p/Network.csproj" -c Release --artifacts-path "$out/obj" -o "$out/il" -p:Probe=All -p:NuGetAudit=false
dotnet exec --fx-version 11.0.1 "$out/il/Network.dll"
$common = @("$out/il/Network.dll", '--platform', 'android', '--abi', 'x86_64', '--min-os', '24', '--runtime-pack', $pack)
dotnet $tool @common --check --report "$out/check"
dotnet $tool @common --android-project "$out/app" --android-permission android.permission.INTERNET
py -3 -B "$p/permissions.py" --tool $tool --runtime-pack $pack
~~~

`Network.dll` 不需要启动参数或外部夹具。普通应用在后台运行，界面会显示控制台结果。已有 adb shell 测试宿主可以用同一入口和空参数数组。单独导出的共享库需要宿主调用，不能直接当作 ELF 可执行文件运行。shell 进程的权限不能证明应用清单拥有同样的权限。

[权限回归](permissions.py) 仅导出工程，检查默认控制台、显式 INTERNET、NDK r16b 模板、窗口和 MSBuild 的清单及 windaot.json，并验证 11 种不适用的组合会被拒绝。控制台默认不添加权限。MSBuild 在指定 `WindAOTAndroidProject` 时使用 `<WindAOTAndroidPermission Include="android.permission.INTERNET" />`。SDK 捕获、已有 Activity 和 AAR 的权限由各自的宿主管理。

## net11.0-android 应用

将整个 Network 目录复制到独立目录，以保留 Android 子项目引用的两份共享文件。在 [SDK 捕获](../../AndroidSdk/PROJECT.md)要求的工具链上使用以下命令。`$sdk`、`$ndk` 和 `$jdk` 分别指向 Android SDK、NDK r27d 和 JDK 21。可选的本地 NuGet 源参数为 `-p "RestoreSources=$feed" -p "RestorePackagesPath=$out/packages"`。

~~~powershell
$source = Join-Path $out 'source'
Copy-Item -LiteralPath $p -Destination $source -Recurse
$project = Join-Path $source 'Android/AndroidNetwork.csproj'
py -3 -B evaluation/AndroidSdk/capture_project.py --project-copy $project --rid android-x64 `
  --sdk $sdk --ndk $ndk --jdk $jdk -p AndroidSdkBuildToolsVersion=37.0.0 `
  -p AndroidSdkBuildToolsVersionForCompile=37.0.0 -p NuGetAudit=false "$out/capture"
dotnet $tool --android-sdk "$out/capture" --runtime-pack $pack --check --report "$out/sdk-check"
dotnet $tool --android-sdk "$out/capture" --runtime-pack $pack --android-project "$out/sdk-app"
~~~

另建一份干净副本，在项目的 PropertyGroup 中加入 `<UseNativeHttpHandler>false</UseNativeHttpHandler>` 并重复捕获可验证便携路径。单项测试加入例如 `<Probe>Http</Probe>`。这两个属性属于项目本身。捕获脚本的 `-p` 只接受有限的构建设置。按导出工程的 BUILD.md 构建。包名为 `org.windaot.probes.network`，启动后查看界面或 `adb logcat -s WindNetwork`。每次观察新进程，避免将上次成功日志当作本轮结果。

## 处理程序回归

[handlers.py](handlers.py) 构建普通 net11.0 探针并做静态分析。必需参数是工具和 x64 运行时包。下面第二行的扩展参数都可省略。两个 `--sdk` 输入为前述 Probe=All 的完整捕获，分别使用 SDK 默认值与项目中的 false。导出工程内的 capture 子目录已经省略 managed 程序集，只用于后续原生构建。

~~~powershell
$mono = 'C:\Program Files\dotnet\packs\Microsoft.NETCore.App.Runtime.Mono.android-x86\11.0.1'
py -3 -B "$p/handlers.py" --tool $tool --runtime-pack $pack `
  --mono-x86 $mono --sdk "$out/capture" --sdk "$out/capture-sockets" --native-export "$out/sdk-app"
~~~

脚本校验分析报告中的开关和两种处理程序的实际可达方法。捕获中的开关和命令行显式值必须一致，冲突会在转译前被拒绝。可移植程序集的 runtimeconfig 与显式开关冲突也会报错。编译后修改 AppContext 不能切换已裁剪的分支。

## 处理程序、平台与边界

- 锁定的 Android System.Net.Http 把 `System.Net.Http.UseNativeHttpHandler` 声明为裁剪开关。普通程序集默认 false。Android SDK 37.2.31 默认 true，真实捕获的 `features` 和 `runtimeKnobs` 都包含该值。true 选择 `AndroidMessageHandler`，false 选择 `SocketsHttpHandler`，参见 [.NET Android 构建属性](https://github.com/dotnet/android/blob/main/Documentation/docs-mobile/building-apps/build-properties.md#usenativehttphandler)。WindAOT 在编译时确定选择，冲突的显式设置会报错。显式构造 `SocketsHttpHandler` 始终走 DnHttp。报告中的 `httpTransport=portable` 说明这条传输路径，识别默认处理程序还要核对 `featureSwitches`。
- 普通程序集若显式启用原生处理程序并使用 `HttpClientHandler`，缺失的 `Mono.Android` 绑定会使静态检查失败。以 `Probe=Http` 和 `Probe=SocketsHttp` 分别构建，给 `--check` 追加 `--feature System.Net.Http.UseNativeHttpHandler true`，前者应报 `CreateNativeHandler` 依赖缺失，后者仍应通过。
- [Android 网络权限](https://developer.android.com/develop/connectivity/network-ops/connecting)中的 INTERNET 在安装时授予。此探针没有读取网络状态，也不测试局域网。目标 37 的[本地网络保护](https://developer.android.com/privacy-and-security/local-network-permission)需要单独评估。Android 子项目仅为 127.0.0.1 允许明文 HTTP，参见[网络安全配置](https://developer.android.com/privacy-and-security/security-config)。此结果不能推断原生 curl 会执行应用的明文限制。
- 共享 [DNS](../../../runtime/core/platform/posix/dn2cpp_name_resolution_unix.cpp) 在 API 24 起才调用 getifaddrs 追加本机地址。Socket 的 accept4 和 epoll_create1 在 API 21 以下另有兼容分支。本次用 NDK r27d 的 clang++ 对五个网络 PAL 源文件在 API 21、24 逐一做了 C++11 语法检查，覆盖 armv7、arm64、x86、x86_64。r16b 的清单验证未验证旧系统套接字行为。

## 本次覆盖

Windows x64 官方 CoreCLR 11.0.1 的 All 和五个单项均通过。锁定的 Android x64 源码包下，普通 All、Http、强制 true 的 SocketsHttp 均通过静态分析，强制 true 的 Http 按预期报缺失的绑定。另用显式指定的 .NET 11.0.1 Mono x86 包和 Android x86 源码包分别通过 All 静态分析。Mono x86 的控制台 C++ 工程导出也已验证，生成代码保留了 System.Native 的 DNS、套接字和事件端口调用。Android SDK 37.2.31 默认值和显式 false 两次 x64 捕获及 C++ 工程导出均成功。handlers.py 含全部可选输入的六组检查均通过。默认捕获静态检查为 18,783 个方法、0 个编译缺口。报告保留 SDK 反射警告，唯一静默 QCall 为 `DebugDebugger_IsManagedDebuggerAttached`。以上验证范围不包含设备运行、外部 DNS、代理、HTTPS 或证书。

在 Windows 上使用官方 x86_64 Android 15 模拟器（API 35），先按 NDK r27d 的 API 24 桩检查 ELF 强导入，再运行签名应用。普通 net11.0 的 shell 入口与带 INTERNET 的控制台 APK 均通过五项，退出码均为 0。net11.0-android 的两次捕获都使用 Gradle 离线构建 release，确认权限已授予后启动 Activity。显式 false 的日志包含五项通过和 `PASS Network`。默认 true 初测只有 `Http` 失败，`AndroidMessageHandler.CopyHeaders` 经 JNI 转换 `IList<string>` 时缺少动态闭合的 Java 包装类型。此处将首次运行的结果保留为回归基线。

修复后，默认 true 使用原捕获重新导出，静态分析 18,788 个方法，无编译缺口。签名 release APK 冷启动后打印五项通过和 `PASS Network`，原生处理程序和显式便携处理程序在同一镜像中运行。`--native-export` 检查实际生成的 `JavaList<string>` 反射表。只有共享泛型方法体并不能证明可通过反射创建这个具体类型。裁剪只对 SDK 模式下可达的 Mono.Android 泛型 JNI 转换点补相应的引用类型包装器和句柄构造函数。其他动态反射仍需单独验证。
