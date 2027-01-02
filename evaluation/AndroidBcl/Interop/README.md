# Android 原生库和进程身份

这两个独立的 .NET 11 单文件探针不加载第三方库、不访问外部服务，也不输出账号、UID、目录或库地址。请在干净的工作目录中运行。Windows 宿主是 CoreCLR 对照。Android 分支需要现有应用或 [AndroidLauncher](../../AndroidLauncher/README.md) 运行导出库。

~~~powershell
$p = 'evaluation/AndroidBcl/Interop'
$out = Join-Path $env:TEMP ('WindInterop-' + [guid]::NewGuid().ToString('N'))
foreach ($name in 'Interop','Identity') {
    dotnet build "$p/$name.cs" -c Release --artifacts-path "$out/$name-obj" -o "$out/$name" -p:NuGetAudit=false
    $il = "$out/$name/$name.dll"
    dotnet exec --fx-version 11.0.1 $il
    dotnet $tool $il --runtime-pack $pack --platform android --abi x86_64 --min-os 24 --check --report "$out/$name-report"
}
py -3 -B "$p/check.py" --ndk $ndk27 --legacy $ndk16 --interop "$out/Interop-report" --identity "$out/Identity-report"
~~~

将 `$tool`、`$pack` 指向 windaot.dll 和锁定 Android 源码包。检查脚本需要 Python 3.11+ 和 NDK r27d，可省略 r16b 和两个报告参数。脚本从同级 Threading/ndk.py 读取 ABI 名，检查动态解析清单及公开库导出。应用直接导入、ELF 符号版本和随包 PAL 由[独立检查](../README.md)覆盖。

## 加载和错误

[Interop.cs](Interop.cs) 每次使用一个新进程，无参运行。五项全过时末尾输出 `PASS Interop`。

- Names 核对 Android libc、libc.so 和按程序集加载的 c、c.so、libc、libc.so，另通过短名称 log 找到公开的 __android_log_write 符号，不调用它。带相对目录的 ./libc 不应变成系统别名。Windows 对照使用 kernel32。
- Failure 核对缺失模块与导出，Try 方法清零，Load 和 GetExport 抛出各自的异常，空参数检查保留参数名。
- ImportErrors 对不存在的库、已知库中不存在的符号各调用两次，检查 DllNotFoundException 和 EntryPointNotFoundException。
- LastError 先写入哨兵值，再验证一次失败和一次成功后的缓存值。Android 使用 access 检查当前目录和一个固定的不存在文件名。
- Resolver 只为当前程序集注册一次。重复注册应抛 InvalidOperationException。显式 NativeLibrary.TryLoad 不走这个委托，P/Invoke 的测试别名必须经过它并返回当前进程 ID。委托返回的系统库引用供已缓存的导入使用。

精确路径和名称搜索的入口见 [加载实现](../../../runtime/core/dn2cpp_marshal.cpp)、[Unix 名称顺序](../../../runtime/core/platform/posix/dn2cpp_library_names.h) 和 [锁定版 NativeLibrary](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/NativeLibrary.cs)。仓库 [UnixLibrary](../../UnixLibrary/Program.cs) 验证逻辑名称 libc，[variations.cpp](../../UnixLibrary/variations.cpp) 可独立编译执行，核对精确路径、扩展名和程序集目录的搜索顺序。[AndroidBionic](../../AndroidBionic/README.md) 另有动态模块、回调及按值结构体测试。Android 公开库可参考 [NDK 原生 API](https://developer.android.com/ndk/guides/stable_apis)。应用还受[动态链接器命名空间](https://developer.android.com/about/versions/nougat/android-7.0-changes#ndk)限制，导出表通过不代表能加载私有系统库。

## 文件和身份

[Identity.cs](Identity.cs) 在普通应用或 shell 身份下执行。Android 默认在当前目录创建临时文件，可传唯一参数指定已有的可写私有目录。需要支持 Unix 模式位的文件系统，避免使用模拟外部存储。按名字运行本探针不会授予权限。

- Account 对照真实和有效 UID/GID，检查 getgroups 计数，将 Bionic getpwuid 的当前进程账号与 Environment.UserName 对照。允许两者同时找不到名字。只读 passwd 结构的两个指针和其后的 uid_t 这段公共前缀，避免依赖 32 位和 64 位不同的后续字段。Windows 仅核对进程 ID 和系统返回的账号是否为空。
- Mode 用 CreateNew 创建唯一的空文件。Android 限制创建权限，随后通过 SafeFileHandle、路径交替设置和读取用户只读、用户读写模式。两端都核对内容并删除本次创建的文件。此前的[目录访问拒绝与链接测试](../Storage/Symlink/README.md)另外覆盖目录权限。

完成应输出 `PASS Identity`。shell 运行和应用私有目录运行要分开记录。

## 本次验证

Windows CoreCLR 11.0.1 运行两份宿主探针全部通过，MSVC x64 运行 variations.cpp 通过。Android x64 API 24 静态分析分别为 1337 和 1727 个方法，均无编译缺口。报告匹配 5 条和 6 条延迟解析导入，以及按路径和句柄改模式、读取有效 UID 和 getpwuid_r 的直接 PAL 调用。r27d 在四种 ABI 的 API 21、24、35，r16b 在 ARM、MIPS、x86 的 API 14 和三种 64 位变体的 API 21，共核对 54 张库导出表。设备端结果需单独验证。

## 设备对照

官方 API 35 x86_64 模拟器使用 r27d API 24 的原生库和 16 KiB 对齐的启动器。两个 ELF 均检查强导入后再运行。Interop 的 Names、Failure、ImportErrors、LastError 和 Resolver 都通过。Identity 的 Account 和 Mode 分别通过 adb shell 与独立的签名控制台 APK，退出码均为 0。两次运行的身份不同，未记录具体账号或编号。结果不覆盖其他应用的数据目录或 Android 共享存储。
