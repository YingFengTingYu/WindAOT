# 构建 Android Legacy 工程

本工程使用 Gradle 内置的 base 插件和 Android SDK 命令行工具。现代 Android Gradle
插件不再接受全部历史 ABI。可以用 Android Studio 打开根工程并执行 Gradle 任务。
这里没有 AGP 的运行配置或设备部署任务。

本次导出的模块为 `@LEGACY_MODULE@`，ABI 为 `@ABIS@`。原生目标与 minSdk 均为
@MIN_SDK@，编译使用 Android SDK Platform @COMPILE_SDK@。APK 的 targetSdk
单独设为 @TARGET_SDK@。AAR 只声明最低 API，最终应用决定 targetSdk。

## 环境

使用 JDK 21、Gradle 9.3.1、Android SDK Build Tools 37.0.0、NDK r16b
(@NDK_VERSION@)、CMake 和 Ninja。设置 ANDROID_HOME 和 ANDROID_NDK_HOME，
并将 CMake 和 Ninja 加入 PATH。也可以在根目录写入本地 `local.properties`。

~~~properties
sdk.dir=C:/Android/Sdk
ndk.dir=C:/Android/android-ndk-r16b
cmake.dir=C:/Android/Sdk/cmake/3.22.1
~~~

在根目录用已安装的 Gradle 运行以下命令。各 ABI 按顺序调用独立的 CMake 工程，
每次默认使用一个编译任务。可通过环境变量 CMAKE_BUILD_PARALLEL_LEVEL 调整。

~~~text
gradle --offline --max-workers=1 assembleRelease
gradle --offline --max-workers=1 assembleDebug
~~~

## 产物

| 模块 | Release（默认） | Debug |
| --- | --- | --- |
| app | `build/outputs/apk/release/app-release-unsigned.apk` | `build/outputs/apk/debug/app-debug.apk` |
| library | `build/outputs/aar/library-release.aar` | `build/outputs/aar/library-debug.aar` |

应用模块会编译共享宿主、资源和 DEX，校验各 ABI 的本机库并对齐 APK。
Debug 每次生成新的一次性调试签名，验签后不保留私钥，不能覆盖安装另一次调试构建。
Release APK 需要自行签名，示例如下。

~~~text
apksigner sign --ks my-key.jks --out app-release.apk build/outputs/apk/release/app-release-unsigned.apk
apksigner verify --verbose app-release.apk
~~~

库模块打包原生库到 `jni/<abi>/` 并保留清单和 assets。宿主应使用能够处理所选 ABI 的
打包工具，自行加载库和调用导出入口。现代 AGP 可能拒绝或过滤历史 ABI。

Release 默认使用 `-PwindaotSymbols=strip`。使用 `-PwindaotSymbols=keep` 在库内保留
调试信息，或用 `-PwindaotSymbols=separate` 单独生成
`build/native/release/<abi>/symbols/*.so.dbg`。分离的符号不会进入 APK 或 AAR。
Debug 构建保留调试信息。上述选项不修改已编译的外部库。

所有 ABI 共用同一最低版本。包含 64 位 ABI 时必须至少为 API 21。
要覆盖更早的系统，请单独导出 32 位工程，并选择 r16b 实际提供的 API。
修改清单无法改变原生库的部署目标。构建检查 ELF、导出和 API 标识，
不保证旧系统的动态加载、运行时行为或新版系统的页大小要求。请在目标系统实际验收。

@HOST_INSTRUCTIONS@
