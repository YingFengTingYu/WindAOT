# 从 .NET 11 导出 Android 工程

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。转换器在 Windows 或 Linux 主机上运行。它为每个 Android ABI 分别读取目标框架实现，生成 C++11，再由 Gradle 调用 NDK 编译。Android 设备上无需安装 .NET。

默认 Gradle 构建使用 Release，并剥离生成库的非必要符号。发布 APK 由开发者签名。
使用 `-PwindaotSymbols=separate` 在构建目录单独保存调试信息，或用
`-PwindaotSymbols=keep` 将其保留在原生库中。显式 `assembleDebug` 总会保留调试信息。
请按导出工程的 `BUILD.md` 找到对应输出和签名步骤。

## 选择入口

| 输入 | 选项 | 运行方式 |
| --- | --- | --- |
| 有 `Main` 的普通程序集 | `--android-project` | 在工作线程运行一次，Activity 显示控制台输出和退出状态 |
| 使用自有宿主的普通程序集 | `--platform android --abi <ABI> -o <目录>` | 生成单个 ABI 的原生工程，由应用选择 Java 或 C 入口 |
| 无 `Main` 的托管库 | `--android-library game` 配合 `--android-project` 或 `-o` | 生成 AAR 工程或单 ABI 的 `libgame.so` 工程，供外部宿主调用 |
| 需要持续绘制和输入的普通程序集 | 再加 `--android-window` | 同一个工作线程读取事件、提交 RGBA 画面、操作输入法和请求权限 |
| 已用 .NET Android SDK 构建的受支持 Activity | `--android-activity` 指定[捕获目录](../evaluation/AndroidActivity/README.md) | 使用原始 IL、资源和已核对的生命周期绑定 |
| 现有 `net11.0-android` 应用 | `--android-sdk` 指定[项目捕获目录](../evaluation/AndroidSdk/PROJECT.md)，再指定 `--android-project` | 按单个 RID 复用 SDK 的原始 IL、Java 包装类、类型映射、资源和清单 |

以上宿主互斥。窗口宿主无需引用 Mono.Android。`--android-activity` 仅支持[列出的类型和方法](../evaluation/AndroidActivity/README.md)。

`--android-sdk` 为主线实验功能。请使用项目副本，从 `evaluation/AndroidSdk` 执行[项目捕获脚本](../evaluation/AndroidSdk/PROJECT.md)。包含该功能的工具包将脚本放在 `tools/AndroidSdk`。该路径可用内置源码包或锁定的官方对照包，要求 CoreCLR 实现及 Android PAL 与捕获的目标 RID 和补丁版本完全一致，通过原始 Mono.Android 和 Java.Interop IL 调用 SDK 的 JNI 接口。原生代码由 WindAOT 和 NDK 生成。每个工程构建单个 ABI。默认输出已对齐的未签名 Release APK，`assembleDebug` 使用临时签名。已验证的行为见[回调与对象身份探针](../evaluation/AndroidSdkPeer/README.md)，完整的 SDK 兼容性仍在验证中。

### 控制台 APK 的联网权限

普通控制台工程默认不请求网络。需要 Socket、DNS 或 HTTP 时，给 `--android-project` 添加一次 `--android-permission android.permission.INTERNET`。MSBuild 可添加 `<WindAOTAndroidPermission Include="android.permission.INTERNET" />`。授权由 APK 清单负责，仍须遵守设备网络和传输策略。控制台只接受这一个权限。窗口可声明更多权限。外部宿主和 SDK 项目使用自己的清单。

[配置回归](../evaluation/AndroidBcl/Network/permissions.py)核对默认、显式联网、r16b、窗口和 MSBuild 导出结果，并检查 11 种非法组合。运行 `py -3 -B evaluation/AndroidBcl/Network/permissions.py --tool $tool --runtime-pack $pack`，其中 `$tool` 为本地构建的工具，`$pack` 含锁定的 Android x64 实现。脚本只检查生成内容和拒绝行为。

## 接入已有的 Android 宿主

例如，运行 `windaot App.dll --platform android --abi arm64-v8a --min-os 24 -o native/arm64-v8a`，按输出的 `BUILD.md` 编译。将 `libwindaot_app.so` 和同一 ABI 的 `pal/libSystem.Globalization.Native.so`（若有）一起打包。应用负责把运行所需的文件放入工作目录，并管理自己的生命周期、线程和渲染。无需引用默认的 Activity。

普通 `Main` 工程通过 `AndroidHost.h` 提供两个入口。每个进程选择其一，在工作线程启动一次，保持库加载到进程退出。

- 自有 Activity 可在应用的 JNI 初始化代码中用 `RegisterNatives` 将 `windaot_android_run` 注册为任意类的静态原生方法，例如 `static native int launch(String directory, String[] args)`。方法签名为 `(Ljava/lang/String;[Ljava/lang/String;)I`。同一个类需定义 `static void onOutput(String text)`。启用 R8 时保留 JNI 使用的名称。回调可能来自后台线程，应用负责切回 UI 线程。首个参数为绝对目录，第二个参数不含程序名。调用期间进程工作目录会变化，其他线程应使用绝对路径。可参考[注册代码](../evaluation/AndroidJni/Console/console.cpp)和[独立 Java 类](../evaluation/AndroidJni/Console/Embedded.java)。
- NativeActivity 或其他原生宿主可直接调用 `windaot_main(argc, argv)`。使用 UTF-8，提供程序名 `argv[0]`，令 `argv[argc] == nullptr`。宿主自行管理当前目录与标准输出，可参考[原生启动器](../evaluation/AndroidLauncher/README.md)。

## 导出共享库

使用当前主线源码构建的工具和匹配目标的 .NET 11 实现包。
以下示例为一个没有 `Main` 的托管类库生成 Gradle 工程。库名只填 `game`。

```sh
windaot Game.dll --android-library game --abi x86_64 --min-os 24 --check
windaot Game.dll --android-library game --android-project sdk --abi x86_64,arm64-v8a --min-os 24
gradle -p sdk --max-workers=1 :library:assembleRelease
```

应用可引入 `sdk/library/build/outputs/aar/library-release.aar`，自行选择 Java、NativeActivity 或其他宿主。只需原生工程时用 `--android-library game --abi x86_64 --min-os 24 -o native/x86_64`。应用负责权限、资源、JNI 注册及生命周期。不要将同一进程中的多份运行时混用，也不要卸载已初始化的库。

托管入口返回后，终结器、工作线程和 GC 回调可能继续执行。最低 API 为 23 或以上时，
生成的 CMake 工程对含运行时的共享库使用 `-Wl,-z,nodelete`，并在链接后核对
`DF_1_NODELETE`。更早的系统上，宿主必须自行保留库引用直到进程退出。

- 用 `[UnmanagedCallersOnly(EntryPoint = "game_event")]` 公开静态非泛型方法。导出名使用 C 标识符。参数及返回值限可直接按原生布局传递的数值、指针、枚举和结构体。宿主与托管端应约定相同的宽度、布局和调用约定。
- 在应用主线程加载库，可先调用 `int32_t windaot_runtime_init(void)`。返回 `0` 表示初始化完成，`-1` 表示启动失败且不会重试，`-2` 表示同一线程在启动期间重入。重复调用会返回已经记录的结果。首次直接进入导出函数也会初始化运行时，未处理的异常或初始化失败会终止进程。导出函数应在托管侧捕获并转换错误。
- `generated/windaot.exports` 列出 C ABI 符号。每个应用进程独立初始化。参考[最小宿主和验证步骤](../evaluation/AndroidLibraryHost/README.md)验证模块初始化、GC 与回调顺序。

## 选用目标和工具链

普通 AnyCPU 应用可以一次导出四个 ABI。工具对每个目标重新选择 CoreLib，要求相同的应用输入、包来源和清单。当前[内置包](../tools/Bcl/README.md)的四 ABI 工程需要显式选择 `--invariant-globalization true`，因为 x86 暂无随附的匹配全球化 PAL。

| ABI | RID | 内置 CoreCLR 实现及可选原包 |
| --- | --- | --- |
| armeabi-v7a | android-arm | 目标源码构建，也有微软原包 |
| arm64-v8a | android-arm64 | 目标源码构建，也有微软原包 |
| x86 | android-x86 | 目标源码构建，默认无需 Mono |
| x86_64 | android-x64 | 目标源码构建，也有微软原包 |

多 ABI 使用工具旁的 `packs/`、`--runtime-pack` 指定的锁定集合，或 `--external-runtime-pack` 指定的外部集合。原始微软目录仅适合单个对应目标。转换器不会自动选其他补丁、Mono 或宿主框架。旧 Mono 集合仅保留显式兼容入口。`windaot.json` 在 `targets` 中记录每个 ABI 的来源、版本和摘要。

导出后按工程的 `BUILD.md` 安装对应 SDK、NDK、Gradle 和 JDK。默认使用 Gradle 9.3.1、Android Gradle 插件 9.1.1、SDK 36、NDK 27.3.13750724。三个版本参数各有不同用途。

| 选项 | 用途 |
| --- | --- |
| `--min-os` | 同时指定 minSdk 和 NDK 原生 API 级别，默认 24。低于目标包原生依赖的最低 API 时导出失败。 |
| `--target-sdk` | 指定应用采用的 Android 行为规则，必须在最低和编译 API 之间。 |
| `--compile-sdk` | 指定 Java 编译和资源处理用的 Android SDK。窗口模式至少 30，运行时最低 API 24。 |

## 可选的 riscv64 实验目标

此目标仅在主线显式选择。[Android RISC-V 项目](https://github.com/google/android-riscv64)
仍将 NDK 支持列为暂定方案。新工程在统一包中选择 `windaot-experimental-android-riscv64`，使用 Invariant 全球化和普通 `net11.0` 程序集。当前没有对应的微软 Android SDK 捕获 RID。NDK r16b 不支持此目标。下例的 `$packs` 为包含此目标的锁定目录。

```powershell
& $tool $app --android-project $out --abi riscv64 --min-os 35 `
    --runtime-pack $packs --invariant-globalization true
gradle -p $out --max-workers=1 :app:assembleRelease
```

单独选择 `riscv64` 时默认最低 API 为 35。与常规 ABI 合包时，需显式指定共同的
`--min-os 35`，这也会提高其他 ABI 的最低系统版本。需要兼容旧设备时请单独导出。
已验证的 NDK r27d 按 API 35、LP64D、RVV 1.0、Zba、Zbb 和 Zbs 编译。构建时会
核对工具链、CRT、指令集和最终 ELF 的 API 注记。仅提高清单版本无法满足这些要求。

[复验步骤和结果](../evaluation/AndroidRiscv64/README.md)涵盖 APK、AAR、Bionic 和
ART 用户态运行。混合 APK 在 Android 16 上实际运行的是 x86_64。RISC-V 整机的
安装、Activity 生命周期和 API 35 运行尚未验证。

## Android Legacy 实验路径

使用当前主线源码构建的工具。选择 NDK
r16b 时请显式指定 `--ndk-version 16.1.4479499`。控制台与外部共享库沿用上文的
入口和 JNI 契约。这条路径要求 Invariant 全球化，暂不接受 SDK 项目捕获、
Activity 捕获或可选窗口宿主。

| ABI | 最低可选原生 API | .NET 11 托管实现 |
| --- | ---: | --- |
| armeabi-v7a、x86 | 16 | 对应的 CoreCLR 源码构建 |
| arm64-v8a、x86_64 | 21 | 对应的 CoreCLR 源码构建 |
| armeabi、mips | 16 | 实验性 ARMv5 和 MIPS32，分别构建 CoreLib |
| mips64 | 21 | 实验性 MIPS64r6 N64、NaN2008 |

`$packs` 指向[统一的锁定包](../tools/Bcl/README.md)，同时包含常规和历史 ABI。旧系统使用针对所选 API 编译的 WindAOT PAL。即使包内还有现代 Android 的原生库，也不会把它们带入 r16b 工程。使用 MSBuild 时设置 `WindAOTNdkVersion`、`WindAOTAbi`、`WindAOTMinOS`、`WindAOTRuntimePack` 和 `InvariantGlobalization`。

```powershell
& $tool $app --android-project $out --ndk-version 16.1.4479499 `
    --abi 'armeabi-v7a,arm64-v8a,x86,x86_64,armeabi,mips,mips64' `
    --min-os 21 --invariant-globalization true --runtime-pack $packs
gradle --offline -p $out assembleRelease
```

Gradle 根工程直接调用 CMake、NDK 和 Android SDK 工具。历史 ABI 不经过现代
AGP 的 ABI 选择器。在导出的 `BUILD.md` 中查看 JDK、Build Tools 和签名设置。
同一 APK 的 ABI 共用一个最低 API。要部署到 Android 4.x，请单独导出 32 位工程。
仅接受 r16b 实际提供的 API 16–19、21–24 和 26–27，64 位从 21 开始。
构建阶段会检查 Clang 目标、Bionic 头文件、指针位宽、CPU 指令基线、ELF
及其 Android API 注记。可用[导入检查工具](../evaluation/AndroidHistorical/Imports/README.md)
单独核对系统库符号。运行时动态加载的库仍需在目标环境中验证。

[完整 APK 验收](../evaluation/AndroidHistorical/Gradle/APK.md)记录了同一份七 ABI 包的
安装、托管程序输出、后台恢复与退出。另有[按 ABI 加载 APK 内原生库](../evaluation/AndroidHistorical/Gradle/DYNAMIC.md)
的 Bionic 用户态检查。[历史平台实验记录](../evaluation/AndroidHistorical/README.md)
说明各架构的底层约束。用户态检查不能证明 Android 应用可安装或在真机上正常运行。

## 导出和运行窗口样例

下面的 PowerShell 命令在源码根目录执行。将 `$tool` 指向包含此功能的转换器。首次只测一台设备时可在导出行末加 `--abi x86_64`，也可以按实际设备选择其他 ABI。

~~~powershell
$dir = Join-Path $env:TEMP ("window-" + [Guid]::NewGuid().ToString("N"))
dotnet build evaluation/AndroidWindow/AndroidWindow.csproj -c Release --artifacts-path "$dir/managed"
if ($LASTEXITCODE) { throw "Build failed" }
$app = "$dir/managed/bin/AndroidWindow/release/AndroidWindow.dll"
& $tool $app --android-window --abi x86_64 --check --android-permission android.permission.INTERNET
if ($LASTEXITCODE) { throw "Check failed" }
& $tool $app --android-project "$dir/project" --android-window --application-id org.example.window --android-permission android.permission.INTERNET
if ($LASTEXITCODE) { throw "Export failed" }
gradle -p "$dir/project" --max-workers=1 :app:assembleDebug
~~~

在 Android Studio 中打开 `$dir/project`，或在隔离测试设备上运行生成的调试 APK。按[窗口样例](../evaluation/AndroidWindow/README.md)完成点击、文本编辑、切到后台、恢复和重建。最后看控制台中的结果与退出码。`--check` 只验证一次转换，实际打包需执行 Gradle，并可用 [APK 检查器](../evaluation/AndroidProject/README.md)核对 DEX、清单、资源和各 ABI 的 ELF。

## 通过 MSBuild 导出

在可执行项目中导入工具包的 `WindAOT.targets`。下面的例子使用 `WindAOTToolDir` 指定工具包路径，`WindAOTAndroidProject` 指定一个新的工程目录。普通 Build 只生成程序集。在 `WindAOT` 目标上启用窗口模式，并为每项权限添加一个条目。

~~~xml
<PropertyGroup>
  <WindAOTAndroidWindow>true</WindAOTAndroidWindow>
  <WindAOTMinOS>24</WindAOTMinOS>
  <WindAOTAbi>arm64-v8a,x86_64</WindAOTAbi>
</PropertyGroup>
<ItemGroup>
  <WindAOTAndroidPermission Include="android.permission.INTERNET" />
</ItemGroup>
<Import Project="$(WindAOTToolDir)/WindAOT.targets" />
~~~

~~~powershell
dotnet msbuild MyApp.csproj -restore -t:WindAOT -p:Configuration=Release "-p:WindAOTToolDir=$toolDir" "-p:WindAOTAndroidProject=$output"
~~~

可用 `WindAOTCompileSdk`、`WindAOTTargetSdk`、`WindAOTNdkVersion` 和 `WindAOTApplicationId` 覆盖工程默认值。未设 `WindAOTAndroidWindow` 时沿用普通的控制台入口。窗口权限项仅在窗口模式下有效。

## 编写窗口应用

在程序中引用 [WindAOT.Android](../src/WindAOT.Android/README.md)。这是一小组托管封装，随应用转译。每个生命周期事件都带有进程内的 Activity 编号。收到 `SurfaceAvailable` 时记录该窗口的代次和尺寸，用于提交画面。进入后台时暂停绘制，表面丢失后等待下一次可用事件。旋转时系统可能销毁旧 Activity，原有 Main 仍在运行，不能将旧编号的输入或请求结果交给新窗口。

- `Poll` 等待或非阻塞读取单个事件。文本、选区和组合区间按 UTF-16 码元计数。文本空间不足时可按报告的长度重读同一个事件。队列最多保留 256 项，连续的同指触摸移动可以合并，丢失事件时报告 `Overflow`。
- `Present` 同步复制一帧与当前表面宽高完全匹配的 RGBA8888 像素。调用返回后可以复用输入数组。尺寸、行跨度和容量都按目标位宽检查。
- `Send` 将输入法、权限或结束窗口的请求投递到 UI 线程。投递成功只表示已入队。按请求号和窗口编号匹配结果，窗口销毁时终止等待。申请权限前应先查询，并由用户操作触发真正需要的申请。

每个 Android 平台权限都要用 `--android-permission android.permission.NAME` 显式声明一次。导出器将同一份列表写入清单和宿主，未列出的请求不会触发系统对话框。普通参数用 `--android-argument` 逐个传给 Main。使用 `--content` 打包的数据会在进程启动时按原相对路径复制到应用私有目录，存档请使用单独的文件名。

接口层另有[签名与选项检查](../evaluation/AndroidWindowAbi/README.md)、[JNI 线程与异常回归](../evaluation/AndroidWindowBridge/README.md)以及[引用生命周期探针](../evaluation/AndroidJni/Android/README.md)。桌面探针用于复现竞态。软键盘、系统窗口和实际权限行为仍需在 Android 上验证。
