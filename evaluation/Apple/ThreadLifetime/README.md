# Darwin 线程的退出与回收

[托管测试](Program.cs)覆盖两个并发等待者、超时、重复等待、拒绝重新启动、停止后的优先级访问，以及 GC 前后对同一批线程的访问。可以在 Mac 上用 `dotnet run --project evaluation/Apple/ThreadLifetime -c Release` 对照托管行为。

构建时传入 `-p:NativeExit=true` 并在 WindAOT 导出时添加 `--apple-native evaluation/Apple/ThreadLifetime/NativeExit.c`，再测一个原生退出场景。[原生辅助代码](NativeExit.c)用 pthread 的线程局部存储析构函数延迟退出，最长等待 30 秒。托管工作已结束后，两个并发的 `Join()` 必须等到析构完成。另一个调用方的 `Join(0)` 和 `Join(20)` 应在这段时间内返回 false。

## 计数验证

在 macOS arm64 上，从仓库根目录运行。将 `tool` 设为本次构建的 WindAOT，`minimal` 指向包含 osx-arm64 的外部运行时包。使用内置完整包时，改传 `--pack "$pack"`。

```sh
CMAKE_BUILD_PARALLEL_LEVEL=2 python3 -B evaluation/Apple/ThreadLifetime/check_lifetime.py \
  --tool "$tool" --external "$minimal" --repeat 5
```

[脚本](check_lifetime.py)在临时目录的独立源码导出中插入计数，拒绝符号链接和硬链接。每种 GC 启动指定次数的独立进程。在同一进程中，退出测试有 3 个线程，12 轮并发等待共 36 个，随后 3 批各 256 个。每批先等待 128 个，另外 128 个中有一半在 GC 后才等待，最后 64 个从未调用 `Join`。

每次需要登记 807 个信号，完成 615 次原生等待。测试用 BDWGC 弱标记核对仍然可达的信号，无需保存信号指针。已不可达的信号必须全部析构，未等待的线程在信号终结时需要分离原生句柄。允许进程收尾时最多 3 个信号仍有标记，任意分离错误都计为失败。此处没有强制终结可达对象。

结果与边界见 [Apple BCL 矩阵](../../../docs/APPLE-BCL.md#线程事件和同步)。编译和链接 iOS 4 或 iOS 7 目标不能证明调用在旧设备上成功。
