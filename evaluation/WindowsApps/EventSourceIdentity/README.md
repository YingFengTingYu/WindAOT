# EventSource 并发身份读取

[探针](Program.cs)保留一个 GUID 已知的提供程序，随后让 4 个线程同时开始，每个线程注册 64 个不同名称的实例。每次注册后检查自己的实例和首个实例。等待线程退出并主动收集垃圾后，再次核对全部 257 个实例的名称、设置和 GUID，检查 GUID 互不相同。

这里覆盖[身份表](../../../runtime/core/intrinsics/dn2cpp_eventsource.cpp)的扩容和读取。互斥量必须由全部线程共享，读取方在释放锁前复制表项。测试使用有限个带名称的实例，不要求释放后回收身份表，也不检查事件投递或监听器。线程调度不确定，单次通过无法证明没有竞争。

[结果](identity.json)来自同一份 .NET 11 IL。CoreCLR 基线和 UWP x64 的 5 次[桌面入口对照](../console_host.py)均输出成功标记并返回 0。UWP 包通过静态检查，没有安装或激活。桌面对照复用包的原生目标文件，未验证 AppContainer、XP 系统或旧版 CRT 的运行行为。

## 复现

在 Windows 上使用 PowerShell 7，按[构建说明](../README.md)准备当前源码生成的 `$tool` 和锁定的 `$pack`。只对可信的本地构建运行[检查脚本](check.py)。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))).FullName
$case = 'evaluation/WindowsApps/EventSourceIdentity'
$il = "$work/il/EventSourceIdentity.dll"
$sdk = "${env:ProgramFiles(x86)}/Windows Kits/10"
dotnet build "$case/EventSourceIdentity.csproj" -c Release -m:2 --artifacts-path "$work/obj" -o "$work/il"
dotnet $tool $il --platform windows --windows-model uwp --target x64 --windows-sdk 10.0.26100.0 `
    --winmd "$sdk/UnionMetadata/10.0.26100.0/Windows.winmd" --runtime-pack $pack --compact-console `
    --windows-package WindAOT.EventSourceIdentity -o "$work/export"
py -3 -B "$work/export/windows/build.py" --diagnostics --jobs 2
py -3 -B "$case/check.py" "$work/export" --il $il --out "$work/identity.json"
```
