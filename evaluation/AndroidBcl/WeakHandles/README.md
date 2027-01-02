# Android SslStream 的弱句柄回归

[WeakHandles.csproj](WeakHandles.csproj) 是一份无参的 `net11.0` 控制台探针。它直接复现锁定的 .NET 11 Android TLS 实现跨原生回调传递弱句柄的行为，无需证书、网络或 Java 宿主。

## 适用范围

版本 `ee358105` 的 [SafeDeleteSslContext 初始化](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Net.Security/src/System/Net/Security/Pal.Android/SafeDeleteSslContext.cs#L337-L341) 用 `GCHandle.Alloc(this, GCHandleType.Weak)` 并传出整数句柄。[读写和清理回调](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Net.Security/src/System/Net/Security/Pal.Android/SafeDeleteSslContext.cs#L90-L163) 用 `WeakGCHandle<T>.FromIntPtr` 读回和释放它。若目标错误地显示为已回收，写回调丢弃输出，读回调返回 `Error`，最终会表现为通用握手异常。

[官方 WeakGCHandle 源码](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Runtime/InteropServices/WeakGCHandle.T.cs#L68-L95) 明确限制与 `GCHandle` 交换整数表示。这里专门测试上述内部实现所依赖的行为。应用代码应配对使用同一种句柄 API，不应假定其他运行时支持这种转换。

[Program.cs](Program.cs) 覆盖普通弱引用与跟踪复活的弱引用、两端各自分配、读写、清空、重新指定目标和由另一端释放。每轮只释放一次。`GC.KeepAlive` 保证目标在检查期间仍有强引用，避免依赖保守式 GC 对失去强引用后回收时机的判断。完整握手与证书验证另见 [Security 的 TLS 探针](../Security/Tls.cs)。

## 复现

在仓库根目录用 PowerShell 7 执行，`$tool` 指向本地 `windaot.dll`，`$pack` 指向 Android 运行时包。

```powershell
$w = Join-Path $env:TEMP ("windaot-weak-" + [guid]::NewGuid())
dotnet build evaluation/AndroidBcl/WeakHandles/WeakHandles.csproj -c Release --artifacts-path "$w/build" -o "$w/il"
if ($LASTEXITCODE) { throw "Build failed" }
$app = "$w/il/WeakHandles.dll"
dotnet $app
dotnet $tool $app --platform windows --target x86 --invariant-globalization true -o "$w/win"
dotnet $tool $app --platform android --abi x86_64 --min-os 24 --runtime-pack $pack `
    --invariant-globalization true --android-project "$w/android"
```

使用含修复的[运行时源码](../../../runtime/core/dn2cpp_gc.cpp)重新构建原生目标，避免复用旧的 GC 对象文件。后续步骤见导出目录的 `BUILD.md` 和 [Android 工程说明](../../../docs/ANDROID.md)。成功打印 `WeakHandles PASS 36` 并返回 0。首次从未正确转发的外层槽读取时，会打印 `FAIL after 0 checks` 和 `typed read`，返回 1。

## 本地对照

* Windows x64 CoreCLR 11.0.1 通过 36 项。
* 用同一份 WindAOT Windows x64 导出和相同编译选项重建，原版首次读取返回 1，单独替换 GC 实现并重新链接后通过 36 项且退出码为 0。
* 官方 Android API 35 x86_64 模拟器中，[Tls](../Security/Tls.cs) 系统后端签名 APK 原版通过 PKCS#8 后握手失败。单独更新 GC 翻译单元，重链后重新检查 NDK r27d API 24 的 ELF 及随附 JNI 库，使用同一组夹具再次签名安装。TLS 1.2 握手、DER、双向收发与错误 DNS 名拒绝等 6 项全部通过，Main 返回 0。Mbed TLS 后端在原版就通过同一组检查。
* 独立原生单元测试用 MSVC v143 将 `dn2cpp_gc.cpp` 与仓库的 Unity BDW GC 链接，在 x86 和 x64 上都复现旧版首次读取失败。修复后两者均通过双向读写、比较交换、槽位复用和独立工作线程退出后的实际回收检查。上游 BDW GC 也通过了 x64 对照。该测试只链接 GC 所需的组件，对与本例无关的外部入口使用调用即终止的桩。
* Android NDK r27d、API 24 下，启用 `DN2CPP_JAVA_MARSHAL` 的 GC 翻译单元在 x86、x86_64、armeabi-v7a、arm64-v8a 上均已交叉编译，x86_64 另检查了未启用 Java 桥接的编译。这些编译和主机对照不计入 Android 设备执行。
