## Linux

使用和导出工程相同系统族的工具链。交叉编译时给第一条命令追加合适的 `-DCMAKE_TOOLCHAIN_FILE=...`。

```sh
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build build --target app --parallel 2
```

构建结果位于 `build/bin`。如需避免宽整数扩展，配置时加 `-DDN2CPP_PORTABLE_WIDE=ON`。GNU/Linux 上可增加 `-DDN2CPP_USE_LIBM_CBRT=ON`，让立方根调用系统数学库。

默认使用内置摘要实现。若链接时缺少签名等操作需要的 `CryptoNative_*` 符号，可给配置命令加上 `-DDN2CPP_OPENSSL_PAL:FILEPATH=/absolute/path/to/libSystem.Security.Cryptography.Native.OpenSsl.a`。从匹配目标架构、系统和 `windaot.json` 所列框架版本的 NativeAOT 运行时包中选择静态库。运行时需提供兼容的系统 OpenSSL 库。
