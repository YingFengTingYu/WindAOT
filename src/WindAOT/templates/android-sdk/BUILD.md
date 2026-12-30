# 构建单 ABI 的 Android SDK 调试包

在 Android Studio 中按 Gradle 工程打开此目录，或使用 JDK 21 和 Gradle 9.3.1。
工程只使用 Gradle 内置插件，无需联网解析 Android Gradle 插件。构建需要 Android
SDK Platform 37、Build Tools 37.0.0、NDK r27d、CMake 3.22.1 或更高版本及 Ninja。

设置 ANDROID_HOME 和 ANDROID_NDK_HOME。未指定 NDK 时，使用 SDK 中的
`ndk/27.3.13750724`。将 CMake 和 Ninja 放在 PATH 中，或在工程根目录的
`local.properties` 中按以下格式填写实际安装路径。

~~~properties
sdk.dir=C:/Android/Sdk
ndk.dir=C:/Android/Sdk/ndk/27.3.13750724
cmake.dir=C:/Android/Sdk/cmake/3.22.1
~~~

在工程根目录运行

~~~text
gradle --offline --max-workers=1 assembleDebug
~~~

APK 位于 `build/outputs/apk/debug/app-debug.apk`。每次构建都使用新生成的一次性调试密钥，
签名后删除密钥。两次生成的 APK 无法互相覆盖安装。请在隔离的测试设备或模拟器中验证，
不要直接覆盖已有安装。工程不使用个人签名配置，也不提供正式发布签名。

## 输入与验证

* `capture/capture.json` 记录 SDK 选择的单个 ABI、Java 代码生成器、托管入口、
  原生库名、API、JAR 和许可文件。构建会检查输入的 SHA256。
* `compileNativeDebug` 在 `native/<abi>` 调用 CMake 的 `app` 目标。
  默认使用一个编译进程，可设置 `CMAKE_BUILD_PARALLEL_LEVEL`。
* `compileDexDebug` 从捕获的 SDK 包装源和 JAR 生成 DEX。保持全部生成的包装类，
  不使用依赖官方 ILC 扫描图的 Java 裁剪规则。
* `packageDebug` 沿用 SDK 已链接的资源包和清单，保留托管代码使用的资源 ID。
  同时检查原生库的 ABI、最低 API、JNI 入口和 64 位页对齐。
* `assembleDebug` 对 APK 签名，验证签名、ZIP 对齐及原始资源条目。
  此工程不启动设备。运行测试仍需实际验证托管入口、Activity 生命周期及 Java 对象回收。

应用源码、目标或资源发生变化时，请从独立的 .NET Android 项目副本重新捕获并导出。
