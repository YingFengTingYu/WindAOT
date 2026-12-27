# WindAOT · legacy

此分支保留 WindAOT 0.2 系列的独立实现。新项目请先阅读 [main 分支的说明](https://github.com/YingFengTingYu/WindAOT/tree/main)。两条分支的转换器、命令行和原生运行库请分别使用。

WindAOT 把 .NET 程序集里从入口可达的 IL 编译成 C++11 源码。转换器由 C# 编写，通过 Mono.Cecil 读取元数据。生成程序包含编译好的函数、静态类型信息、垃圾回收器和目标平台支持代码。运行时无需原始程序集或 .NET，没有解释器、JIT 和动态程序集加载器。

**0.2.0-preview.7** 复用已消费的临时引用槽，优化短值类型运算符。Windows x64 补充有序字典、委托比较器、只读列表与带偏移时间戳的 JSON 输出，以及 GDI+ 位图操作。覆盖范围和限制见 [Windows x64 验证](docs/windows-checks.md)。

preview.6 已支持分配量统计、泛型运算、静态生成的 JSON 写入、并发队列、并行循环、文本读取、文件枚举、枚举值解析和原生回调。

Windows 默认复用最多 512 KiB 的小对象分配块，CMake 可用 `-DWINDAOT_SMALL_POOL=OFF` 关闭，portable 默认关闭。详见[托管堆与 GC 诊断](docs/gc.md)、[微基准结果](docs/performance.md)和[复现脚本](benchmarks/README.md)。

## 选择目标

| 用途 | 选项 | 运行环境 |
| --- | --- | --- |
| Windows 桌面程序 | `--platform windows --target x64` 或 `--target x86` | Win32、COM、原生图形驱动、文件、网络、线程和异步操作等 |
| 计算、嵌入式逻辑或静态库 | `--platform portable`，默认 | 单线程，可选大端和 32 位目标 |

[Windows 构建与验收](docs/windows.md) 包含直接生成 C++、用 MSVC 构建、复制资源和对照 .NET 运行的完整步骤。命令行可用 `--check` 检查可达调用图，检查本身不会写输出目录。编译器覆盖的是 .NET API 的一个子集。对新项目应使用可信输入并在目标环境运行对照测试。

如果已经有本地发布目录，直接执行 `.\artifacts\tool\WindAOT.exe --help` 即可。复制工具时保留同目录的 DLL 和 JSON 文件，主机需要 .NET 10 运行时。目标程序不依赖这些文件。

## 先运行一个程序

在仓库根目录执行。构建转换器需要 .NET 10 或 11 SDK 和 .NET 10 运行时。生成 C++ 不需要安装原生编译器。下面的原生构建步骤需要 CMake 和对应的 C++ 工具链。

```powershell
dotnet build WindAOT.slnx -c Release
$tool = ".\src\WindAOT\bin\Release\net10.0\WindAOT.dll"
dotnet $tool .\tests\Smoke\bin\Release\net10.0\Smoke.dll --target x64 -o .\artifacts\hello
cmake -S .\artifacts\hello -B .\artifacts\build-hello -A x64
cmake --build .\artifacts\build-hello --config Release
.\artifacts\build-hello\Release\program.exe
```

在 x64 上，程序依次输出 `WindAOT 编译测试`、`853845998`、`8` 和 `True`。最后两行是目标指针大小和小端判断。也可以直接使用 GCC 编译生成的文件。

```sh
g++ -std=c++11 -pedantic-errors -fno-rtti -fno-exceptions -ffp-contract=off -O2 artifacts/hello/program.cpp -o hello
./hello
```

## 打包独立 Windows 工程

```powershell
dotnet $tool .\Sample.dll --windows-project .\artifacts\Sample.zip --content .\assets
```

一次生成包含 x64、x86 和指定资源的 C++11 工程。解压后在项目根目录运行 `cmake -S . -B build -A x64` 和 `cmake --build build --config Release --target app`。要生成 32 位程序，另选构建目录并将平台换成 `Win32`。压缩包包含两种架构的源码和资源的 SHA-256 清单。[Windows 示例](docs/windows.md) 给出了完整命令。

## 转换自己的 DLL

```text
windaot <input.dll> -o <目录> [--platform portable|windows] [--target x64] [-r <依赖目录>] [--trace-il]
windaot <input.dll> --platform windows [--target x86] [--check] [--unit-size N]
windaot <input.dll> --windows-project <项目.zip> [--content <资源目录>] [-r <依赖目录>]
windaot <library.dll> --entry Namespace.Type::Main -o <目录>
windaot <library.dll> --export Namespace.Type::Method[=alias] -o <目录>
```

- 直接使用生成目录下的 `WindAOT.exe`，或把上面的 `windaot` 换成 `dotnet WindAOT.dll`。可以用 `dotnet pack src/WindAOT -c Release -o artifacts/packages` 生成本地 .NET 工具包。
- 输入应为包含 IL 的普通托管程序集。请传入构建输出目录里的 DLL。引用程序集、NativeAOT 产物和单文件宿主不可作为输入。
- 默认使用程序集入口，接受静态 `void` 或 `int` 方法，可有一个 `string[]` 参数。`--entry` 可选择类库中的静态方法。`--export` 可重复，生成静态库和 C 接口。
- 依赖程序集从输入目录和可重复的 `-r` 目录中解析。`--trace-il` 在生成代码中附上 IL 偏移及指令名。
- 输出目录内，`program.cpp` 包含入口和类型表。Windows 大型程序还有 `program.hpp` 和 `unit_*.cpp`，默认按每 1,000 个方法分组。`--unit-size 0` 生成单个翻译单元。`wind_rt.hpp` 是目标端支持代码，Windows 上的 `application.res` 保存可选的应用图标、版本和清单，`CMakeLists.txt` 用于原生构建。`windaot.json` 记录方法、类型布局、内建调用、导入导出和生成文件校验值。
- 编译器先完成转换再写盘。默认保护同名用户文件和被手动修改过的生成文件。仅在确认需要覆盖时使用 `--force`。
- 发生错误时查看方法名、IL 偏移和操作码。例如不支持的框架调用会显示 `IL_0005 (call): Unsupported framework call ...`。没有解释器兜底。

## 大端与 32 位

`--target` 选择目标 ABI 的宽度和字节序，`--arch` 是同义参数。可用 `--endian big` 或 `--endian little` 额外校验。选择目标不会自动安装或调用交叉编译器。

| 目标 | 指针 | 字节序 | 本地验证环境 |
| --- | ---: | --- | --- |
| `x64` | 64 位 | 小端 | Windows MSVC、Linux GCC |
| `x86` | 32 位 | 小端 | Windows MSVC、Linux i686 GCC + QEMU |
| `arm32` | 32 位 | 小端 | Linux armhf GCC + QEMU |
| `arm64` | 64 位 | 小端 | Linux AArch64 GCC + QEMU |
| `ppc32` | 32 位 | 大端 | Linux PowerPC GCC + QEMU |
| `ppc64` | 64 位 | 大端 | Linux PowerPC64 GCC + QEMU |
| `ppc64le` | 64 位 | 小端 | Linux PowerPC64LE GCC + QEMU |
| `wasm32` | 32 位 | 小端 | WASI SDK Clang + Wasmtime |

在 Linux 里使用 PowerPC 交叉编译器和 QEMU 复测同一个程序集。大端 32 位的最后两行应为 `4` 和 `False`。

```sh
dotnet src/WindAOT/bin/Release/net10.0/WindAOT.dll tests/Smoke/bin/Release/net10.0/Smoke.dll \
  --target ppc32 --endian big -o artifacts/ppc32
powerpc-linux-gnu-g++ -std=c++11 -pedantic-errors -fno-exceptions -fno-rtti \
  -ffp-contract=off -O2 -static artifacts/ppc32/program.cpp -o artifacts/ppc32/hello
qemu-ppc artifacts/ppc32/hello
```

这些验证覆盖 Linux 用户态 ABI 和 [WASI 模块](docs/portable-targets.md)。Wasmtime 是测试使用的 WebAssembly 运行环境，生成的 C++ 不包含 IL 解释器。浏览器、游戏主机 SDK、设备驱动和游戏主机实机仍需分别验证。

## 嵌入 C++ 宿主

[Physics 示例](samples/Physics/Motion.cs) 把位置和速度按引用传入。生成后直接把 `program.cpp` 加入宿主项目，或用 CMake 构建静态库。

```powershell
dotnet $tool .\samples\Physics\bin\Release\net10.0\Physics.dll --target x64 `
  --export Physics.Motion::Step --export Physics.Motion::WeightedSum -o .\artifacts\physics-lib
```

```cpp
#include "windaot.h"
#include <cstdio>

int main() {
    float x = 3, velocity = 2;
    int32_t frame = 0;
    int status = windaot_Step(&x, &velocity, 4, 0.5f, &frame);
    if (status) std::fprintf(stderr, "%s\n", windaot_last_error());
    else std::printf("frame=%d x=%.1f velocity=%.1f\n", int(frame), x, velocity);
    windaot_reset();
    return status;
}
```

- 导出名默认为 `windaot_方法名`。支持公开静态的非重载方法、标量和标量引用参数、原生指针参数、标量或 void 返回值。非 void 方法的最后一个参数接收结果。返回状态 0 表示成功，1 表示托管异常，2 表示 ABI 或参数错误。
- 宿主应串行调用。通过 `windaot_last_error()` 读取失败原因。`windaot_reset()` 可在一次会话结束时清理静态状态和托管堆。
- 额外导出 `Physics.Motion::Simulate` 时，请按生成的 `windaot_imports.h` 提供 `sample_force`。在 portable 模式下只接受 `DllImport("__Internal", CallingConvention = CallingConvention.Cdecl)` 的静态标量和指针互操作子集。函数由链接器解析。详见[双向调用测试](tests/Verify/NativeDriver.cs)。

## 当前范围

两个平台都支持泛型特化、虚方法、接口、值类型、装箱、委托、闭包、静态构造、异常传播、数组、字符串、Span、部分集合与数学 API。部分类型的实现来自宿主 .NET 的框架 IL 和 [C# 支持代码](src/WindAOT/Managed)，随程序一起转换。`BinaryPrimitives` 按调用指定的字节序处理数值，包含非对齐地址上的 Int128 和 UInt128，也支持源与目标有重叠的整段 `ReverseEndianness`。可移植模式另外覆盖 `BigInteger` 的部分算术和字节转换、泛型栈、Span 搜索以及 ASCII、UTF-8、大小端 UTF-16 的常用编解码方法。

Windows 模式还支持部分 Win32、COM、函数指针和委托回调、异常过滤器、线程和同步、任务超时等待、可取消的异步延时、后台任务调度、异步状态机、流、资源、XML、JSON 读写、WebSocket 以及封闭类型集上的反射。不同项目使用的重载、数据结构、泛型实例和原生 ABI 可能超出已有支持。泛型按实际使用的类型特化。对未保留的类型或动态生成的方法，运行时无法补编译。

线程在访问托管堆时串行执行，部分原生等待会释放堆锁。回收器不移动对象，部分临时根可能保留到方法返回。区域性、正则表达式、格式化、复杂反射和异常信息与完整 .NET 运行时存在差异。图形、音频和联网能力取决于本机驱动和系统服务。

- [Windows 生成、构建与验收](docs/windows.md)
- [Windows x64 按功能验证及适用范围](docs/windows-checks.md)
- [编译器设计与内存布局](docs/design.md)
- [验证方法和跨架构示例](docs/testing.md)
- [第三方许可](THIRD-PARTY-NOTICES.txt)
