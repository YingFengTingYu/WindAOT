# UWP 窗口退出对照

[2026-12-31 本机结果](window-close-20261231.json) 使用 Windows 11 10.0.26300.0、SDK 10.0.26100.0 和同一交互用户。对照包来自 Visual Studio 18 随附的 C++ DirectX 和 .NET 10 UWP 模板。后者保持源文件及项目设置，分别用微软 NativeAOT 10.0.16 和 WindAOT 构建。两种编译器输出的项目哈希相同，每次又独立核对了包内 EXE 与对应编译器生成的原生文件。

| 窗口程序 | 架构 | 次数 | 进程退出码 | 请求关闭到进程退出 |
| --- | --- | ---: | ---: | ---: |
| 微软 Visual C++ DirectX | x86、x64 | 2 | 1 | 55–58 ms |
| 微软 NativeAOT CoreWindow、XAML | x86、x64 | 5 | 1 | 16–46 ms |
| WindAOT CoreWindow、XAML | x86、x64 | 5 | 1 | 14–65 ms |

脚本验证激活进程的包身份、可见的 CoreWindow、系统框架进程和唯一子窗口。窗口持续显示至少 4 秒，另对两份 x64 CoreWindow 延长至 9.5 秒。关闭操作为向该窗口的 `ApplicationFrameWindow` 发送 `WM_SYSCOMMAND / SC_CLOSE`。12 次进程退出均在发出请求后、开始移除包之前。相应时段在 Application、AppModel-Runtime/Admin 和 TWinUI/Operational 中没有匹配的异常、崩溃、挂起或激活错误事件。报告包含事件筛选条件和时间戳。日志覆盖有限，无法排除未写入这些日志的错误。

由此可以把本机这条关闭路径的退出码 1 与原版行为相对照。Windows 管理 [UWP 生命周期](https://learn.microsoft.com/en-us/windows/uwp/launch-resume/app-lifecycle)，其他系统版本或退出方式可能得到不同结果。测试继续分别报告进程码、可见性、关闭时序和应用自己的功能断言。宿主可以观测 Main 返回值时仍严格要求返回 0。本轮两个独立 DLL 探针均返回 0，Windows 记录的进程码分别为 0 和 1。

## 复现步骤

按 [模板说明](README.md) 准备独立副本。下面以 VS Developer PowerShell 中的微软 .NET 10 CoreWindow 模板为例。使用全新输出路径和未注册的包身份。微软 ILC 仅用于对照编译。

```powershell
$arch = 'x64'
MSBuild.exe $project -restore -t:Publish -m:1 -nodeReuse:false -p:Configuration=Release `
  "-p:Platform=$arch" "-p:RuntimeIdentifier=win-$arch" -p:AppxPackageSigningEnabled=false `
  -p:AppxBundle=Never -p:GenerateAppxPackageOnBuild=true -p:UapAppxPackageBuildMode=SideloadOnly
$dir = Split-Path $project
$package = (Get-Item "$dir\AppPackages\*\*.msix").FullName
$native = (Get-Item "$dir\bin\$arch\Release\*\win-$arch\native\ModernCore.exe").FullName
$sample = @{ Build = 'Microsoft NativeAOT'; Project = $project; Package = $package
             NativeImage = $native; Activation = "$dest\control" }
./evaluation/WindowsApps/Activate.ps1 -View -Appx $package -Out $sample.Activation
Start-Sleep -Seconds 16
./evaluation/WindowsApps/Measure-WindowClose.ps1 -Samples @($sample) -Out "$dest\comparison.json"
```

对 WindAOT 的同一项目使用导出的 AppX 和 `build-$arch\bin` 下的 EXE。C++ 对照使用 `stock.py` 生成的 AppX 和 `layout` 下的 EXE，可以省略 `Project`。将多份记录一起传给 `-Samples` 时，每次激活使用不同目录。普通 DLL 探针省略 `-View`，通过 `--diagnostics` 保留 Main 结果。
