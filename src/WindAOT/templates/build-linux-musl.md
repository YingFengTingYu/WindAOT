## Linux musl

该工程的目标为 `linux-musl-@CPU@`，使用 musl 动态加载器。不要使用 glibc 工具链、glibc BCL/PAL 或其他架构的运行库。`--min-os` 是 glibc 符号版本上限，不适用于 musl；Linux 内核和 musl 最低版本应由用户选定的工具链以及实际执行验证确定。

在 Alpine Linux 等 musl 系统，可直接使用其原生 C/C++ 编译器。交叉编译请显式指定匹配 CPU 的 musl GCC/G++，例如 Bootlin 或自备工具链：

```sh
export WINDAOT_TARGET=@CPU@
export CC=/absolute/path/to/target-musl-gcc
export CXX=/absolute/path/to/target-musl-g++
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_TOOLCHAIN_FILE="$PWD/LinuxMuslToolchain.cmake"
cmake --build build --target app --parallel 2
```

`LinuxMuslToolchain.cmake` 是可选的交叉编译示例；已有正确 musl sysroot 的用户可以使用自己的 CMake 工具链。构建端将验证 CPU、ABI、libc，链接后会核对 ELF interpreter 及 GLIBC 版本，拒绝 glibc 或静态 ELF。预编译的 native runtime 同样必须标明 musl。

构建结果位于 `build/bin`，默认 Release 剥离符号。运行系统必须有与产物匹配的 musl loader 和 C++ 运行库。非 invariant globalization 需对应 musl ICU。`runtimePack.rid`、`baseVersion`、`palMode`、`palSha256` 锁定实际所用的 native PAL；若 `external`，需通过 `DN2CPP_NATIVEAOT_PAL_DIR` 指定匹配 RID 的原生库。不要用宿主 glibc 库补齐。对于没有官方 NativeAOT PAL 的架构，只能使用经验证的内置 PAL 和相应的功能范围。

`--crypto-backend` 与 `--tls-provider` 由导出时确定，不能在构建时切换其他 libc/后端。若选择 OpenSSL，需要目标系统对应 musl OpenSSL，不应借用 glibc 版本；无 ICU/OpenSSL 的应用可在导出时选择 invariant globalization 及 portable/disabled provider。实际功能以应用和运行环境测试为准。
