# DnHttp 异步读取取消

在仓库根目录用 .NET 11 运行。探针直接编译 [DnHttpBackend](../../../../internal/DnHttp/src/DnHttp/DnHttpBackend.cs) 和 [Http2StreamBackend](../../../../internal/DnHttp/src/DnHttp/Http2StreamBackend.cs)。[受控传输](Http2Native.cs) 代替 P/Invoke，不建立连接。

```powershell
$project = 'evaluation/WindowsApps/Network/HttpReadCancellation'
$out = Join-Path $env:TEMP ('WindHttpRead-' + [guid]::NewGuid().ToString('N'))
dotnet build $project -c Release --artifacts-path "$out/obj" -o "$out/bin" -p:NuGetAudit=false
dotnet "$out/bin/HttpReadCancellation.dll"
$LASTEXITCODE
```

每个取消用例先等读取线程进入传输层，再取消令牌。调用者收到带原令牌的取消异常后，立即重用整个数组并关闭流。此时测试才允许读取线程返回两个字节。它等到 `Http2Call.Exit` 释放句柄，确保偏移复制也已执行完，再核对数组。十秒超时只用于报告阻塞，操作顺序由事件确定。

在 Windows x64 上用同一个探针各运行十次。基点 `71c73705` 的数组和 `Memory<byte>` 入口在偏移 0、2 下均出现 `LATE WRITE`，每次退出码 4。修复后四项均为 `PASS`，每次退出码 0。对照时可将基点的两个 C# 源文件放入独立目录，用 `-p:Backend=该目录的绝对路径` 指定来源。

探针还检查预取消、零长度探测、带偏移的短读、传输错误、非数组内存的大块连续读取及 EOF 释放。可取消读取或非数组内存使用每次最多 64 KiB 的独立缓冲，调用者需要完整填充时可用 `ReadExactlyAsync`。Store 和 Phone 的 StreamSocket、UWP 的 Windows.Web.Http 和 WinHTTP、便携版 curl 共用这段托管逻辑。实际 Windows 传输另见 [HTTP 回环对照](../HttpBridge/README.md)。本探针没有验证应用包激活或原生网络行为。
