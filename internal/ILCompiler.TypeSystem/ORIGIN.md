# IL 读取器

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

本目录中的 `ILOpcode.cs`、`ILOpcodeHelper.cs` 和 `ILReader.cs` 来自 [.NET Runtime 的 ILC 类型系统](https://github.com/dotnet/runtime/tree/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/Common/TypeSystem/IL)。原文件按 Git 对象核验，保留 [MIT 许可证](../../src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt)。

[WindAOT.IL](../../src/WindAOT.IL/WindAOT.IL.csproj) 为读取器提供错误处理，将双字节操作码映射到 `System.Reflection.Metadata`，并维护后端支持范围。ILDiet 和转译器共用这份宿主程序集。
