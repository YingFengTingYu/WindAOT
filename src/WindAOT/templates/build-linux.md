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

`windaot.json` 中的 `runtimePack.rid`、`baseVersion`、`palMode` 和 `palSha256` 约束本次构建。`generated/linux-pal-imports.txt` 记录实际可达的原生调用。

- `bundled` 只使用导出的 `pal/` 文件，`builtin` 只允许内置 PAL。这两种模式都不能用缓存或命令行指定的其他库补齐。
- `external` 是薄工具原包的原生依赖模式。需要额外静态库时，可使用锁定的 `Microsoft.NETCore.App.Runtime.NativeAOT.<rid>` 对应版本。交叉编译时传 `-DDN2CPP_NATIVEAOT_PAL_DIR:PATH=/absolute/path/to/runtimes/<rid>/native`。CMake 校验目标和摘要，不自动下载。

更换密码或 TLS 后端需要重新导出。显式 `--crypto-backend openssl` 在首次使用时读取可执行文件旁的 `libSystem.Security.Cryptography.Native.OpenSsl.so`。部署的文件需匹配 `runtimePack.openSslLibrarySha256`，系统还需可用的 OpenSSL 和 `/proc`。分发时保留对应的许可证和第三方声明。

仅指定 `--crypto-backend portable` 时，curl 可以使用 HTTPS，托管证书链和流式 TLS 不可用。要为 `X509Chain` 和 `SslStream` 选择 Mbed TLS 适配器，请同时指定 `--crypto-backend portable --tls-provider mbedtls`。`--tls-provider disabled` 禁用托管链和 TLS，并限制内置 curl 只使用明文 HTTP。

需要命名区域日期数据的工程会检查相应的 `libSystem.Globalization.Native.a`。运行机器仍需兼容的 ICU。明确启用 `InvariantGlobalization` 时无需 ICU。
