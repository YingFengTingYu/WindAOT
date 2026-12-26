# 补充验证 ppc64le 和 wasm32

> 这份历史说明省略了外部样例。当前可复现的步骤见 [legacy 文档](https://github.com/YingFengTingYu/WindAOT/tree/legacy)。

从 WindAOT 仓库根目录运行 [Verify](../tests/Verify)。下面以 Windows 上的 .NET 和 WSL 内的 Linux x64 工具为例。Linux x64 宿主可省略 `--wsl`。

| 目标 | 指针与字节序 | 编译器 | 执行方式 |
| --- | --- | --- | --- |
| `ppc64le` | 8 字节，小端 | `powerpc64le-linux-gnu-g++` 静态链接 | `qemu-ppc64le ./program` |
| `wasm32` | 4 字节，小端 | [WASI SDK](https://github.com/WebAssembly/wasi-sdk/releases/tag/wasi-sdk-35) 的 `clang++ --target=wasm32-wasip1` | [Wasmtime](https://github.com/bytecodealliance/wasmtime/releases/tag/v52.0.1) 执行 `wasmtime run ./program.wasm` |

两者沿用 [portable 验证](testing.md) 的清单检查和输出对照，编译参数均为 `-std=c++11 -pedantic-errors -fno-exceptions -fno-rtti -ffp-contract=off -O2`。`--stress` 增加 `-DWINDAOT_GC_STRESS`。PowerPC 额外使用 `-static`。

## 工具来源

本轮使用 Ubuntu 24.04 的 GCC 13.2.0、QEMU 8.2.2、WASI SDK 35.0 的 Clang 23.1.6 和 Wasmtime 52.0.1。PowerPC 工具来自 [Ubuntu 归档](https://archive.ubuntu.com/ubuntu/)，对应软件包为 `g++-powerpc64le-linux-gnu`、`libc6-dev-ppc64el-cross`、`qemu-user` 及其依赖。使用独立工具目录时，按 `apt-cache show` 中对应版本的 `Filename` 和 `SHA256` 下载并校验，使用 `dpkg-deb -x` 解包到同一目录，将该目录传给 `--sysroot`。

可在 WSL 的空目录执行以下命令获取同版本的两个 WASI 工具。下文示例以 `~/.cache/windaot-tools/preview5-abis` 为解包目录，PowerPC 工具在其 `ppc64le` 子目录中。校验值取自上表所链接的官方发布页。

```bash
set -e
sdk=wasi-sdk-35.0-x86_64-linux.tar.gz
runner=wasmtime-v52.0.1-x86_64-linux.tar.xz
curl -fLO "https://github.com/WebAssembly/wasi-sdk/releases/download/wasi-sdk-35/$sdk"
curl -fLO "https://github.com/bytecodealliance/wasmtime/releases/download/v52.0.1/$runner"
sha256sum -c <<EOF
92848e3c1e3ba924d88489232ab916af7e7ff143ae9dd5f0e437ee0ba4e88d72  $sdk
d9ba28a44c5eef07c6ca9290264433087895a601aef48ba7ea37d92922fdca9b  $runner
EOF
tar -xf "$sdk"
tar -xf "$runner"
```

## 运行

WSL 下的工具路径按 Linux 路径解析。`--wasi-cxx` 和 `--wasmtime` 分别指定可执行文件，省略时从 `PATH` 查找 `clang++` 和 `wasmtime`。`--sysroot` 可指定包含 Linux 交叉工具和库的独立目录，WASI SDK 会自行查找标准库。

```powershell
dotnet build tests/Verify -c Release
$verify = "tests/Verify/bin/Release/net10.0/Verify.dll"
$tools = "/home/wind/.cache/windaot-tools/preview5-abis"  # 改成实际解包目录
$toolArgs = @(
    "--wasi-cxx", "$tools/wasi-sdk-35.0-x86_64-linux/bin/clang++",
    "--wasmtime", "$tools/wasmtime-v52.0.1-x86_64-linux/wasmtime"
)
# 使用系统安装的 PowerPC 工具时，省略下面一行。
$toolArgs += @("--sysroot", "$tools/ppc64le")
dotnet $verify --wsl --stress --targets "ppc64le,wasm32" --projects "Smoke,Abi,Core" @toolArgs
```

## 核对产物

验证目录位于 `artifacts/verify-v1/wsl/Release/<目标>/<项目>`。可在 WSL 里运行以下命令，另行检查两个 Smoke 文件的格式和实际输出。请将 `tools` 换成实际解包目录。PowerPC 产物应为 64 位小端 PowerPC ELF，WASI 产物应为 wasm32 模块。两个程序输出的最后两行应分别为 `8`、`True` 和 `4`、`True`。

```bash
cd artifacts/verify-v1/wsl/Release
tools="$HOME/.cache/windaot-tools/preview5-abis"
readelf -h ppc64le/Smoke/program
PATH="$tools/ppc64le/usr/bin:$PATH" qemu-ppc64le ppc64le/Smoke/program
"$tools/wasi-sdk-35.0-x86_64-linux/bin/llvm-objdump" -h wasm32/Smoke/program.wasm
"$tools/wasmtime-v52.0.1-x86_64-linux/wasmtime" run wasm32/Smoke/program.wasm
```

这组用例只覆盖 portable 代码路径。PowerPC 使用 QEMU 用户态模拟。[Wasmtime](https://docs.wasmtime.dev/cli-options.html#run) 在宿主上编译并执行 WASI 模块。验证范围不包括 PowerPC 实机、浏览器、游戏窗口或 GPU。
