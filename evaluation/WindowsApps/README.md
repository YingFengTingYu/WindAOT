# Windows 原生应用包

Windows 仍使用 `--platform windows`。默认 `desktop` 保留已有的 Win32 导出。应用模型通过 `--windows-model` 选择，架构通过 `--target` 选择。每个目标继续使用相应的 `win-x86`、`win-x64`、`win-arm` 或 `win-arm64` 锁定实现。可选 `--runtime-pack` 与 `--external-runtime-pack` 互斥。每个 AppX 或 XAP 只含一种原生架构。

## 已验证范围

[2026-12-31 对照和 UWP 记录](verified-20261231.json) 的 `stock` 是微软随工具链提供的 Direct3D 模板，`windaot` 是从同一份 net11.0 DLL 导出的原生程序。`activation: null` 表示没有运行结果。系统版本来自实际运行主机。没有使用 Windows 8、8.1、RT 或 Phone 设备。未完成商店认证。

| 模型 | SDK 和工具集 | 模板编译与打包 | WindAOT 验证 |
| --- | --- | --- | --- |
| `uwp` 或同义的 `uap` | 10.0.26100.0 / v145 | x86、x64、ARM64 | Windows 11 x86、x64 激活和测试通过，ARM64 交叉构建 |
| `uwp` | 10.0.22621.0 / v143 | ARM32 | ARM32 Universal 使用显式外部 BCL，Mobile 使用内置 BCL，均交叉构建 |
| `uwp --windows-family mobile` | 10.0.26100.0 / v145 | 同 UWP | x86 模拟器目标交叉构建。ARM32 对应移动设备 |
| `store` | 8.0 / v110、8.1 / v120 | 两代 x86、x64 都在 Windows 11 激活，ARM32 交叉构建 | 历史运行时移植中 |
| `phone81` | 8.1 / v120_wp81 | x86 和 ARM32 WinRT AppX | 历史运行时移植中 |
| `phone80` | 8.0 / v110_wp80 | x86 和 ARM32 Modern Native XAP | 历史运行时移植中 |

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
- `-Probe` 核对原生进程包身份、启动参数、指针宽度、WinRT、Direct3D 日志以及 Main 返回值。探针还在独立线程触发和捕获异常，然后调用 GC。测试用 `https://example.org:8443/path?q=2` 只构造 URI。未请求网络。

## 原生入口与 ABI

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
