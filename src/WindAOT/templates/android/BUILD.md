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

打开此目录并同步 Gradle。也可以直接用已安装的 Gradle 生成未签名的 Release APK。

~~~text
gradle --max-workers=1 :app:assembleRelease
~~~

若要限制每个 ABI 内的原生编译和链接并发数，在启动 Gradle 前把环境变量
CMAKE_BUILD_PARALLEL_LEVEL 设为正整数。例如在 PowerShell 中运行
~~~powershell
$env:CMAKE_BUILD_PARALLEL_LEVEL = '1'
~~~

APK 位于 app/build/outputs/apk/release/。在 Android Studio 运行调试版时，
选择 app 模块和受支持的目标设备。

## 原生入口和应用数据

此导出支持 @ABIS@。每个 ABI 使用 native/ 下的对应工程，生成 libwindaot_app.so。
清单与原生编译都使用 API @MIN_SDK@。如果 NDK 把指定的 API 映射到其他版本，
请选用该 NDK 能直接部署的 API 重新导出。64 位目标启用
[16 KiB 页支持](https://developer.android.com/guide/practices/page-sizes)。

每次启动新进程，宿主会把 app/src/main/assets/windaot/ 中的文件按原相对路径复制到
应用私有文件目录的 windaot/ 下。打包的文件会覆盖同名文件。请为存档和设置使用独立的相对路径。
宿主在后台线程中运行原生入口，将这个目录设为当前工作目录。
旋转屏幕或返回前台会恢复当前状态和最近的输出，同一进程只运行一次入口。

默认情况下 Main 收到空参数数组。导出时可重复使用 `--android-argument <value>`
按顺序传入参数，允许空字符串和空格。所有 ABI 共享同一组参数。
参数以 JSON 数组写入项目清单和 APK 的原始资源，其他应用无法通过 Intent 覆盖它们。
请勿将密钥等敏感值打包到应用。
