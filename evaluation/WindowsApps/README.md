# Windows 原生应用包

Windows 仍使用 `--platform windows`。默认 `desktop` 保留已有的 Win32 导出。应用模型通过 `--windows-model` 选择，架构通过 `--target` 选择。每个目标继续使用相应的 `win-x86`、`win-x64`、`win-arm` 或 `win-arm64` 锁定实现。可选 `--runtime-pack` 与 `--external-runtime-pack` 互斥。每个 AppX 或 XAP 只含一种原生架构。

## 独立 BCL 对照

[BCL 能力矩阵](../../docs/WINDOWS-APP-BCL.md)按应用模型区分已接入的功能、尚未接入的系统能力和应用分区不可用的入口。签名 AppX 的测试方法见[本机签名包](Signed.md)和 [Windows 10 ARM32 来宾](ArmLab/README.md)。下列各项分别标明签名激活、无包身份的桌面对照和交叉构建。

[SDK 探针](Capabilities/sdk.py)逐架构编译应用分区声明并核对真实导入库与应用 API 清单，另从 SDK 的 WinMD 读取所查成员。2027-01-02 的[矩阵](Capabilities/sdk.json)覆盖 14 个目标、201 个原生入口和 30 个 WinRT 成员。`H`、`L`、`A` 分别表示声明、导入库和清单匹配，`n` 仅为同名项，`?` 表示缺少适用的清单。头文件和导入库必须来自相同的目标分区，单项命中不能证明设备可用。

先用导出工程的 `windows/build.py` 检查 SDK、CRT、清单和 PE，再运行探针。在可注册开发包的设备上用下文的 `Activate.ps1`。另可在 Windows x86/x64 PC 执行 [console_host.py](console_host.py)，它会重新核验包与 EXE 哈希、导入和 VCLibs，将同一次构建的托管转译对象与原生运行库换用[控制台入口](ConsoleHost.cpp)重链接。只用于刚构建的可信项目。这个进程没有包身份，不能验证 AppContainer 权限、激活与生命周期。Store 8.x 还需传入构建时的 `--kits` 等 SDK 参数。

| 最小用例 | 应用模型行为 | 本轮验证 |
| --- | --- | --- |
| [线程、区域性与反射](BclBehavior/README.md) | 检查 Monitor、线程局部状态、等待、Task、固定区域性、反射保留及动态代码开关 | 五个应用模型均通过打包检查。PC 与交叉构建结果分列在[记录](BclBehavior/behavior.json)中 |
| [前台线程与退出](EntryLifetime/README.md) | STA、MTA 等待前台线程后触发 ProcessExit，区分入口结果与系统退出码 | 本机 UWP 和两代 Store 的 x86、x64 各两种入口、两种参数，加六次复测。30 次输出与入口码匹配，15 次请求 0 中有 3 次进程码为 0 |
| [计时与超时](Clock/README.md) | 直接和反射读取计时器、信号量超时。Phone 8.0 缺少排除休眠时间的导入 | 三份签名包通过断言，Store 8.0 x64 正常退出 |
| [文件映射](Mapping/README.md) | LocalFolder 创建、覆盖和同名冲突 | 六份签名包通过断言，五份正常退出 |
| [官方 AES 用例](Official/AesTransforms/README.md) | 上游 AesCornerTests | 五份签名包各通过 8 项 |
| [离线证书扩展](OfflineExtensions/README.md) | 明确信任根、用途、有效期及扩展处理 | 六份签名包各通过 24 项，三份正常退出 |
| [官方 BCL 用例与异步 I/O](Official/README.md) | UWP 的异步绑定使用 CoreLib 的 `CreateThreadpoolIo` 分支。通用工作队列和等待保持原有实现 | UWP x86、x64 默认与显式 Mbed TLS 均通过 9 个上游 Fact。两个架构各做 32 轮 I/O 压力对照和未处理异常退出检查。ARM32 另运行不要求环回的 8 个用例 |
| [目录和异步文件](Files/README.md) | 校验目录身份和 Unicode 递归筛选，另以异步文件检查读写、预先取消和重开 | 14 个目录探针，UWP 四架构另有 I/O 包，x86 与 x64 的桌面对照 |
| [基元](Crypto/README.md)、[密钥](CryptoKeys/README.md)和[证书](CertificateInfo/README.md) | 区分 UWP 系统实现、8.x WinRT 和便携实现。验证合法输入、认证失败、空输入与操作限制 | SDK 和密钥接口按模型核对，另有 Windows .NET 互操作对照 |
| [系统链](SystemChain/README.md)、[应用策略](ChainUsage/README.md)与[托管 TLS](Security/README.md) | 单独指定链后端，或显式启用 Mbed TLS。验证错误名称、用途、有效期、信任根和 ALPN | UWP 系统链 28 项。14 个 ALPN 静态包，UWP 桌面对照各 84 项、Store 各 101 项 |
| [网络](Network/README.md) | 分列 DNS、Socket、出站 TCP 和三条 HTTP 路径。另见[独立 TLS 对端](Network/TlsTcp/README.md) | UWP 和 Store 8.0 的 x64 桌面对照分别验证 SNI、ALPN、同步 TLS 1.2、异步 TLS 1.3 与双向关闭 |
| [IPAddress 作用域](Network/Scope.cs) | IPv6 数字接口索引保留。应用分区缺少名称到接口索引的 IP Helper 入口，遇到接口名时抛出 `PlatformNotSupportedException`，防止静默变成索引 0 | UWP x64 26100，PE 195 个导入，WACK 通过。Windows 11 26300 控制台对照通过。开发者注册返回 `0x80073CFF`，未激活 |
| [异常重抛](../ScalarFrames/Program.cs) | VC11 用单元素计数构造保留第一段异常帧。重复和嵌套的 `ExceptionDispatchInfo` 在 GC 后仍保持正确的帧边界 | Store 8.0 x64，PE 197 个导入，WACK 6.2 通过。CoreCLR 与控制台均输出 `Scalar frames passed`。控制台传 `--argument=--dispatch-trace` |

```powershell
dotnet build evaluation/WindowsApps/Network -c Release -p:Probe=Scope -o "$dest/il"
dotnet $tool "$dest/il/NetworkScope.dll" --platform windows --windows-model uwp --target x64 `
  --windows-sdk 10.0.26100.0 --windows-package WindAOT.BclProbe.Scope64 -o "$dest/scope"
py -3 -B "$dest/scope/windows/build.py" --diagnostics --jobs 4
py -3 -B evaluation/WindowsApps/console_host.py "$dest/scope"
```

## 已验证范围

[2026-12-31 构建与激活记录](verified-20261231.json) 的 `stock` 包含 14 个微软 Direct3D 模板包，`windaot` 包含从同一份 net11.0 DLL 导出的 16 个原生包。每组在 Windows 11 上各激活了 6 个包。6 个 WindAOT 探针的 Main 均返回 0，进程退出码为 0 的有 1 个，为 1 的有 5 个。`activation: null` 表示没有 Windows 系统激活记录。没有使用 Windows 8、8.1、RT 或 Phone 设备。未完成商店认证。

[新增帧测试](frames-20261231.json) 包含 6 个 Windows 11 AppX 和 2 个 WP8 ARM XAP。前者逐个检查了最终窗口的三处像素。[Phone 兼容层测试](PhoneRunner.md) 另记录三个 WindAOT 包和一个微软模板包的实际 ARM 执行范围、返回与画面。

[现代 .NET UWP 项目与 AppContainer 测试](Projects.md) 记录了另 25 个包的检查。12 个原项目包和 8 个专项 DLL 包在 Windows 11 激活，另 5 个 ARM 项目包通过交叉链接与打包。验证覆盖 CoreWindow、XAML、WindEngine 示例和现有游戏项目。

另见 [窗口退出对照](WindowClose.md)。本机原版 Visual C++、微软 NativeAOT 和 WindAOT UWP 窗口在相同的系统关闭请求下都出现了进程退出码 1。报告独立记录宿主观察到的 Main 返回值、进程退出码和包移除结果。

[Store x86 终结器回归](finalizers-20261231.json) 使用原有 [TypeHandleTables](../TypeHandleTables/Program.cs)。它执行 `GC.Collect`、`GC.SuppressFinalize` 和继承的终结器调用。8.0 与 8.1 两个包在 Windows 11 上都得到与 CoreCLR 相同的输出和 Main 返回值 0。VC11 与 VC12 的 x86 原子操作含手写汇编，内联到 Clang 重新对齐栈的调用方时会覆盖用于栈寻址的 ESI。历史 x86 配置把 `xatomic.h` 的原语保留在独立函数中，保留原有 CRT 和锁语义。

[数组与枚举回归](arrays-20261231.json) 另覆盖 14 个目标。UWP、Store 8.0、Store 8.1 各自的 x86 和 x64 包在 Windows 11 运行，均通过 HSTRING 数组、嵌入空字符、枚举和字节缓冲区边界检查，Main 返回 0。其余为交叉链接和打包验证。

[结构体回归](structures-20261231.json) 在同样的 14 个目标上验证 WinMD 值类型和结构体数组。6 个 Windows 11 包通过了 `PropertyValue` 的实际往返并撤销注册。WP8 ARM 的结构体包和从原数组测试重新生成的 XAP 还通过了[兼容层的无显示测试](phone-abi-20261231.json)。

| 模型 | SDK 和工具集 | 模板编译与打包 | WindAOT 验证 |
| --- | --- | --- | --- |
| `uwp` 或同义的 `uap` | 10.0.26100.0 / v145 | x86、x64、ARM64 | Windows 11 x86、x64 激活和测试通过，ARM64 交叉构建 |
| `uwp` | 10.0.22621.0 / v143 | ARM32 | Universal 另在 Windows 10 ARM32 15035 来宾执行部分 BCL 包，Mobile 仅交叉构建 |
| `uwp --windows-family mobile` | 10.0.26100.0 / v145 | 同 UWP | x86 模拟器目标交叉构建。ARM32 对应移动设备 |
| `store` | 8.0 / v110、8.1 / v120 | 两代 x86、x64 都在 Windows 11 激活，ARM32 交叉构建 | 两代 x86、x64 在 Windows 11 激活，ARM32 在 Windows 10 15035 来宾执行部分 BCL 包 |
| `phone81` | 8.1 / v120_wp81 | x86 和 ARM32 WinRT AppX | x86 模拟器与 ARM32 实机目标交叉构建 |
| `phone80` | 8.0 / v110_wp80 | x86 和 ARM32 Modern Native XAP。WPR 只看到模板清屏 | x86 模拟器目标交叉构建，ARM32 设备目标另经 WPR 执行 |

Windows RT 8/8.1 对应 Store ARM32。Phone 8.1 使用独立的 PhoneIdentity、6.3.1 先决条件和 Phone VCLibs。Phone 8.0 使用原生 Direct3D、WMAppManifest.xml 和系统 CRT，范围不含 Silverlight、XNA 或手机 CLR。AppX 用 SDK 的 MakeAppx 打包，XAP 用微软原生 VC 项目使用的清单验证与 XapPackager 任务。包内不需要托管运行库。

## 从现代 .NET UWP 项目到 AppX

使用可信项目和独立的工作副本。导出会运行项目的 MSBuild 目标、还原包并执行源生成器。WindAOT 将标准中间输出和发布位置指向临时目录，项目自定义目标仍可以写入它们指定的目录。

```powershell
$tool = (Resolve-Path path/to/windaot.dll).Path
$dest = Join-Path $env:TEMP ('WindUwp-' + [guid]::NewGuid().ToString('N'))
dotnet $tool $project --windows-model uwp --target x64 -o "$dest\app"
python -B "$dest\app\windows\build.py" --jobs 4 --diagnostics
$package = (Get-ChildItem "$dest\app\build-x64" -Filter *.appx).FullName
pwsh -NoProfile -File evaluation/WindowsApps/Activate.ps1 -View -Capture `
  -Appx $package -Out "$dest\window"
```

`$project` 为原始的 `.csproj`。支持单个 `net10.0-windows` 或 `net11.0-windows` UWP 可执行项目，默认 Release。保留面向 Windows 的引用、CsWinRT、项目的 `PublishAot` 设置及生成的 XBF、PRI、图标和包内容。标准 `UseUwp` 和 XAML 工程使用带 UWP 构建工具的 Visual Studio MSBuild。可用 `--uwp-msbuild <MSBuild.exe>` 指定实例。若自定义项目自行生成清单且不依赖 VS 专用任务，可用 `--uwp-msbuild dotnet`。

- `--uwp-configuration` 选择构建配置。`--windows-sdk` 和 `--min-os` 不得低于项目要求。未指定时，SDK 使用所选架构的本机 SDK，最低版本取项目平台要求与清单下限的较大者。保留单一原始设备族，多个设备族可用 `--windows-family` 选择。x86、x64 和 ARM64 使用项目 SDK 的发布资产。ARM32 使用临时注册的锁定 `win-arm` 运行时包，见 [工具链和复现方法](Projects.md#arm32)。
- `--uwp-manifest`、`--uwp-assets` 和 `--uwp-resources` 分别指定清单、Assets 目录和 .resw 目录或列表。可传相对于项目的路径，或用单引号传入 `'@PropertyName'` 读取构建完成后的 MSBuild 属性。列表每行是相对于列表所在文件夹的 .resw 文件路径。已有 resources.pri 时不能再次提供 .resw。仅接受一个 AppContainer 应用，不打包未经审查的附加原生 DLL 或卫星程序集。
- 转换使用项目自身的托管编译、ILLink 与 CsWinRT 生成代码。通过临时 MSBuild 目标接管 NativeCompile，保留依赖注解。中间步骤仅为 `RdXmlFile` 指明的程序集保留输入，最终由 ILDiet 和转换器按成员处理 [rd.xml](../DirectiveRoots/rd.xml)、支持的链接描述文件和反射契约。项目自定义的 AppContext 选项在模块初始化前写入。使用可移植线程池、禁用动态代码和独立托管 TLS。原生输出始终绑定目标架构对应的锁定 .NET 11 BCL。
- 原项目负责调用 `CoreApplication.Run` 或 `Application.Start`，并拥有窗口和图形表面。不要另传 `--direct3d`。窗口测试检查前台窗口所属进程、包身份和激活时间，再关闭并移除测试包。只在已有测试机开发者注册环境中使用，不会为测试安装证书。原应用已注册时改用独立测试身份。请留意预编译 PRI 和其他依赖中已有的身份引用。

以下脚本复现标准工程、AppContainer 文件与 COM 测试。运行测试前关闭使用同一测试身份的应用。

```powershell
python -B evaluation/WindowsApps/test_imports.py
./evaluation/WindowsApps/Test-Bindings.ps1 -Tool $tool -Out "$dest\bindings"
./evaluation/WindowsApps/Test-Project.ps1 -Tool $tool -Out "$dest\contracts" -Arch x64
./evaluation/WindowsApps/Test-Uwp.ps1 -Tool $tool -Out "$dest\probes" -Arch x86
```

用 `modern.py --template <本机 .vstemplate> --output <新目录> --name ModernCore` 实例化 Visual Studio 的 Windows UAP .NET BlankCoreApplication 或 BlankXamlApplication。默认只替换模板参数。可选的 `--framework net11.0` 会在生成记录中注明 TFM 调整。仓库不分发微软模板。

## 从 DLL 到 UWP

在受信任的 Windows 工作区中准备 .NET 11、Python 3.11 以上、CMake、Ninja、相应 MSVC Store CRT、同架构的 VCLibs AppX 及 [Windows SDK](https://learn.microsoft.com/en-us/windows/apps/windows-sdk/downloads-archive)。下例使用已有的 [锁定运行时集合](../../tools/Bcl/README.md)。输出位置需要事先不存在。

```powershell
$bundle = (Resolve-Path artifacts/s2/bundle32).Path
$kit = 'C:\Program Files (x86)\Windows Kits\10'
$sdk = '10.0.26100.0'
$dest = Join-Path $env:TEMP ('WindApps-' + [guid]::NewGuid().ToString('N'))
dotnet build src/WindAOT -c Release -o "$dest\tool" "-p:WindAOTBclBundle=$bundle"
dotnet build evaluation/WindowsApps/Managed -c Release -o "$dest\probe"
dotnet "$dest\tool\windaot.dll" "$dest\probe\WindowsProbe.dll" --platform windows --target x64 `
  --windows-model uwp --windows-sdk $sdk --windows-toolset v145 --min-os 10.0.19041.0 `
  --winmd "$kit\UnionMetadata\$sdk\Windows.winmd" --windows-package WindAOT.Test.uwp.x64.universal -o "$dest\export"
python -B "$dest\export\windows\build.py" --direct3d --diagnostics --jobs 4
pwsh -NoProfile -File evaluation/WindowsApps/Activate.ps1 -Probe `
  -Appx "$dest\export\build-x64\WindowsProbe-x64.appx" -Out "$dest\activation"
```

- 选定 SDK 需要有对应的头文件、架构导入库、元数据和打包工具。可用 `--sdk-root`、`--sdk-lib-root`、`--vc-tools` 和 `--vclibs` 指定非默认位置。例如 ARM32 使用 v143 的 Hostx64/arm、Store CRT 和含 ARM 库的 22621 SDK。不会回退到桌面 CRT。工具链指纹变化需重新创建构建目录。
- UWP 使用四段最低版本，PE 使用 10.0，AppX 单独记录 MinVersion、MaxVersionTested 和设备族。支持 `universal`、`desktop` 和 `mobile`。8.0 与 8.1 分别使用 6.2 和 6.3 的 PE 基线。目标 SDK 的 API 导入检查无法保证所有 API 在更早系统上存在。
- MSBuild 的 `WindAOT` 目标支持 `WindAOTWindowsModel`、`WindAOTWindowsSdk`、`WindAOTWindowsToolset`、`WindAOTWindowsFamily`、`WindAOTMinOS`、`WindAOTWinMD` 和包身份属性。配置名与 CLI 逐项对应，例如 `WindAOTWindowsPackage` 对应 `--windows-package`。
- 生成的包未签名。脚本用 MakeAppx 解包后执行 [开发注册](https://learn.microsoft.com/en-us/powershell/module/appx/add-appxpackage?view=windows-11)，再通过 [IApplicationActivationManager](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-iapplicationactivationmanager-activateapplication) 激活。请使用独立身份、开启开发模式的非提升交互用户。脚本拒绝覆盖已有包，测试完成后撤销本次注册。缺失的微软框架可通过 `-Framework` 指定。不会安装签名证书。
- `-Probe` 核对原生进程包身份、启动参数、指针宽度、WinRT、Direct3D 日志以及 Main 返回值。探针还在独立线程触发和捕获异常，检查工作线程运行和等待期间的实际 GC 次数与存活引用。测试用 `https://example.org:8443/path?q=2` 只构造 URI。未请求网络。

## 8.x 目标

先按下文准备对应的历史工具集。下面的例子复用同一个工具和探针 DLL。Phone 的模型与 SDK 分别选 `phone80` / `8.0` 或 `phone81` / `8.1`，使用相应 Windows Phone Kits 下的 Windows.winmd。Phone 8.0 元数据位于 `Windows MetaData`，8.1 位于 `References\CommonConfiguration\Neutral`。

```powershell
$metadata = Join-Path $kitParent 'Windows Kits\8.1\References\CommonConfiguration\Neutral\Windows.winmd'
dotnet "$dest\tool\windaot.dll" "$dest\probe\WindowsProbe.dll" --platform windows --target x64 `
  --windows-model store --windows-sdk 8.1 --windows-package WindAOT.Test.s81.x64.universal `
  --winmd $metadata -o "$dest\store81"
python -B "$dest\store81\windows\build.py" --kits $kitParent --clang $clangCl --direct3d --diagnostics --jobs 4
pwsh -NoProfile -File evaluation/WindowsApps/Activate.ps1 -Probe `
  -Appx "$dest\store81\build-x64\WindowsProbe-x64.appx" -Framework $matchingSignedVCLibs -Out "$dest\store81-run"
```

- 微软模板用各代原配的 VC 编译器。WindAOT 输出的 C++11 需要更新的前端。x86 和 x64 使用 clang-cl 18.0.4，ARM32 将 `--clang` 改成 `--arm-compiler` 并传入 v143 的 `Hostx64\arm\cl.exe`。两条路径均使用各代头文件、SDK、CRT、链接器和打包工具。VC11 ARM 在包含 yvals.h 时单独允许前端版本差异，保留 release DLL CRT 与迭代器模式检查。这个组合有 ABI 风险，ARM 实机运行尚未验证。
- 所有包核对目标 PE、导入库及 CRT，依赖框架的包还检查 VCLibs 导出。Store 使用 WACK 的 `SupportedAPIsXML-6.2.0.xml` 和 `SupportedAPIsXML-6.3.0.xml`。Phone 8.0 使用 Marketplace 的 `AllowList.xml`，Phone 8.1 使用 WACK 的 `AllowList81.xml`，只读取 PublicAPI。可用 `--api-list` 指定对应文件。UWP x86/x64 使用可用的 WACK 目标列表，ARM 使用目标 SDK 导入库。
- 协作式 GC 只在注册线程已停靠或安全等待时扫描。外部回调返回后可退出协作范围，等待线程在返回托管代码前重新参与同步。探针覆盖活动线程、等待中的根、`WaitAny` 和 `WaitAll`。遇到长时间不返回的原生调用可能推迟收集。Phone 的文件映射等缺少目标 API 的操作会报告不支持。静态导入检查和 Windows 11 测试无法验证旧系统上的 ABI、内存预算及设备行为。

Phone 8.1 记录采用 VS 2013 Update 5 的 `packages/Win81_SDK/Windows App Certification Kit x64-x86_en-us.msp` 中的 WACK 3.3 清单。使用 7-Zip 提取 `fil4d261269fd3899d87e07d0614c84245a` 与 `cat1de82860db02f762c5f65a73daa31f3e`，分别命名为 `AllowList81.xml`、`wack.cat`，用 `signtool verify /pa /c wack.cat AllowList81.xml` 核验后通过 `--api-list` 指定。另用本机 WACK 10 同名文件核过两份导入表。

## 同步文件操作和终结器

[文件与 GC 实测记录](storage-20261231.json) 记录 24 个使用正式 `std::call_once` 的包，包含上面的两项类型句柄回归。Windows 11 上的 14 次激活均核对包身份、预期输出、Main 返回 0 和撤销注册。13 次进程码为 1，1 次为 0。按激活时间及包或进程身份查询应用程序日志，没有发现对应的 1000、1001、1002、1026 事件。记录还保留了修复前两次 Store x86 访问冲突的模块、偏移和哈希。那两次都没有 Main 结果。

| 原始 net11.0 输入 | Windows 11 实际激活 | 只交叉构建和打包 |
| --- | --- | --- |
| [UwpFiles](Files/Program.cs) | UWP、Store 8.0 和 8.1 的 x86、x64 | UWP ARM32/ARM64、两代 Store ARM32、两代 Phone x86/ARM32 |
| [WindowsStorage](Storage/Program.cs) | Store 8.0 x86、8.1 x64、UWP x64 | WP8 ARM32 |
| [WindowsFinalizers](Finalizers/Program.cs) | Store 8.0 x86、8.1 x86、UWP x64 | WP8 ARM32 |
| [TypeHandleTables](../TypeHandleTables/Program.cs) | Store 8.0 和 8.1 x86 | 无 |

`UwpFiles` 保留了主版本 10 的断言。8.x 应用在 Windows 10 以上可查询可选的 `AnalyticsInfo` 契约。旧系统没有该契约时，版本查询报告失败，不能用构建 SDK 或最低版本充当实测版本。`WindowsStorage` 独立验证两个交错目录游标、提前释放、80 个文件的字节内容、Unicode、递归筛选和删除，不要求此版本接口。

UWP 和 8.x 只对锁定框架中匹配签名和调用约定的 `CreateFileW` 导入使用共享的 `CreateFile2` 适配层。UWP 保留重叠 I/O。SDK 10.0.26100.0 的 x64 安全探针已在 PE 中核对 `CreateFile2`，重链接的桌面进程读取了包含证书和密钥的测试文件。直接用户导入仍要通过目标 SDK、CRT 和导入表检查。

8.x 优先使用句柄查询，若提供程序在首次目录查询时不支持该操作，使用同一已登记目录的 `FindFirstFileExW` 和 `FindNextFileW`。扫描中途不会切换游标。重叠文件 I/O、线程池 I/O 和设备控制仍受历史应用分区限制。

Phone 8.0、8.1 的 `minwin/memoryapi.h` 只向 PC 应用公开 `CreateFileMappingFromApp`、`MapViewOfFileFromApp`、`FlushViewOfFile` 和 `UnmapViewOfFile`。两个 SDK 的 ARM32 和 x86 预处理结果一致。即使 `WindowsPhoneCore.lib` 和 PublicAPI 表含这些名字，最终 PE 检查也拒绝它们。UWP ARM 包核查了对应 SDK 和 CRT，未套用 x86/x64 的 WACK 表。

[文件映射探针](Mapping/README.md)区分 UWP 框架路径、Store 8.x 的文件映射 PAL 和 Phone 8.x 的明确拒绝，检查 Unicode 文件名、非对齐视图、刷新失败及错误清理。

并发测试使用四个工作线程注册、抑制和重新注册终结器，断言执行 96 次、误调用 0 次。桌面 x64 另有六组 CoreCLR 对照，`DependentReachability` 按其[原始成功条件](../DependentReachability/README.md)检查退出 100 和 16 行输出，两种 GC 模式各运行三次。临时 WPR 诊断见 [Phone 运行说明](PhoneRunner.md)。

```powershell
./evaluation/WindowsApps/Test-Uwp.ps1 -Tool $tool -Out "$dest\io" -Arch x64 `
  -Cases UwpFiles,WindowsStorage,WindowsFinalizers
```

Store 和 Phone 可用上述 DLL 导出命令替换输入，使用 `--compact-console` 与 `--diagnostics`。在 Windows 11 对 Store 包运行 `Activate.ps1` 时提供匹配的 `-Framework`，不要传入仅适用于 WindowsProbe 的 `-Probe`。

## 原生入口与 ABI

`Activate.ps1 -View -Capture` 可检查持续运行的窗口。脚本核对进程包身份和可见的 CoreWindow，只采集目标窗口。可用 `-ViewAction` 传入脚本块，对参数中的窗口执行额外检查。关闭请求、进程退出码、是否由注销触发退出和包移除结果单独记录。窗口可见或帧哈希变化本身不能证明输入生效或应用正常返回。测试使用独立的包身份，遇到已安装的同名应用会中止。

[CoreApplication](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.core.coreapplication.run) 激活窗口并向 Main 传递单个完整参数。默认入口使用 MTA 工作线程，标有 STAThread 的入口使用窗口线程。首次激活后不重复初始化运行时。应用包目前使用 invariant globalization 和 UTF-8 精简控制台，独立托管 TLS 默认禁用。UWP 可显式启用 [Mbed TLS 的 X509Chain 和 SslStream](Security/README.md)。运行期间可用 `--diagnostics` 将输出记录在 LocalState。启用 `--direct3d` 后，`WindowsSurface` 提供固定尺寸的 BGRA8 帧提交。

Direct3D 构建使用目标 SDK 的 `fxc.exe` 预编译着色器。用上面的 DLL 步骤将输入换成 [FrameProbe](Frames/FrameProbe.csproj) 默认 MTA 版本，构建时选择 `--direct3d --diagnostics`。执行 `pwsh -File evaluation/WindowsApps/Check-Gradient.ps1 -Appx $package -Out $newDirectory`，旧 Store 包按需附加 `-Framework $matchingSignedVCLibs`。脚本用 `hold` 激活，等待 24 帧完成，取样最后一帧再发出关闭请求。六个窗口宽度的 1/4、1/2、3/4 处 RGB 均为 (192,230,63)、(128,230,127)、(64,230,191)。该模式验证显示与关闭，普通启动另行验证 Main。首次 Store 8.0 x86 取样成功后遇到日志文件共享冲突，改为共享读取并对锁冲突限时重试后全部复测通过。

UWP 的 HTTP 和 HTTPS 使用 Windows 原生传输。构建 SDK 和最低系统都达到 10.0.20348.0 时选用 WinHTTP，其他 UWP 目标使用 Windows.Web.Http。[本机回环测试](Http/check.py) 分别验证两种传输的流式读写、中止、重定向、策略和不受信任的证书。用 Store CRT 对同一对象做链接检查，实际请求由桌面进程执行。这组桌面回环未添加豁免，包内联网另测。

Windows Store 和 Phone 8.0、8.1 共用 [StreamSocket 后端](../../src/WindAOT/templates/windows/StoreHttp.cpp)。在 Windows x64 主机运行 `py -3 -B evaluation/WindowsApps/Http/store.py` 可测试本地 HTTP/1.0 和 HTTP/1.1、请求和响应分块、上传流量控制、尾标、取消和不受信任的 TLS 证书。另见[三种传输的托管回环测试](Network/HttpBridge/README.md)。本机签名包显式声明联网能力，见 [HttpClient 联网实测](Http/Managed/README.md)和 [TcpClient + SslStream 联网实测](Network/TlsWeb/README.md)。两代 Store 的系统 HTTPS 未收到完整响应，显式 Mbed TLS 路径完成了请求。目标设备上的网络策略及操作系统 TLS 支持仍会影响结果。

[WindAOT.Windows](../../src/WindAOT.Windows) 提供 HSTRING 和接口所有权操作。[探针](Managed/Program.cs) 演示 WinRTMethod、Cdecl 原始导入、HRESULT 和尾置返回指针。指定 `--winmd` 后，转换器读取原始接口、IID、重载名和槽位，校验静态导入并生成 QueryInterface 和调用代码。构建会核对 SDK 元数据哈希。项目记录保留在 `windaot.json`，工具链和 PE 导入核查记录在 `toolchain.json` 与 `package.json`。

[数组探针](Arrays/Program.cs) 使用未投影的 [WinMD 方法签名](https://learn.microsoft.com/en-us/uwp/winrt-cref/winmd-files) 和 [WinRT 类型系统](https://learn.microsoft.com/en-us/uwp/winrt-cref/winrt-type-system)。支持标量、32 位枚举、HSTRING、非泛型接口、对象句柄和这些元素的一维数组。签名还原省略的数组长度，独立判断显式 out 参数和方法返回值。

| WinRT 传参 | 原始 C# 参数 | 所有权 |
| --- | --- | --- |
| PassArray / FillArray | `uint count, T* data` | 调用方提供输入或输出缓冲区，调用期间保持地址有效 |
| ReceiveArray / 数组返回值 | `uint* count, T** data` | 先逐项释放返回的 HSTRING 或接口，再用 `WindowsRuntime.FreeArray` 释放系统分配的数组 |
| 枚举 | `int` 或 `uint` | 读取枚举底层类型，标志枚举使用无符号值 |

这里的 `T` 表示实际 ABI 元素类型，例如 `byte` 或 `nint`。现代 .NET 项目使用已有的 CsWinRT 投影。原始绑定不推测参数化接口 IID。签名测试会拒绝错误符号位、长度、指针层级和用整数代替结构体的声明。

[结构体探针](Structures/Program.cs) 用 `Windows.Foundation.IPropertyValueStatics` 按值传入 Point、Rect、TimeSpan 和 Guid，通过 `IPropertyValue` 取回结果并检查相邻内存，还验证了 Point 数组。将上述 DLL 步骤的项目换成 `evaluation/WindowsApps/Structures`、输入文件换成 `WinrtStructures.dll`，执行 `Activate.ps1` 时去掉 `-Probe`。应有两条 PASS 输出且 Main 返回 0。额外两次构建分别加入 `-p:DefineConstants=INVALID_PACK` 与 `-p:DefineConstants=INVALID_SHAPE`，前者指定非默认打包，后者将第一个 float 改为同宽的 int。两种 DLL 都必须在导出阶段被拒绝。

手写导入的原始结构体与导入声明位于同一个程序集。使用默认打包的顺序布局，按 WinMD 字段顺序声明整数、浮点数、32 位枚举、Guid 或其他满足相同条件的结构体。WinRT Boolean 和 Char16 的原始字段用 `byte` 和 `ushort`。结构体中不支持托管引用、自动布局、显式重叠、内联数组或自定义封送。转换器比较字段类型和嵌套布局，`windaot.json` 中的 `windowsPackage.abiStructures` 记录生成的 C++ 字段类型。

## 复现原始模板

使用有权使用的微软安装介质。历史工具来自 [VS 2012 Express for Windows 8](https://download.microsoft.com/download/6/e/c/6ec5b3cf-cc0d-448a-9846-8af059de7f72/vs2012_winexp_enu.iso) 与 [VS 2013 Community Update 5](https://download.microsoft.com/download/A/A/D/AAD1AA11-FF9A-4B3C-8601-054E89260B78/vs2013.5_ce_enu.iso) 中的微软签名组件。UWP 使用 VS 18 的 Microsoft.VisualStudio.VC.Templates.Windows.UAP.Resources。仅取所需文件，保留 SDK 和 VC 安装目录布局，不把微软模板、库或安装包提交到仓库。

| 模型 | 模板目录 | 特殊要求 |
| --- | --- | --- |
| UWP | VC / Windows UAP / DirectXUAP | 用 `--platform-winmd` 可指定同版本 VC 的 C++/CX 元数据 |
| Store 8.0 | VSWinExpress / VC / Windows Store / Direct3DApp | VS 2012 模板与 v110 |
| Store 8.1 | VC / Windows Store / DirectXApp | VS 2013 模板与 v120 |
| Phone 8.1 | VSWinExpress / VC / Windows Phone 8.1 / PhoneDirectXApp | Windows Phone Kits 与 Phone VCLibs |
| Phone 8.0 | WindowsPhoneDirect3DApp.zip | VC/WPSDK/WP80、Phone SDK Marketplace 清单验证和 MSBuild 任务 |

```powershell
python -B evaluation/WindowsApps/stock.py --model store --sdk 8.1 --arch x64 `
  --kits $kitParent --template $vstemplate --output "$dest\stock"
$package = (Get-ChildItem "$dest\stock" -Filter *.appx).FullName
pwsh -NoProfile -File evaluation/WindowsApps/Activate.ps1 -Stock -Appx $package `
  -Framework $matchingSignedVCLibs -Out "$dest\stock-run"
python -B evaluation/WindowsApps/evidence.py --stock "$dest\stock" --export "$dest\export" `
  --activation "$dest\stock-run" "$dest\activation" --output "$dest\summary.json"
```

`$kitParent` 是含 Windows Kits、Windows Phone Kits、Microsoft SDKs、MSBuild 和旧版 VS 的目录。使用原始 .vstemplate 参数替换和目标文件名，通过 fxc、cl /ZW 及对应链接器构建，保留 C++ 与着色器源码，按 SDK 规则填入架构、依赖和资源索引。记录原始输入哈希与具体工具调用。模板验证只要求包身份正确且进程保持运行 4 秒，无内容正确性断言。汇总时再次核对包、EXE、架构、PE 头、导入和激活回执。时间戳、GUID 和构建路径可能导致重建后的二进制哈希不同。
