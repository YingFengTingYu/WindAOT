# 构建 Android 共享库

安装 JDK 17 或 21、Gradle 9.3.1、Android SDK Platform @COMPILE_SDK@、Build Tools
36.0.0、NDK @NDK_VERSION@、CMake 3.22.1 或更高版本和 Ninja。设置 ANDROID_HOME
或在 Android Studio 中指定 SDK。工程使用 Android Gradle 插件 9.1.1。

在本目录运行以下命令。可提前设置环境变量 CMAKE_BUILD_PARALLEL_LEVEL 限制原生并发数。

~~~text
gradle --max-workers=1 :library:assembleRelease
~~~

产物为 `library/build/outputs/aar/library-release.aar`。导出的 ABI 为 @ABIS@，
每个 ABI 使用 `native/<abi>` 下独立的原生工程。最低 API 为 @MIN_SDK@，
NDK 必须能直接支持这个值。AAR 中的库路径为 `jni/<abi>/lib@APP_NAME@.so`。

将 AAR 复制到应用模块的 `libs/` 目录，在该模块的 Groovy 构建脚本中引用它。

~~~groovy
dependencies {
    implementation files('libs/library-release.aar')
}
~~~

应用自行提供入口、权限和生命周期管理，并选择 AAR 包含的 ABI。加载
`lib@APP_NAME@.so` 后，先调用 `int32_t windaot_runtime_init(void)`。返回 0 后
才可调用托管代码通过 `UnmanagedCallersOnly(EntryPoint = "...")` 导出的 C 函数。
初始化可以重复调用。请在整个进程期间保留库引用。
