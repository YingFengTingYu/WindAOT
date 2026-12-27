# Type 对象的运行时身份

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

微软 [Type.GetType()](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Private.CoreLib/src/System/Type.cs#L19-L21) 将实例调用转发给 [Object.GetType()](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/coreclr/System.Private.CoreLib/src/System/Object.CoreCLR.cs#L14-L21)。.NET 11.0.1 的 CoreLib 对应 IL 为 `ldarg.0`、`call System.Object::GetType()`、`ret`。WindAOT 在 [反射调用生成器](../../src/Dn2Cpp.Transpiler/MethodCompiler.EmitIntrinsic.Reflection.cs) 里为相同签名复用对象头读取及空引用检查。名称查找仍走原有的静态重载。

`typeof(int)` 这个对象的运行时类是 [System.RuntimeType](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Private.CoreLib/src/System/RuntimeType.cs#L14)，它继承 [TypeInfo](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Private.CoreLib/src/System/Reflection/TypeInfo.cs#L9)，再往上是 `System.Type`。[原生类型表](../../runtime/core/dn2cpp_typeinfo.cpp) 为三者保留独立的句柄。

[运行样例](Program.cs) 同时检查 `Type` 和 `object` 接收者、匿名对象、封闭泛型、空引用及字符串重载。对 [TypeDelegator](https://github.com/dotnet/runtime/blob/83d6db9706cf44e29cf650e0c08e571d9fe7a773/src/libraries/System.Private.CoreLib/src/System/Reflection/TypeDelegator.cs#L17) 及其派生类，读取结果必须是包装对象自己的运行时类。
