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
