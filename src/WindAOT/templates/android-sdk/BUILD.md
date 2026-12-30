# 构建单 ABI 的 Android SDK 应用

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
gradle --offline --max-workers=1
~~~

不指定任务、执行 `assemble` 或 `assembleRelease` 都会用 CMake Release 构建，
生成已对齐的 `build/outputs/apk/release/app-release-unsigned.apk`。
安装或分发前，请用自己的密钥给该 APK 签名。示例命令使用 SDK Build Tools 中的 apksigner。

~~~text
apksigner sign --ks my-key.jks --out app-release.apk build/outputs/apk/release/app-release-unsigned.apk
apksigner verify --verbose app-release.apk
~~~

| 需要的原生符号 | 选项 | 结果 |
| --- | --- | --- |
| 发布包 | 默认或 `-PwindaotSymbols=strip` | 从生成的 SO 移除调试信息和非必要符号 |
| 保留符号 | `-PwindaotSymbols=keep` | 生成的 SO 带调试信息 |
| 单独归档 | `-PwindaotSymbols=separate` | 生成的 SO 已剥离，配套 `.dbg` 留在 `build/native/release/<abi>/symbols/` |

符号选项作用于 WindAOT 构建的原生库。捕获的第三方库和框架 PAL 保持原文件。
请将分离的符号和相应版本的 APK 一起归档，勿将它们打入 APK。

显式运行 `gradle assembleDebug` 可保留原生调试信息并生成
`build/outputs/apk/debug/app-debug.apk`。每次构建使用新的一次性调试密钥，
签名后删除密钥。两次调试构建无法互相覆盖安装。两种构建都使用捕获的原始 IL 和清单，
不会改变应用的 debuggable 设置或重新调用 C# 编译器。

## 输入与验证

* `capture/capture.json` 记录 SDK 选择的单个 ABI、Java 代码生成器、托管入口、
  原生库名、API、JAR 和许可文件。构建会检查输入的 SHA256。
* `compileNativeRelease` 在 `native/<abi>` 调用 CMake 的 `app` 目标。
  默认使用一个编译进程，可设置 `CMAKE_BUILD_PARALLEL_LEVEL`。
* `compileDexRelease` 从捕获的 SDK 包装源和 JAR 生成 DEX。保持全部生成的包装类，
  不使用依赖官方 ILC 扫描图的 Java 裁剪规则。
* `packageRelease` 沿用 SDK 已链接的资源包和清单，保留托管代码使用的资源 ID。
  同时检查原生库的 ABI、最低 API、JNI 入口和 64 位页对齐。
* `assembleRelease` 验证 ZIP 对齐及原始资源条目。`assembleDebug` 还会验证调试签名。
  此工程不启动设备。运行测试仍需实际验证托管入口、Activity 生命周期及 Java 对象回收。

应用源码、目标或资源发生变化时，请从独立的 .NET Android 项目副本重新捕获并导出。
