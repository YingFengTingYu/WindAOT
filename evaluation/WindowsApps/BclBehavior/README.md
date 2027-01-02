# Windows 打包应用的线程、区域性与反射回归

[探针](Program.cs)使用一份 net11.0 IL。CoreCLR 基线传入 `--jit`，目标包使用无参入口。各检查有独立的失败码，全部通过返回 0。

| 失败码 | 断言 |
| --- | --- |
| 1、2 | 参数正确。CoreCLR 的 `RuntimeFeature.IsDynamicCodeSupported` 和 `IsDynamicCodeCompiled` 为真，所测 AOT 程序二者为假 |
| 11–13 | 工作线程有独立的托管线程 ID 和 `[ThreadStatic]` 字段。`Monitor.Wait` 释放锁，两个线程用 `Pulse` 和 `PulseAll` 交接后仍持有锁。检查超时、Join 结果和 `Volatile.Read` |
| 14–16 | `Task.Run` 中的 `Interlocked.CompareExchange` 返回原值。`AutoResetEvent` 初始未就绪，一次通知只允许一次成功轮询 |
| 21–26 | 当前文化与 UI 文化均为 invariant。检查数值格式、十进制解析、闰日、自定义日期格式和忽略大小写的序数比较。启用 `PredefinedCulturesOnly` 时构造 `fr-FR` 抛出 `CultureNotFoundException` |
| 31–34 | 给类型参数标注 `DynamicallyAccessedMembers`，通过 `Activator` 创建对象，反射写入并读回属性，带参调用实例方法并读取方法上的自定义属性 |

## 结果

[检查记录](behavior.json)区分 `jitExit`、`desktopExit` 和 `activation`。本次 CoreCLR 基线退出 0。UWP 10.0.26100.0 x64、Store 8.0 x86 和 Store 8.1 x64 用[桌面宿主](../console_host.py)重链接各自打包编译的目标文件，均退出 0。Store 8.1 x64 控制组没有输出成功文本，另以 `--argument=--jit` 传入相反预期，程序返回 2。CoreCLR 无参运行同样返回 2。Phone 8.0 ARM32 和 Phone 8.1 x86 只做交叉构建。这里没有注册或激活任何包，也没有验证 UI 线程阻塞、设备语言配置或旧系统调度。

五次导出都出现了 7 个用户代码和 2 个框架代码的反射警告。它们来自反射辅助方法中类型参数的未知备选值和特性读取路径。本用例传入的具体类型保留了目标成员，三个 PC 控制组的行为断言均通过。未添加测试程序集反射根或链接描述文件。结果不保证任意运行时提供的类型、裁剪后的其他成员或动态生成代码可用。

五个目标另行传入 `--invariant-globalization false` 均在导出时被拒绝。该限制由 [WindAOT 的配置检查](../../../src/WindAOT/Arguments.cs) 实施。目标系统的 NLS 与 WinRT 入口另见 [SDK 记录](../Capabilities/sdk.json)。

## 复现

在仓库根目录运行 PowerShell 7。按[构建说明](../README.md)设置 `$tool`、`$pack`、`$storeKits`、`$phoneKits`，以及指向 clang-cl 18 和 v143 Hostx64/arm/cl.exe 的 `$clangCl`、`$armCompiler`。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$work = (New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))).FullName
$il = "$work/il/BclBehavior.dll"
dotnet build evaluation/WindowsApps/BclBehavior/BclBehavior.csproj -c Release `
    --artifacts-path "$work/obj" -o "$work/il"
$env:PATH = "$storeKits/Win/System;$storeKits/Microsoft Visual Studio 11.0/Common7/IDE;$env:PATH"

function Build-WindowsBehaviorProbe($model, $sdk, $arch, $tag, $md, $extra) {
    $options = @($il, '--platform', 'windows', '--windows-model', $model, '--windows-sdk', $sdk,
        '--target', $arch, '--runtime-pack', $pack, '--winmd', $md, '--compact-console',
        '--windows-package', "WindAOT.Behavior.$tag")
    dotnet $tool @options -o "$work/$tag"
    py -3 -B "$work/$tag/windows/build.py" --diagnostics --jobs 3 @extra
    $PSNativeCommandUseErrorActionPreference = $false
    $log = & dotnet $tool @options --invariant-globalization false -o "$work/reject-$tag" 2>&1
    if ($LASTEXITCODE -eq 0 -or !($log -match 'Packaged Windows applications currently require --invariant-globalization true')) {
        throw "Unexpected globalization policy for $tag"
    }
}
$sdk10 = "${env:ProgramFiles(x86)}/Windows Kits/10"
$sdk8 = "$storeKits/Windows Kits"
$wp = "$phoneKits/Windows Phone Kits"
$pc = @('--kits', $storeKits, '--clang', $clangCl)
Build-WindowsBehaviorProbe uwp '10.0.26100.0' x64 behuwp `
    "$sdk10/UnionMetadata/10.0.26100.0/Windows.winmd" @()
Build-WindowsBehaviorProbe store '8.0' x86 beh80 `
    "$sdk8/8.0/References/CommonConfiguration/Neutral/Windows.winmd" $pc
Build-WindowsBehaviorProbe store '8.1' x64 beh81 `
    "$sdk8/8.1/References/CommonConfiguration/Neutral/Windows.winmd" $pc
Build-WindowsBehaviorProbe phone80 '8.0' arm32 behwp80 `
    "$wp/8.0/Windows MetaData/Windows.winmd" @('--kits', $phoneKits, '--arm-compiler', $armCompiler)
Build-WindowsBehaviorProbe phone81 '8.1' x86 behwp81 `
    "$wp/8.1/References/CommonConfiguration/Neutral/Windows.winmd" `
    @('--kits', $phoneKits, '--vc-tools', "$storeKits/Microsoft Visual Studio 12.0/VC", '--clang', $clangCl)
py -3 -B evaluation/WindowsApps/BclBehavior/check.py --il $il --out "$work/behavior.json" `
    --run-controls --store-kits $storeKits "$work/behuwp" "$work/beh80" "$work/beh81" `
    "$work/behwp80" "$work/behwp81"
```

[检查脚本](check.py)复核同一 IL 摘要、导出配置、包及 PE，统计导出器报告的反射警告。仅对本地可信构建启用 `--run-controls`。省略该参数时只做静态核对。
