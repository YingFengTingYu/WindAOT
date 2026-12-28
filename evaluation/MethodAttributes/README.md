# 反射方法的自定义特性

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

[微软 ILC 的 MethodMetadataNode](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/MethodMetadataNode.cs#L120-L130) 为可反射的方法登记特性依赖。[CustomAttributeBasedDependencyAlgorithm](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/CustomAttributeBasedDependencyAlgorithm.cs#L102-L140) 在相应的元数据 API 可达且特性可以生成时，连接特性类型、构造器及实参依赖。

WindAOT 分开处理元数据和实例化。仅声明 `DynamicallyAccessedMembers(PublicMethods)` 会保留提供特性的方法，`--reflection-root` 可以保留反射表。调用 `GetCustomAttributes` 时还需要为匹配的特性保留构造器及命名属性的赋值方法。`IsDefined` 和 `GetCustomAttributesData` 可以只读元数据。

[依赖分析](../../src/Dn2Cpp.Transpiler/Compilation.ReflectionTargets.cs) 处理从带有充分成员声明的 `Type` 形参经 `GetMethod` 得到的提供者。它通过[参数流](../../src/WindAOT.IL/Reflection/TypeParameterFlow.cs) 找到静态可确定的实参，在各自原始泛型上下文里解析类型，沿用查找的名称、签名、可见性、特性过滤与继承规则。无法确认的其他调用路径继续报告诊断。

直接读取 `Type` 形参或其 `GetGenericTypeDefinition()` 的特性时，ILDiet 和后端也沿用这条参数流。样例把 `typeof(T)` 经辅助方法传给读取点，验证普通类型和泛型定义的构造参数及命名属性。`CheckWind.ps1` 同时检查不匹配的特性、未使用的构造重载以及只由 `IsDefined` 查询的特性，确保这些读取没有引入多余的构造函数。

[回归样例](Program.cs) 覆盖递归转发、两种封闭泛型、继承的特性及其命名属性、不同的构造重载、隐藏成员、不可继承的行和仅查询元数据的特性。默认运行的输出应与 .NET 一致。带参数的入口用于静态分析无法确定的提供者。
