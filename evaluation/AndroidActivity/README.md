# 从 .NET Android SDK 捕获 Activity

在已有的 .NET 11 Android 项目上先完成 SDK 构建，再用 Python 3.10 或更新版本运行
`capture.py`。脚本只使用 Python 标准库。它读取指定架构的构建产物，复制到新的或
空的目录，生成相对路径的 SHA256SUMS。它不会执行项目、修改项目文件或访问设备。

在仓库根目录用 PowerShell 运行以下命令。将第一行替换成实际项目路径。
如果相同配置的 SDK 构建已经完成，可以从捕获这一步开始。

~~~powershell
$project = 'path/to/MyApp.csproj'
$inputDir = Join-Path $env:TEMP ('activity-' + [Guid]::NewGuid().ToString('N'))
dotnet build $project -c Debug -f net11.0-android -r android-x64 -p:RuntimeIdentifiers=android-x64 -p:EmbedAssembliesIntoApk=true
if ($LASTEXITCODE) { throw 'Android SDK build failed' }
python evaluation/AndroidActivity/capture.py $project $inputDir --abi x86_64 --configuration Debug --tfm net11.0-android
if ($LASTEXITCODE) { throw 'Activity capture failed' }
windaot --android-activity $inputDir --abi x86_64 --check
~~~

`--configuration` 默认为 Debug，`--tfm` 默认为 net11.0-android。第一个参数也可以是
项目目录。脚本按以下对应关系选择 `obj/<配置>/<TFM>/<RID>` 下的单个 SDK 构建。
输出目录应在项目的 obj、bin 目录之外。确保构建已经结束，捕获期间不要同时重建该项目。

| --abi | SDK 构建的 RID |
|---|---|
| x86_64 | android-x64 |
| arm64-v8a | android-arm64 |
| armeabi-v7a | android-arm |
| x86 | android-x86 |

上表是构建目录与 ABI 的对应关系。SDK 自身能否为该 RID 打包取决于已安装的工作负载和运行包。
例如 .NET 11.0.1 的 Android CoreCLR 没有 x86 包。WindAOT 可以为平台中立的应用 IL 选择
Android x86 的 Mono 实现程序集，仍需单独检验 APK。请勿把 x64 专用程序集当成中立输入。

表中列的是路径映射。能否构建取决于 SDK 中实际提供的包。实测 .NET SDK 11.0.101 和
Android 工作负载 37.2.31 缺少 android-x86 的 CoreCLR 包，启用 Mono 也被该 SDK 拒绝。
请勿将其他架构的专用 DLL 复制到 x86 目录。如果 SDK 构建显式使用了
`-p:PlatformTarget=AnyCPU`，仍按当时的 RID 捕获，让 WindAOT 检查真实 PE 标志。

## 校验范围

当前入口支持一个直接继承 `Android.App.Activity` 的启动 Activity。使用 SDK 默认的
单 RID 中间输出结构，并保留 `android/assets/<ABI>` 下的实现程序集、JLO 和 typemap。
脚本根据 ACW 映射找到应用程序集，连同资源设计器、Android 绑定及直接依赖一起复制，
还会保留合并后的清单、R.txt 和 res。系统 BCL、签名文件、APK 和原 SDK 的 Java 宿主
均不在捕获范围内。不要从 bin 或其他构建轮次补齐缺失文件。

如果裁剪或自定义构建流程没有留下这些输入，请使用上述 Debug 配置在独立目录重新构建。
捕获后仍需运行 `--check`，由 WindAOT 核对托管类型、MVID、回调签名、资源和实际 ABI。
检查成功后可将 `--check` 换为 `--android-project <新目录>` 生成 Android 工程。
启动、旋转和后台恢复等行为还需要在模拟器或设备上验证。

## 导出和验证

~~~powershell
$out = Join-Path $env:TEMP ('studio-' + [Guid]::NewGuid().ToString('N'))
windaot --android-activity $inputDir --android-project $out --abi x86_64 --application-id org.example.activitytest
if ($LASTEXITCODE) { throw 'Activity export failed' }
gradle -p $out --max-workers=1 :app:assembleDebug
~~~

默认沿用输入清单的应用 ID、最低 API、目标 API 和版本信息。上例显式更改应用 ID，便于与 SDK
产物并排安装。默认编译 SDK 等于输入的目标 API。可用 `--compile-sdk` 指定更高版本。
最低 API 和目标 API 都不能低于原应用声明。架构专用 IL 只导出其对应 ABI。平台中立的 IL
可省略 `--abi` 导出四个现代 ABI，要求每个目标均有匹配的 .NET 11 实现包。

导出器逐项核对清单、ACW、双向 typemap、JLO、原始模块标识符、程序集引用、
SDK 的 RegisterAttribute 和布局资源。导出的 windaot.json 记录原始输入的 SHA256、
Java 和托管类型及 SDK 布局编号。APK 的资源链接器可以重新分配编号，宿主通过
生成的 R.layout 字段按名称查找新编号。托管分支和对 SetContentView 的多次调用仍按原始 IL 执行。

### 当前支持的入口

- 一个直接继承 Android.App.Activity 的公开启动类，公开无参构造函数及
  `OnCreate(Bundle)`。每条返回路径都要将原 Bundle 传给基类，再设置可验证的布局。
  支持简单的整数运算、分支、同模块静态辅助函数，以及当前实例上的 Int32、UInt32 和
  Boolean 字段。实例字段不能用于保存 Java 引用。
- 允许按需重写 OnStart、OnResume、OnPause、OnStop、OnRestart 和 OnDestroy。
  每个重写都必须与 SDK 的 JNI 注册和 Java 包装类匹配，且每条返回路径必须调用一次
  对应基类方法。没有重写的事件按 Android 默认行为处理。
  [生命周期样例](LifecycleProbe/README.md)通过实例字段观察冷启动、后台恢复和带状态重建。
- Java 先创建 Activity。托管构造函数绑定当前实例，基类 onCreate 经 JNI 非虚调用。
  宿主为活跃实例保留 JNI 全局引用和托管强句柄，在 onDestroy 或创建失败时释放。
  Bundle 只在回调内借用。未处理的 Java 异常返回原调用者。
- 仅将经检查的 SDK 原生接口投影到本次编译的临时目录。构造函数、OnCreate 和应用辅助函数
  都来自输入 DLL。此入口不包含通用 Java.Interop 运行库，也不支持跨堆对象图。
  上述范围之外的重写、将对象存入静态字段、自定义 Application、任意 Java 回调及 XML
  onClick 都会被拒绝。请使用 SDK 资源，控制台参数和 `--content` 在此入口不可用。

通过[导入回归](TESTING.md)检查托管分析和拒绝路径。再用[APK 检查工具](../AndroidProject/README.md)
核对真实 JNI 导出、DEX、资源和 ABI。启动后对照 SDK 版本，改变屏幕配置触发重建，
切到后台再返回。区分系统重新实例化、恢复同一个任务和全新进程。
