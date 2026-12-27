# Type 参数的反射依赖

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

[ReflectionSummary](../../src/WindAOT.IL/Reflection/ReflectionSummary.cs) 分开记录值的身份和诊断来源。传入 `Type` 参数的类型可以沿直接赋值、局部变量和分支合流继续流动。取地址、更换参数值、从另一个对象取运行时类型等操作不能凭同一处告警来源推断类型相同。

[TypeParameterFlow](../../src/WindAOT.IL/Reflection/TypeParameterFlow.cs) 将形参和调用方连接。只有已到达的代码可以贡献成员需求。声明的 `DynamicallyAccessedMembers` 参数、字段和返回值要求反向传播到已知实参。同一套逻辑还处理经 CoreLib 身份验证的 `Type.GetInterfaces()` 和单参数 `Activator.CreateInstance(Type)`。前者保留接口身份，后者只请求公开的无参构造函数。

设计参考微软 ILC 的 [FlowAnnotations](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/FlowAnnotations.cs#L972-L993)、[TrimAnalysisAssignmentPattern](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/TrimAnalysisAssignmentPattern.cs#L18-L75) 和 [TrimAnalysisPatternStore](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/TrimAnalysisPatternStore.cs#L35-L55)。WindAOT 对编译期可确定的直接调用补充跨方法传播。ILDiet 使用原始定义和泛型绑定，转译器按封闭方法和实参所在调用方的上下文求值。调用和需求可以按任意顺序到达，掩码只会扩大，循环调用会收敛。

未解析的虚分派仍遵守声明上的约定。未知来源不会因为另一个调用方恰好传来常量而获得保证。保留逻辑也不假定名称查找一定会执行成员。报告仍列出未能证明的反射操作。

[示例程序](Program.cs) 覆盖递归转发、分支合流、封闭泛型静态字段、标注字段与返回值、无参构造、接口查询和动态依赖。传入一个命令行参数可交换两个分支的顺序。两个或更多参数保留给静态分析的负例，包含无法证明的运行时选择。
