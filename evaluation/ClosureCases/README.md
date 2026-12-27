# 可达性差分样例

WindAOT 基于 [dn2cpp](https://github.com/takuma-komatsu/dn2cpp) 开发，仅为适配更老的平台。

```sh
dotnet build evaluation/ClosureCases -c Release
dotnet evaluation/ClosureCases/bin/Release/net11.0/ClosureCases.dll
```

给两端传入同一次构建的 DLL。记录 SHA-256、MVID、目标框架、裁剪配置和反射根。样例没有额外的保留描述文件。正常退出码为 0，标准输出为三行。

```text
generic virtual dispatch
variance and overloads
listing, invocation and type lookup
```

## 逻辑需求

| 入口 | 应有的语义 |
| --- | --- |
| `Program.Main`、`Walk`、`Transfer` | 入口依次检查分派、重载与反射。各步的值必须正确。 |
| `Visitor.Visit<T>` | 抽象槽位。每次 `Walk` 调用的实参类型依次为 `int`、`string`、`object`、`int`。最后一次复用第一个方法实例。 |
| `Family<TOwner>.Inner<TSlot>.Visit<T>` | 四个接收者都参与分派。构造时传入偏移量 1 至 4，四次 `Walk` 结果依次为 9、13、17、21。 |
| `TextSource.Read`、`AnySink.Measure` | 经 `ISource<string>` 到 `ISource<object>` 的协变和 `ISink<object>` 到 `ISink<string>` 的逆变选中实现，得到 3。 |
| `Samples.Echo<T>`、`Samples.Select` | 两次 `Echo<int>` 和一次 `Echo<string>`。应区分 `Select(int)` 与 `Select(string)`。 |
| `Catalog.Listed(int)` | 通过 `GetMethods` 枚举到唯一的公开静态声明并核对名称。样例不会调用该方法。 |
| `Service.InvokeOnly()` | 只通过 `GetMethod` 与 `Invoke` 进入。真实调用必须返回 73。 |
| `NameOnly` | 只从程序集限定字符串解析到类型并读取名称。没有实例化或成员查询。 |

嵌套类型的元数据名为 ``ClosureCases.Family`1+Inner`1``。类型实参的次序是 `TOwner` 和 `TSlot`。实际组合为 `(string, byte)`、`(Tag, byte)`、`(int, byte)`、`(int, long)`。它们与三个不同的 `Visit<T>` 实参形成 12 个逻辑调用目标，共执行 16 次。按引用类型规范化后，前两个接收者可以共享，`string` 和 `object` 方法实参也可以共享。这给出 6 种规范组合。后端还可能折叠代码、生成适配器或内联。不要用机器码符号数量代替逻辑目标数量。

## 负例与限制

- 在没有额外反射根的前提下，`Samples.Select(long)`、`NameOnly` 的构造器与 `Unused`、`Dormant` 的构造器与 `Visit<T>`、`Unreachable.Never` 均不应有由应用调用产生的执行需求。`Dormant` 虽符合虚槽位，但没有接收者。`Unreachable` 整个类型都未被引用。发现额外保留时，应查看依赖链及保留策略。
- 输入 PE 中存在声明，或前端创建了类型模型，均不能说明有实际代码体。抽象槽位与接口声明无需独立代码体。`Tag` 仅作为类型实参，不要求执行其构造器。
- `Catalog.Listed` 必须可枚举。反射策略也可能保留其可调用体。不能要求它从所有方法集合中消失。`Service.InvokeOnly` 必须可调用，表项与执行结果要一起核对。
- 类型名、重载、封闭泛型实例和共享体应分层比较。不要只按缩写显示名、方法名或调试符号去重。
