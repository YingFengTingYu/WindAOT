此工程从 .NET for Android 的 SDK 构建结果导入单个 Activity。每次系统创建 Activity 时，
Java 宿主在界面线程调用由原始 IL 生成的托管构造函数和 OnCreate。基类 onCreate
接收系统传入的 Bundle，SetContentView 按资源名称解析当前 APK 的布局 ID。
Activity 销毁时释放托管对象和 Java 实例的引用。原始类型和资源映射见 windaot.json。

此入口仅支持导入器已验证的生命周期和布局调用。它不提供通用 Java.Interop 运行时、
任意 Java 对象桥接或控制台入口。重新生成应用代码或资源后，请重新捕获 SDK 输出并导出工程。
