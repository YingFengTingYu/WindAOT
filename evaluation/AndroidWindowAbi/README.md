# 校验 Android 窗口导入和命令行

在 Windows 或 Linux 上运行。需要 Python 3.11+、.NET 11 SDK、Mono.Cecil 0.11.6
和 Android x64 实现包。脚本默认从 NuGet 本地缓存读取 Mono.Cecil，支持
`--cecil <Mono.Cecil.dll>`、`--dotnet <dotnet>` 和 `--runtime-pack <目录>`。
使用已构建的 WindAOT，输出目录必须尚不存在。

在仓库根目录执行，例如

```powershell
$out = Join-Path $env:TEMP ("window-abi-" + [guid]::NewGuid().ToString("N"))
python -B evaluation/AndroidWindowAbi/verify.py --tool (Get-Command windaot).Source --out $out
```

`--tool` 也接受 `windaot.dll`。只跑诊断和静态检查时加 `--check-only`。
脚本使用本地 Roslyn 编译一次 [生成器](Generate.cs)，在输出目录写入独立的
入口和库程序集。测试不执行这些程序集，不启动 Gradle、模拟器或设备，也不申请权限。

- 单个托管别名与依赖库中的三个别名必须在 `s0-boundaries.tsv` 中直接绑定到
  [窗口 API](../../src/WindAOT.Android/AndroidWindow.cs)。其他模块的同名导入、
  相似名称及桌面调用保持普通动态解析。
- 错误声明必须返回 2，诊断同时含 `--android-window` 和原始符号名。覆盖
  ExactSpelling、Cdecl、PreserveSig、SetLastError、MarshalAs、实例与泛型方法、
  泛型类型、返回值、参数数量和原始指针类型。另测禁用窗口、缺少 Main、
  Activity 冲突、SDK 下限、权限格式、长度和重复项。
- 完整模式还导出一个 API 24、compileSdk 30 的 x86_64 工程。检查清单、
  Java 权限列表、`windaot.json` 及生成 C++ 的三个链接别名与实际调用。
  原生编译与设备行为由 [AndroidWindow](../AndroidWindow/README.md) 单独验证。
