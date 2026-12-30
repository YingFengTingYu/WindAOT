# Android 导出模板验收

这个小例独立检查 Gradle 工程、Java 宿主和 APK 打包。它为选中的每个 ABI 放入一个 C++11
JNI 入口，不依赖完整运行库。真实 IL 转译、设备启动和旋转屏幕需要单独验收。

在仓库根目录用 PowerShell 运行以下命令。需要 Python 3.10 或更高版本、
Gradle 9.3.1、JDK 17 或 21、Android SDK 36、Build Tools 36.0.0、
NDK 27.3.13750724 和 CMake 3.22.1 或更新版本。请将 ANDROID_HOME 指向已安装的 SDK。

~~~powershell
$out = Join-Path $env:TEMP ('android-' + [Guid]::NewGuid().ToString('N'))
$tools = Join-Path $env:ANDROID_HOME 'build-tools/36.0.0'
$readelf = Join-Path $env:ANDROID_HOME 'ndk/27.3.13750724/toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-readelf.exe'
$test = 'evaluation/AndroidProject/verify.py'
$env:CMAKE_BUILD_PARALLEL_LEVEL = '1'
python $test stage $out
gradle -p $out --max-workers=1 :app:assembleRelease
python $test check $out "$out/app/build/outputs/apk/release/app-release-unsigned.apk" --tools $tools --readelf $readelf
~~~

默认用 minSdk 24 生成四架构 APK。为 stage 和 check 传入相同的 --abis arm64-v8a
可验证单架构筛选。使用 --min-sdk 21 可检查压缩原生库的兼容路径。
每种配置需要独立的新输出目录，避免沿用前一轮的编译数据库。

检查包括清单、启动 Activity、DEX、资产字节、实际 Clang 目标、ELF 架构、JNI 导出、
64 位加载段对齐和 APK 的 16 KiB 对齐。若以后用调试构建在设备上启动这个小例，
应看到 Android fixture OK 和退出码 0。返回前台或旋转屏幕不会再次运行原生入口。

负例用 --abis x86_64 --min-sdk 25 生成。NDK r27d 会把 API 25 映射为 24，
因此构建必须失败并报告 minSdk 25 resolved to native API 24。

## 验证转译后的应用

Release 构建可能缩短 APK 内的资源路径。校验器通过 `aapt2 dump resources`
查找 `raw/windaot_arguments` 以及 Activity 的布局，再核对包内文件。
仅在 ZIP 里发现同名文件无法证明 Android 能用资源 ID 读取它。

使用 [AndroidRuntime](../AndroidRuntime/README.md) 可对照现代四 ABI 与
[旧版 NDK 的完整 APK 验收](../AndroidHistorical/Gradle/APK.md)。
对现代工程使用 `--ndk-version 27.3.13750724 --min-os 24`，选择
`--abi armeabi-v7a,arm64-v8a,x86,x86_64`，保留相同的两个参数。
现代 APK 位于 `app/build/outputs/apk/release/`。清单标记
`extractNativeLibs=false` 时，检查已安装 APK 内对齐的非压缩 ELF、
系统选择的 ABI 和实际托管输出。安装目录可以没有独立解压的库。

也可以跳过 stage，直接检查 WindAOT 导出的工程。使用已安装的四套 Android
目标运行包和一个新的输出目录，构建完成后运行检查。此例沿用上面的环境变量。

~~~powershell
windaot $app --android-project $out --application-id org.example.portability --invariant-globalization true
gradle -p $out --max-workers=1 :app:assembleRelease
python $test check $out "$out/app/build/outputs/apk/release/app-release-unsigned.apk" --exported --tools $tools --readelf $readelf
~~~

将 $app 指向可执行的托管 DLL。自定义 ABI 或最低系统版本时，为检查工具提供对应的
--abis 和 --min-sdk。检查会比对各 ABI 入口程序集的哈希、目标运行包、每个打包后的 ELF
的原生 API 级别和所有资源文件。还应在设备或模拟器中启动调试包并核对实际输出。

## 验证窗口宿主

按 [窗口样例](../AndroidWindow/README.md) 构建并用 --android-window 导出工程。
下面沿用该样例的 $qa 以及本文的 $test、$tools 和 $readelf。默认检查四个 ABI 和 API 24。

~~~powershell
$out = Join-Path $qa 'project'
python $test check-export $out
gradle -p $out --max-workers=1 :app:assembleDebug
python $test check $out "$out/app/build/outputs/apk/debug/app-debug.apk" --exported --tools $tools --readelf $readelf
~~~

check-export 适用于普通、SDK Activity 和窗口三种导出。它在构建前核对 windaot.json、
Gradle、CMake 和各 ABI 的目标配置。窗口模式还会检查 ABI 版本、启动类、
adjustResize 和声明的权限，允许权限列表为空。自定义 ABI 或最低版本时，
两次检查都应传入与导出相同的 --abis 和 --min-sdk。

APK 检查会核对打包后的权限、WindowActivity 的基类、JNI 方法签名和挂接顺序。
每个 ABI 都应编译 AndroidWindow.cpp、链接 libandroid.so、保留 MainActivity 的
程序入口并导出 attachWindow、publish 和 surface。窗口事件、输入和屏幕绘制仍需
按[窗口样例的步骤](../AndroidWindow/README.md)在设备或模拟器上验证。

## 验证 SDK Activity

将 $capture 指向已编译的 .NET Android SDK Activity 捕获目录，$out 指向新的输出目录。
以下示例使用目标 API 37、最低 API 24 和 x86_64。按实际输入选择 Android SDK、ABI 和最低版本。

~~~powershell
$tools = Join-Path $env:ANDROID_HOME 'build-tools/37.0.0'
windaot --android-activity $capture --android-project $out --abi x86_64 --invariant-globalization true
gradle -p $out --max-workers=1 :app:assembleDebug
python $test check $out "$out/app/build/outputs/apk/debug/app-debug.apk" --exported --abis x86_64 --min-sdk 24 --tools $tools --readelf $readelf
~~~

检查器从 windaot.json 识别 Activity，核对各 ABI 的入口程序集 MVID、启动类、权限、
DEX 生命周期调用和 JNI 导出。报告中的 layouts 是 SDK 原始 ID 到布局名的映射，
linkedLayouts 是布局名到打包后 ID 的映射。两组 ID 可以不同。检查器核对当前模板经
D8 生成的分支、R.layout 字段和 APK 资源表。界面显示、屏幕旋转和恢复仍需上机验收。

旧版工程没有 `activity.lifecycle`，桥接类只导出 `start`、`create` 和 `destroy`。
新版工程即使该字段为空对象，也必须提供 `lifecycle(Activity, int)` 及其 JNI 导出。
清单只列出托管类型重写的回调。检查器逐项比对 DEX 中的接收实例和事件编号。
`onStart`、`onResume`、`onPause`、`onStop`、`onRestart`、`onDestroy` 依次对应 1 到 6。

Java 宿主始终实现 `onDestroy`。存在托管重写时它转发事件 6，否则调用基类。
检查器核对正常返回和异常重抛两条路径，确保各自恰好调用一次 `ActivityBridge.destroy`。
可用 [生命周期样例](../AndroidActivity/LifecycleProbe/README.md) 进一步验证设备上的状态变化。
