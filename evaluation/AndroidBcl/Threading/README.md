# Android 线程、同步与异常

## 上游和本地探针

从仓库根目录运行。需要 Python 3.11+、.NET 11 SDK 和 CoreCLR 11.0.1。将 `$tool` 和 `$pack` 指向本地 windaot.dll 和锁定的 Android 运行时包。

~~~powershell
$p = 'evaluation/AndroidBcl/Threading'
$out = Join-Path $env:TEMP ('WindThreads-' + [guid]::NewGuid().ToString('N'))
py -3 -B "$p/upstream.py" --out "$out/main" --download
dotnet build "$p/Limits.cs" -c Release --artifacts-path "$out/obj" -o "$out/limits" -p:NuGetAudit=false
dotnet exec --fx-version 11.0.1 "$out/limits/Limits.dll"
$target = @('--platform', 'android', '--abi', 'x86_64', '--min-os', '24', '--runtime-pack', $pack)
dotnet $tool "$out/main/il/Threading.dll" @target --check --report "$out/check-main"
dotnet $tool "$out/limits/Limits.dll" @target --check --report "$out/check-limits"
~~~

[upstream.py](upstream.py) 只在给出 `--download` 时从 Microsoft 的 dotnet/runtime、NuGet 和 dotnet-eng 源获取输入。离线运行用 `--source <runtime 源码根目录> --packages <nupkg 目录>` 替换该参数。源文件须保留 LF。脚本校验锁定提交、全部七份源文件和 [BclTests pilot](../../BclTests/pilot.json) 的三份包摘要，在新目录生成入口，构建后限时 90 秒执行宿主测试。仅做五个本地检查可直接构建 [Threading.csproj](Threading.csproj)。

[锁定版 .NET 的 System.Threading 测试](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Threading/tests) 使用原始 xUnit 断言。适配方式如下。

- Barrier、CountdownEvent、ManualResetEventSlim、SemaphoreSlim 的四份取消测试保留全部方法，只移除用于发现测试的多线程条件属性。仅适用于支持多线程的目标。调用全部 9 个 Fact 和 SemaphoreSlim 的 2 个 InlineData 行。
- AsyncLocal、AutoResetEvent、ManualResetEvent 选取文件开头的 3、2、2 个无条件 Fact。保留原方法和源文件头，补上结束括号。
- 直接调用共 16 个 Fact 和 2 个数据行。脚本没有运行上游测试发现、完整项目或其他条件用例。
- [Program.cs](Program.cs) 另行检查 Monitor 的等待、唤醒、超时和线程静态变量，跨线程捕获和重抛同一异常，进程和线程身份的 P/Invoke，保留方法的反射调用和异常包装，以及动态代码能力标志。

`Threading.dll` 无参成功输出 `PASS Threading 23`，也可按生成的 `cases.txt` 传一个精确名称。单项成功为 `PASS Threading 1`，未知名称返回 2。可用 [AndroidLauncher](../../AndroidLauncher/README.md) 在安卓宿主逐项运行。部分上游 Wait 调用本身没有超时，建议为每个进程设置外部 90 秒期限，超时单独记录。不要只看退出码。

## 预期平台差异

独立文件 [Limits.cs](Limits.cs) 以无参运行。宿主应通过 4 项并输出 `PASS Limits`。Android AOT 运行时应通过 8 项，最后同样输出 `PASS Limits`。

| 范围 | 实现与限制 |
| --- | --- |
| EventWaitHandle | 对照 [.NET Unix 实现](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Threading/EventWaitHandle.Unix.cs)。先验证 mode，null 名称创建进程内事件并设置 createdNew。所有非 null 名称包括空串都应抛 PlatformNotSupportedException。涵盖派生构造、options 和 out 重载。 |
| Semaphore、Mutex | Android 锁定 CoreLib 通过 WaitSubsystem 管理句柄。探针核对无名信号量、与本地 AutoResetEvent 混合的 WaitAny 和 WaitAll，以及同进程内两个同名 Mutex 在不同线程上的互斥。命名 Semaphore 被 CoreLib 拒绝。Android 下 CreateNamedMutex_Locked 使用 s_namedObjects 字典，不能据此承诺跨进程互斥。 |
| 线程和计时 | [线程启动和等待](../../../runtime/core/dn2cpp_tasks.cpp) 使用 std::thread 和条件变量。Android 的 Thread.Priority 调度映射尚未实现，当前访问应抛 PlatformNotSupportedException。Stopwatch 通过 [System.Native](../../../runtime/core/platform/posix/dn2cpp_system_native.cpp) 的 CLOCK_MONOTONIC 获得时间。LowLevelMonitor 在支持 pthread_condattr_setclock 时优先选单调时钟，失败或 API 低于 21 时用实时钟。 |
| 信号和取消 | 四个 CPU 的 Android 锁定 CoreLib 中，PosixSignalRegistration.Register 直接抛 PlatformNotSupportedException。探针只验证拒绝，不发送信号。Bionic 的 sigaction 等接口仍然可用。托管的 CancellationToken 可独立工作。旧 ARM 低于 API 21 时，[信号掩码](../../../runtime/core/platform/posix/dn2cpp_posix_signals.h) 和 [GC 初始化](../../../runtime/core/dn2cpp_gc.cpp) 针对旧 sigset_t 使用 sigprocmask。 |
| 平台调用和反射 | Windows 宿主对照用 kernel32，Android 通过 libc 的 getpid 和 pthread_self 验证调用线程。反射只覆盖已明确保留的私有方法。Android AOT 的动态代码标志均为 false，动态建程序集应抛 PlatformNotSupportedException，宿主 CoreCLR 可以动态建程序集。 |

## SDK 与验证范围

[ndk.py](ndk.py) 用 r27d 的 llvm-nm 检查指定平台的 libc.so 导出表。可省略旧 NDK 参数。

~~~powershell
py -3 -B "$p/ndk.py" --ndk $ndk27 --legacy $ndk16
~~~

r16b 采样 API 14、19、21、26 的 ARM、x86、MIPS 及可用 64 位变体，共 18 行。r27d 采样 API 21、24、26、28、30、35 的 ARM、x86 两种位宽，共 24 行。本机 42 行均匹配。脚本内必需符号在每行均存在。pthread_condattr_setclock、pthread_getname_np、pthread_sigmask64 与 sigaction64、pthread_cond_clockwait 分别要求 API 21、26、28、30。Bionic 未提供 pthread_cancel 和 pthread_setcancelstate。参见 [Bionic 功能状态](https://android.googlesource.com/platform/bionic/+/master/docs/status.md) 和 [NDK 接口版本](https://developer.android.com/ndk/guides/using-newer-apis)。导出表不能证明目标进程的权限或实际运行结果。

本机 Windows x64 CoreCLR 11.0.1 通过主探针的 23 项和 Limits 宿主的 4 项。Android x64 API 24 对照分析中主探针无编译缺口，报告保留 xUnit/CoreLib 的五条反射警告及 Debugger.IsManagedDebuggerAttached 默认返回。接通 Android Unix 等待回调后 Limits 的静态分析通过，报告应包含 WaitSubsystem.DeleteHandle、UnixWaitResults.ThrowAbandoned 和 Wait 的多个重载。另用 Android x86 Mono 11.0.1 包导出 Limits 工程，确认生成的回调注册、句柄工厂及事件构造，NDK r27d 对 generated.cpp 的 API 24 语法检查通过。此处记录的是宿主和静态验证，设备结果需另记。
