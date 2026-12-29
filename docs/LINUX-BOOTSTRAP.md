# 用旧版 glibc 自举 Linux x64 工具

可以在新系统上运行种子编译器，在编译和链接导出的 C++ 时选择更早的目标库。种子程序的 glibc 要求不会随 C++ 源码传递。每个应用的最低要求还取决于它的源码、目标工具链和预编译依赖。

用 [259bb9cb](https://github.com/YingFengTingYu/WindAOT/commit/259bb9cb2d6ec3fa5a6822d08eb2344fdc27c0ec) 导出一次 `Portability` 工程，再用同一个 GCC 11.2 前端编译两次。两次构建都启用了严格 C++11，分别静态链接各自目标的 libstdc++。

| 目标开发环境 | ELF 直接引用的最高 GLIBC 版本 | 运行结果 |
| --- | --- | --- |
| glibc 2.35 | 2.34 | 2.35 通过，2.31 加载器报告缺少 GLIBC_2.34 |
| glibc 2.17 | 2.14 | 在 2.17、2.28、2.31、2.35 上分别运行三次，标准输出均与 CoreCLR 相同 |

最低实测版本是 2.17。上表使用同一 WSL2 内核和不同发行版的用户空间，未验证 2.14 用户空间或旧内核。

## 准备工具链

先按 [Linux x64 发布和验证](WIND.md#linux-x64-发布和验证) 准备托管版和 NativeAOT 种子。以下命令都在源码根目录执行。将 `TOOLCHAIN` 设为目标系统的 CMake 工具链文件路径，`OPENSSL_PAL` 设为与种子版本匹配的 Linux x64 NativeAOT 包中的 `libSystem.Security.Cryptography.Native.OpenSsl.a` 路径。两者都使用绝对路径。更换目标库时使用新的构建目录。

- GCC 的内建头文件（如 `immintrin.h`）需要匹配编译器前端。C 库和 C++ 标准库的头文件、启动对象和库要兼容目标系统。仅设置 [sysroot](https://gcc.gnu.org/onlinedocs/gcc/Directory-Options.html) 仍可能选用编译器安装目录里的启动对象和静态库。
- [静态链接 libstdc++](https://gcc.gnu.org/onlinedocs/gcc/Link-Options.html) 可以去掉动态 C++ 标准库依赖。静态库自身引用的 glibc 版本仍会影响最终 ELF。
- 若已有完整的目标编译器驱动，可导出 `CC` 和 `CXX`，在以下命令中省略 `-DCMAKE_TOOLCHAIN_FILE` 和 `-ToolchainFile`。用 `"$CXX" -print-file-name=Scrt1.o` 等命令初查搜索路径，最终以链接记录为准。

## 可选预检

[小型预检工程](../evaluation/LinuxBootstrapProbe) 分别检查 C 和 C++ 的 glibc 头文件版本，验证线程局部存储，并调用 [.NET 的 OpenSSL 初始化接口](https://github.com/dotnet/runtime/blob/v11.0.1/src/native/libs/System.Security.Cryptography.Native/openssl.c#L1418-L1422)。这个示例使用 CMake 3.20 或更新版本、Ninja 和 GNU ld。可从 `probe.map` 查看启动对象和库的路径。

```sh
out=artifacts/probe-217
LDFLAGS="${LDFLAGS:+$LDFLAGS }-static-libstdc++" \
  cmake -S evaluation/LinuxBootstrapProbe -B "$out" -G Ninja \
    -DCMAKE_BUILD_TYPE=Release -DCMAKE_TOOLCHAIN_FILE="$TOOLCHAIN" \
    -DDN2CPP_OPENSSL_PAL:FILEPATH="$OPENSSL_PAL"
cmake --build "$out" --parallel 1
ninja -C "$out" -t deps | grep -E '/(features\.h|immintrin\.h|type_traits)$' | sort -u
grep -E '^LOAD .*/(S?crt1\.o|crtbeginS?\.o|libstdc\+\+\.a|libgcc\.a|libc\.so)' "$out/probe.map" | sort -u
python3 -B evaluation/check_linux_glibc.py "$out/probe" --target x64 --max-glibc 2.17 --out "$out/abi.json"
"$out/probe"
```

程序分别输出编译时的头文件版本和运行时实际加载的 glibc 版本。在构建机上两者可以不同。还要把同一个 `probe` 拷到目标环境执行，确认 OpenSSL 初始化成功并检查加载的库。

自举脚本会检查第一轮导出的 `generated/linux-pal-imports.txt`。如果其中包含 `SystemNative_*`，请将 `OPENSSL_PAL` 指向同一目标包内保留了 `libSystem.Native.a` 的原生目录中的 OpenSSL 静态库。使用交叉工具链或 sysroot 时，脚本将此目录显式传给 CMake，避免按主机环境选择目标库。完成后可在 `bootstrap.json` 中核对 `openSslPalSha256` 和按需生成的 `systemPalSha256`。

## 自举和验收

```sh
LDFLAGS="${LDFLAGS:+$LDFLAGS }-static-libstdc++" \
  pwsh -NoProfile -File evaluation/BootstrapWind.ps1 \
    -Managed artifacts/managed -Seed artifacts/native-host -Out artifacts/self-217 \
    -ToolchainFile "$TOOLCHAIN" -OpenSslPal "$OPENSSL_PAL" -Jobs 2
python3 evaluation/check_linux_glibc.py artifacts/self-217/native/windaot \
  --target x64 --max-glibc 2.17 --out artifacts/glibc-217.json
pwsh -NoProfile -File evaluation/PackWind.ps1 \
  -Tool artifacts/self-217/native/windaot -Out artifacts/dist-self-217
```

[ELF 检查脚本](../evaluation/check_linux_glibc.py) 使用 GNU `readelf` 记录哈希、架构、直接依赖库和版本化符号。检查包含弱符号和没有对应导入符号的版本要求。超限或无法判定的 glibc 标签会使检查失败。选择静态 libstdc++ 时再确认 `needed` 中没有 `libstdc++.so.6`。

在目标环境中解压完整的包，按[Linux 使用说明](../evaluation/TOOL-linux.md)导出示例并编译运行，以覆盖间接依赖、动态加载库和内核接口。

在 .NET 11.0.1 的验证中，glibc 2.17 加系统 OpenSSL 1.0.2k 能运行 `--version`，实际转译时会报告 `No usable version of libssl was found`。在独立环境中额外提供兼容的 OpenSSL 1.1.1k 后，同一程序重新转译自身，生成的 1,446 个文件与种子输出逐项一致。示例导出也在 glibc 2.35 和 OpenSSL 3 上通过。部署时请选用目标系统维护的兼容库。
