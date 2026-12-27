# IL 读取器与类型分支分析

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

本目录中的 `ILOpcode.cs`、`ILOpcodeHelper.cs` 和 `ILReader.cs` 来自 [.NET Runtime 的 ILC 类型系统](https://github.com/dotnet/runtime/tree/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/Common/TypeSystem/IL)。原文件按 Git 对象核验，保留 [MIT 许可证](../../src/WindAOT/notices/DOTNET-FOUNDATION-LICENSE.txt)。

[WindAOT.IL](../../src/WindAOT.IL/WindAOT.IL.csproj) 为读取器提供错误处理，将双字节操作码映射到 `System.Reflection.Metadata`，并维护后端支持范围。ILDiet 和转译器共用这份宿主程序集。

## 分支分析

[TypeEqualityPatternAnalyzer.cs](IL/TypeEqualityPatternAnalyzer.cs) 改编自微软 [ILC 类型相等性分析器](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/IL/TypeEqualityPatternAnalyzer.cs)，原始 Git 对象为 `436a8a746ff61384dab9a4c9528fad9c12ff3d37`。保留原有状态转换和局部变量读写匹配，将 `MethodIL` 和 `MethodDesc` 查询替换为宿主的元数据分类回调。原文件的许可声明和上述 MIT 许可证同样适用。

[TypeBranch](../../src/WindAOT.IL/TypeBranch.cs) 参考 [SubstitutedILProvider](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/SubstitutedILProvider.cs#L975-L1041) 识别 `IsValueType`、`IsEnum` 和双类型令牌比较。扫描器按封闭泛型上下文判定条件。枚举与底层整数共享存储时，不能据此推断枚举身份。经局部变量传递的结果保留赋值，以便后续读取。

[BranchLiveness](../../src/Dn2Cpp.Transpiler/BranchLiveness.cs) 参考 [ILImporter.Scanner](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/IL/ILImporter.Scanner.cs#L260-L289)，从受保护区的入口标记异常处理和筛选路径。若需要删除整个受保护区或改写异常处理程序，仍保留完整方法。[TypeGuards](../../evaluation/TypeGuards/Program.cs) 覆盖局部变量重读、分支合流、泛型枚举、异常筛选和 `finally` 执行。
