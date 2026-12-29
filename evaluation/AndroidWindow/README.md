# Android 窗口回归

[示例](Program.cs) 使用 [WindAOT.Android](../../src/WindAOT.Android/README.md) 的三个窗口入口。它在普通 `net11.0` 程序中测试绘制、触摸、文本输入、权限和 Activity 重建，使用原始的同一组应用 DLL 导出各个 ABI。

## 构建

在仓库根目录执行以下 PowerShell 命令。使用已支持窗口宿主的 WindAOT，准备 Android SDK、NDK 和所选 ABI 的 .NET 11 Android 实现包。

~~~powershell
$qa = Join-Path $env:TEMP ("window-" + [guid]::NewGuid().ToString("N"))
dotnet build evaluation/AndroidWindow/AndroidWindow.csproj -c Release --artifacts-path "$qa/managed" -p:UseAppHost=false
if ($LASTEXITCODE) { throw "Managed build failed" }
$bin = "$qa/managed/bin/AndroidWindow/release"
windaot "$bin/AndroidWindow.dll" --android-project "$qa/project" --android-window --platform android --min-os 24 --application-id org.windaot.windowprobe --android-permission android.permission.INTERNET
if ($LASTEXITCODE) { throw "Window export failed" }
~~~

保留入口旁的 `WindAOT.Android.dll` 和 `AndroidWindow.runtimeconfig.json`。只测一台模拟器时可以在导出命令末尾追加 `--abi x86_64`，其他设备按实际 ABI 选择。用 Android Studio 打开生成的工程，按工程中的构建说明运行。

## 操作和判定

从新进程启动。自动检查轮询超时、短缓冲重读、失效画面代号、错误画面宽度，以及两次 INTERNET 权限结果。程序只查询未声明的 CAMERA，不请求或使用相机。不要添加 CAMERA 声明。程序不会发起网络请求。

| 屏幕颜色 | 操作 |
|---|---|
| 蓝色 `#1264C4` | 点按画面中央一次。 |
| 橙色 `#E3761C` | 输入框已带 `Wind🌱`。等待画面和输入法稳定，直接追加小写 `qa17`，不要先点输入框。确认内容为 `Wind🌱qa17`，再按输入法的完成键或硬件回车。 |
| 紫色 `#8533B8` | 按 Home。等 Activity 停止，再从最近任务返回同一进程。 |
| 青色 `#008C9B` | 将模拟器旋转 90 度，让 Activity 销毁并恢复。需要实际发生配置更改和 Activity 重建。 |
| 绿色 `#198754` | 再点按中央，等待控制台显示 `PASS AndroidWindow` 和退出码 0。 |

硬件键盘下可能没有软键盘面板。也可以在输入框获得焦点后使用 `adb shell input text qa17` 和 `adb shell input keyevent KEYCODE_ENTER`。示例检查初始文本的光标位于第六个 UTF-16 码元后，同时接受回车和编辑动作连续到达。不要强制停止应用来模拟重建，进程被回收会从头开始。

显示键盘时，示例仍会向隐藏的控制台写日志。如果必须再点一次输入框才能输入，焦点回归就算失败。此时在测试设备上记录 `adb shell dumpsys input_method` 与界面层级。提供 `mServedView` 的系统应显示 `WindowActivity$Editor`，若指向 `id/console`，说明控制台更新抢走了输入焦点。

主程序保留十分钟操作时间。失败时查看控制台的 `FAIL AndroidWindow`、错误信息和最后的步骤、事件、令牌及画面代号，保存设备 API、ABI、屏幕与日志。直接在桌面运行该 DLL 会返回 70，只检查平台保护分支。
