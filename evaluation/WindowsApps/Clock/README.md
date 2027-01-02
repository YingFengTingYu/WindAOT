# Windows 应用包的计时与超时

[.NET 11 的 Windows 计时语义](https://learn.microsoft.com/dotnet/core/compatibility/core-libraries/11/environment-tickcount-windows-behavior)要求 `Environment.TickCount` 和 `TickCount64` 排除休眠时间。对 UWP、Store 两代及 Phone 8.1，直接调用和反射保留的 getter 都使用 [QueryUnbiasedInterruptTime](https://learn.microsoft.com/en-us/windows/win32/api/realtimeapiset/nf-realtimeapiset-queryunbiasedinterrupttime)，把 100 纳秒单位换算成毫秒。旧版 VC11 的 `steady_clock` 继承自 `system_clock`，系统校时会影响这个时钟。

Phone 8.0 的两个架构均能编译该函数声明，但在所用 SDK 的目标库和公开清单中没有可用导入。[SDK 记录](../Capabilities/sdk.json)中两列均为 `H--`。修复前，HttpProbe 即使在普通调用点使用内联计时，元数据保留的 getter 也会使两份 XAP 构建报 `LNK2019`。现在应用直接调用和反射访问都显式拒绝，抛出 `PlatformNotSupportedException`。内部超时和缓冲池相对年龄可用 [GetTickCount64](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-gettickcount64)，它包含休眠时间。测量单次操作耗时可用 `Stopwatch`。

## 检查

[探针](Program.cs)对比直接读数与反射读数，按低 32 位回绕语义判断区间，并用 `SemaphoreSlim` 检查超时和成功获取。它不修改系统时间，也没有执行休眠测试。普通包无参启动。Phone 8.0 用 `phone80` 检查两个公共 getter 的直接及反射拒绝路径。

从仓库根目录运行。工具和 SDK 的准备见[应用打包说明](../README.md)。

```powershell
$out = Join-Path $env:TEMP ("WindClock-" + [guid]::NewGuid())
dotnet build evaluation/WindowsApps/Clock -c Release -o "$out/il" --artifacts-path "$out/obj"
dotnet "$out/il/AppClock.dll"
dotnet $tool "$out/il/AppClock.dll" --platform windows --windows-model phone80 `
    --windows-sdk 8.0 --target x86 -o "$out/phone"
py -3 -B "$out/phone/windows/build.py" --kits $phoneKits --clang $clang --diagnostics --jobs 2
```

[6 个包的检查记录](windows.json)均含 `QueryPerformanceCounter` 和 `QueryPerformanceFrequency`。两份 Phone 8.0 实际 PE 均有 `GetTickCount64`，均无 `QueryUnbiasedInterruptTime`，生成代码中保留不支持异常。其余四个 PE 均有后一个入口。

| 目标 | 验证 |
| --- | --- |
| Windows x64 原版 .NET 11.0.1 | 无参通过 |
| Store 8.0 x64 | Windows 11 签名激活，断言通过，Main 与进程码均为 0 |
| UWP x64、Store 8.1 x86 | 签名激活，断言通过，Main 为 0，进程码为 1 |
| Phone 8.0 x86、ARM32 和 8.1 x86 | 交叉编译和静态检查，未在手机执行 |

三次激活均核实了 AppContainer 令牌、包身份、输出及卸载。控制台重链接使用 `proof` 时成功返回 74。
