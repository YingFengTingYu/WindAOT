# WindAOT Linux x64

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

将归档解压到空目录，在该目录中使用工具。部署时请复制整个目录，无需安装到系统。包含 `windaot.dll` 的托管版需要 .NET 11 运行时，也可用 `dotnet ./windaot.dll` 启动。独立原生版无需安装 .NET，请保留 `framework/` 中供转换器读取的程序集。自举版需要兼容的系统 OpenSSL 库。

```sh
sha256sum -c SHA256SUMS
./windaot --version
./windaot ./example/Portability.dll --check --report ./check
./windaot ./example/Portability.dll --target x64 -o ./project
```

`--check` 检查转换闭包。生成的工程包含 C++11 源码和构建说明 `project/BUILD.md`。安装 CMake 3.20 或更新版本、Ninja 及 C/C++ 工具链后，可在当前目录继续执行。

```sh
cmake -S ./project -B ./build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build ./build --target app --parallel 2
./build/bin/Portability
```

部署生成的应用时，请复制整个 `build/bin` 目录，保留其中的 `licenses/`。转换自己的应用时，换用入口 DLL，保留同目录下的依赖。资源可通过 `--content` 传入。为每次检查和导出指定新的输出路径。仅处理可信输入。

默认 Release 会剥离非必要调试符号。可在配置时加 `-DWINDAOT_SYMBOLS=separate`，把符号另存到 `build/symbols`。生成旧系统应用时，使用匹配目标的编译器和 sysroot。`--min-os` 检查直接引用的 glibc 版本上限，详见 [Linux 目标矩阵](https://github.com/YingFengTingYu/WindAOT/blob/main/docs/LINUX-ARCHITECTURE-MATRIX.md)。

## 从 .NET Android 项目导出 Gradle 工程

在独立副本中构建可信的 `net11.0-android` 应用。除本工具外，这一步还需 Python 3.11+、.NET 11 SDK 和 Android 工作负载、JDK、Android SDK、NDK 和目标 RID 的 .NET 实现包。从解压目录运行以下示例，把项目路径改为自己的副本。捕获目录与导出目录都应选用副本之外的新路径。

~~~text
python3 -B tools/AndroidSdk/capture_project.py --project-copy /work/copy/App.csproj --rid android-x64 --windaot ./windaot --android-project gradle-out sdk-inputs
~~~

脚本执行项目还原、生成 SDK 输入并调用 WindAOT。每次只处理一个 RID。Gradle 构建和签名步骤见导出目录的 `BUILD.md`。已安装的工作负载决定可用 RID。原版 .NET Android SDK 项目接入仍属实验功能，详见包内的 `tools/AndroidSdk/PROJECT.md`。普通 DLL 的 Gradle 工程、共享库和历史 ABI 走单独的[Android 导出流程](https://github.com/YingFengTingYu/WindAOT/blob/main/docs/ANDROID.md)。
