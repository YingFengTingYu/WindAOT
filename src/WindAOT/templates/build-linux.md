## Linux

使用和导出工程相同系统族的工具链。交叉编译时给第一条命令追加合适的 `-DCMAKE_TOOLCHAIN_FILE=...`。

```sh
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build build --target app --parallel 2
```

构建结果位于 `build/bin`。如需避免宽整数扩展，配置时加 `-DDN2CPP_PORTABLE_WIDE=ON`。GNU/Linux 上可增加 `-DDN2CPP_USE_LIBM_CBRT=ON`，让立方根调用系统数学库。
