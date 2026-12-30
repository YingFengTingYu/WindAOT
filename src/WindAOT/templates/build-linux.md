## Linux

使用和导出工程相同系统族的工具链。交叉编译时给第一条命令追加合适的 `-DCMAKE_TOOLCHAIN_FILE=...`。

```sh
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build build --target app --parallel 2
```

默认 Release 剥离非必要符号。可在配置时传 `-DWINDAOT_SYMBOLS=separate`，
在 `build/symbols` 另存对应的 `.dbg`，或使用 `-DWINDAOT_SYMBOLS=keep` 保留调试信息。
需要调试时选择 `-DCMAKE_BUILD_TYPE=Debug`，此配置始终保留调试信息。

构建结果位于 `build/bin`。如需避免宽整数扩展，配置时加 `-DDN2CPP_PORTABLE_WIDE=ON`。GNU/Linux 上可增加 `-DDN2CPP_USE_LIBM_CBRT=ON`，让立方根调用系统数学库。

仅需内置摘要操作时，工程不依赖 NativeAOT 包。用到完整 OpenSSL 接口或网络接口枚举时，CMake 会列出触发依赖的入口和静态库。本机 Linux x64、ARM64 的 glibc 构建会按 `windaot.json` 的框架版本，从 `NUGET_PACKAGES` 或默认 `~/.nuget/packages` 中查找 `Microsoft.NETCore.App.Runtime.NativeAOT.<rid>`，不会自动下载。

交叉编译或使用其他缓存时，在配置命令中加 `-DDN2CPP_NATIVEAOT_PAL_DIR:PATH=/absolute/path/to/runtimes/<rid>/native`，选择与目标架构、系统 ABI 和框架版本匹配的目录。只指定 OpenSSL 归档仍可用 `-DDN2CPP_OPENSSL_PAL:FILEPATH=/absolute/path/to/libSystem.Security.Cryptography.Native.OpenSsl.a`。使用完整接口的目标还需要兼容的系统 OpenSSL 库。发布时请保留对应包的许可证和第三方声明。

CoreLib 的命名区域日期路径可选用同一目录的 `libSystem.Globalization.Native.a`。CMake 会用目标链接器检查所需入口。缺少匹配的静态库或运行机器没有兼容 ICU 时，日期数据回退到不变文化。启用 `InvariantGlobalization` 后，这条路径不需要 ICU。
