# 来源

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

此目录的编译器依赖分析框架来自 [.NET Runtime 提交 83d6db97](https://github.com/dotnet/runtime/tree/83d6db9706cf44e29cf650e0c08e571d9fe7a773)，使用 [MIT 许可证](LICENSE.TXT)。

- [16 个框架源文件](https://github.com/dotnet/runtime/tree/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.DependencyAnalysisFramework)
- [6 个排序源文件](https://github.com/dotnet/runtime/tree/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/Common/Sorting)，按上游工程的引用放在本目录的 `Sorting` 中

本地工程文件使用 .NET 11 SDK 独立构建。框架只在转换机上运行，许可证也包含在工具包的 `notices/DOTNET-FOUNDATION-LICENSE.txt` 中。

引入时的 22 个源文件与上游 Git 对象一致。集成时将 `DependencyAnalyzer` 声明为 `partial`，在 [DependencyAnalyzer.Incremental.cs](DependencyAnalyzer.Incremental.cs) 中加入 `ProcessPendingNodes`。它允许扫描、泛型规划和 C++ 生成阶段先后向同一张图补充已知依赖，不提前冻结标记结果。需要延迟计算静态依赖的节点仍走上游的 `ComputeMarkedNodes` 入口。
