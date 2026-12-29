# Android Activity 生命周期回归

这是一个 .NET 11 Android SDK 项目。启动 Activity 用一个实例字段记录生命周期阶段。
`OnCreate` 先调用基类并设置 `starting` 布局，`OnResume` 根据前序回调选择最终布局。
应用只显示居中文本，正常使用无需交互。

## 构建和捕获

需要已安装的 .NET 11 Android 工作负载、Android SDK 37 和对应的 Java SDK。
在仓库根目录执行以下 PowerShell 命令。SDK 使用 x86_64 运行包，项目的托管入口为 AnyCPU。

~~~powershell
$project = 'evaluation/AndroidActivity/LifecycleProbe/LifecycleProbe.csproj'
$capture = Join-Path $env:TEMP ('lifecycle-' + [guid]::NewGuid().ToString('N'))
dotnet build $project -c Debug -f net11.0-android -r android-x64 -p:RuntimeIdentifiers=android-x64 -p:PlatformTarget=AnyCPU -p:EmbedAssembliesIntoApk=true
if ($LASTEXITCODE) { throw 'Android SDK build failed' }
python evaluation/AndroidActivity/capture.py $project $capture --abi x86_64
if ($LASTEXITCODE) { throw 'Activity capture failed' }
windaot --android-activity $capture --abi x86_64 --check
~~~

如需在同一设备对照两个 APK，请为 WindAOT 导出指定不同的 `--application-id`。
SDK 原版使用 `org.windaot.lifecycleprobe`。两边都应从同一次 SDK 构建取输入。

## 设备验收

| 操作 | 预期居中文本 | 必要条件 |
| --- | --- | --- |
| 新建任务并冷启动 | `created` | 构造后 `OnCreate` 收到空 Bundle，随后启动并恢复 |
| 按 Home 等待完全进入后台，再从最近任务返回 | `restarted` | 实例仍存活，依次收到暂停、停止、重新启动、启动和恢复回调 |
| 旋转并触发 Activity 重建 | `restored` | 新实例的 `OnCreate` 收到非空 Bundle |

短暂遮挡后仅触发 `OnPause` 和 `OnResume` 时保留原文本。
后台进程若已被系统回收，返回时可能是重建路径，需单独验证保留实例的情况。
未完成恢复时可能暂时看到 `starting`。回调顺序或接收实例错误时，下一次恢复会显示 `error`。
此例只区分 Bundle 是否存在，不读取其中的值。
