# Windows 原生应用包

Windows 仍使用 `--platform windows`。默认 `desktop` 保留已有的 Win32 导出。应用模型通过 `--windows-model` 选择，架构通过 `--target` 选择。每个目标继续使用相应的 `win-x86`、`win-x64`、`win-arm` 或 `win-arm64` 锁定实现。可选 `--runtime-pack` 与 `--external-runtime-pack` 互斥。每个 AppX 或 XAP 只含一种原生架构。

## 已验证范围

[2026-12-31 构建与激活记录](verified-20261231.json) 的 `stock` 包含 14 个微软 Direct3D 模板包，`windaot` 包含从同一份 net11.0 DLL 导出的 16 个原生包。每组在 Windows 11 上各激活了 6 个包。`activation: null` 表示没有运行结果。没有使用 Windows 8、8.1、RT 或 Phone 设备。未完成商店认证。

| 模型 | SDK 和工具集 | 模板编译与打包 | WindAOT 验证 |
| --- | --- | --- | --- |
| `uwp` 或同义的 `uap` | 10.0.26100.0 / v145 | x86、x64、ARM64 | Windows 11 x86、x64 激活和测试通过，ARM64 交叉构建 |
| `uwp` | 10.0.22621.0 / v143 | ARM32 | ARM32 Universal 使用显式外部 BCL，Mobile 使用内置 BCL，均交叉构建 |
| `uwp --windows-family mobile` | 10.0.26100.0 / v145 | 同 UWP | x86 模拟器目标交叉构建。ARM32 对应移动设备 |
| `store` | 8.0 / v110、8.1 / v120 | 两代 x86、x64 都在 Windows 11 激活，ARM32 交叉构建 | 两代 x86、x64 在 Windows 11 激活和测试通过，ARM32 交叉构建 |
| `phone81` | 8.1 / v120_wp81 | x86 和 ARM32 WinRT AppX | x86 模拟器与 ARM32 实机目标交叉构建 |
| `phone80` | 8.0 / v110_wp80 | x86 和 ARM32 Modern Native XAP | x86 模拟器与 ARM32 实机目标交叉构建 |

Windows RT 8/8.1 对应 Store ARM32。Phone 8.1 使用独立的 PhoneIdentity、6.3.1 先决条件和 Phone VCLibs。Phone 8.0 使用原生 Direct3D、WMAppManifest.xml 和系统 CRT，范围不含 Silverlight、XNA 或手机 CLR。AppX 用 SDK 的 MakeAppx 打包，XAP 用微软原生 VC 项目使用的清单验证与 XapPackager 任务。包内不需要托管运行库。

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

## 原生入口与 ABI

`Activate.ps1 -View -Capture` 可检查持续运行的窗口。脚本核对进程包身份和可见的 CoreWindow，只采集目标窗口。可用 `-ViewAction` 传入脚本块，对参数中的窗口执行额外检查。关闭请求、进程退出码、是否由注销触发退出和包移除结果单独记录。窗口可见或帧哈希变化本身不能证明输入生效或应用正常返回。测试使用独立的包身份，遇到已安装的同名应用会中止。

[CoreApplication](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.core.coreapplication.run) 激活窗口并向 Main 传递单个完整参数。默认入口使用 MTA 工作线程，标有 STAThread 的入口使用窗口线程。首次激活后不重复初始化运行时。应用包目前使用 invariant globalization、UTF-8 精简控制台和禁用的 TLS。运行期间可用 `--diagnostics` 将输出记录在 LocalState。启用 `--direct3d` 后，`WindowsSurface` 提供固定尺寸的 BGRA8 帧提交。

[WindAOT.Windows](../../src/WindAOT.Windows) 提供 HSTRING 和接口所有权操作。[探针](Managed/Program.cs) 演示 WinRTMethod、Cdecl 原始导入、HRESULT 和尾置返回指针。指定 `--winmd` 后，转换器读取原始接口、IID、重载名和槽位，校验静态导入并生成 QueryInterface 和调用代码。当前支持标量、HSTRING、非泛型接口及对象句柄。泛型、数组和结构参数等不受支持的签名会拒绝导出。构建会核对 SDK 元数据哈希。项目记录保留在 `windaot.json`，工具链和 PE 导入核查记录在 `toolchain.json` 与 `package.json`。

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
