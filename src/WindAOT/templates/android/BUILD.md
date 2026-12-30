# 构建 Android 应用

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

这个目录是 Android Studio 项目的根目录。请安装 JDK 17 或 21、Gradle 9.3.1、
Android SDK Platform @COMPILE_SDK@、Build Tools 36.0.0、NDK @NDK_VERSION@、
CMake 3.22.1 或更新版本及 Ninja。Android Gradle 插件固定为
[9.1.1](https://developer.android.com/build/releases/agp-9-1-0-release-notes)。
通过 Android Studio 或本机环境变量 ANDROID_HOME 指定 SDK 位置。

## 生成 Gradle Wrapper

导出目录只提供 Wrapper 配置和发行包 SHA256。先从
[Gradle 官方校验表](https://gradle.org/release-checksums/) 核对已安装的 Gradle 9.3.1，
在此目录运行以下命令生成启动脚本和 Wrapper JAR。

~~~text
gradle wrapper --gradle-version 9.3.1 --distribution-type bin --gradle-distribution-sha256-sum b266d5ff6b90eada6dc3b20cb090e3731302e553a27c5d3e4df1f0d76beaff06
~~~

上面的校验值对应 Gradle 发行包。生成的 gradle/wrapper/gradle-wrapper.jar 应匹配
[9.3.1 Wrapper JAR 校验值](https://services.gradle.org/distributions/gradle-9.3.1-wrapper.jar.sha256)。

打开此目录并同步 Gradle。也可以在此目录直接运行 Gradle。省略任务名时，
默认执行 `:app:assembleRelease`，生成未签名的 Release APK。请自行配置发布签名。

~~~text
gradle --max-workers=1
~~~

若要限制每个 ABI 内的原生编译和链接并发数，在启动 Gradle 前把环境变量
CMAKE_BUILD_PARALLEL_LEVEL 设为正整数。例如在 PowerShell 中运行
~~~powershell
$env:CMAKE_BUILD_PARALLEL_LEVEL = '1'
~~~

发布包位于 `app/build/outputs/apk/release/`。调试时运行
`gradle :app:assembleDebug`，或在 Android Studio 选择 app 模块和受支持的设备。
Debug 始终保留完整的原生调试信息。

## 发布符号

Release 使用 CMake 的 Release 配置。默认的 `-PwindaotSymbols=strip` 会剥离
`libwindaot_app.so` 的调试符号。以下命令分别将符号保留在库中或单独保存。

~~~text
gradle :app:assembleRelease -PwindaotSymbols=keep
gradle :app:assembleRelease -PwindaotSymbols=separate
~~~

使用 `separate` 时，APK 内仍是剥离后的库。将本次构建的
`app/.cxx/Release/<配置哈希>/<ABI>/symbols/libwindaot_app.so.dbg`
与对应 APK 一起归档，避免清理工程时丢失。预编译的全球化 PAL 保持原样。

## 原生入口和应用数据

此导出支持 @ABIS@。每个 ABI 使用 native/ 下的对应工程，生成 libwindaot_app.so。
清单与原生编译都使用 API @MIN_SDK@。如果 NDK 把指定的 API 映射到其他版本，
请选用该 NDK 能直接部署的 API 重新导出。64 位目标启用
[16 KiB 页支持](https://developer.android.com/guide/practices/page-sizes)。

@HOST_INSTRUCTIONS@
