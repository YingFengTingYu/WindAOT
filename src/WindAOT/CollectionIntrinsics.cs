using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class Compiler
{
    private static readonly string[] ArrayInterfaces =
    [
        "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.ICollection`1",
        "System.Collections.Generic.IList`1", "System.Collections.Generic.IReadOnlyCollection`1",
        "System.Collections.Generic.IReadOnlyList`1"
    ];

    internal MethodPlan SupportMethod(string typeName, TypeReference[] typeArgs, string name, params TypeReference[] methodArgs)
    {
        TypeReference owner = Support.GetType("WindAOT.Managed." + typeName)
            ?? throw new Diagnostic($"Missing managed support type {typeName}.");
        if (typeArgs.Length > 0)
        {
            var closed = new GenericInstanceType(owner);
            foreach (var arg in typeArgs) closed.GenericArguments.Add(arg);
            owner = closed;
        }
        var def = owner.Definition().Methods.Single(m => m.Name == name);
        return Request(def, new Binding(owner, methodArgs));
    }

    private void PrepareInterface(DispatchSite site)
    {
        if (site.Binding.Owner is not GenericInstanceType owner) return;
        string type = owner.ElementType.FullName;
        var item = owner.GenericArguments[0];
        string name = site.Method.Name;
        if (ArrayInterfaces.Contains(type))
            site.ArrayMethod = SupportMethod("ArrayView`1", [item], name);
        // Comparer<T>.Default has no managed subclass in the target. Only use
        // the intrinsic ordering after trying real overrides and delegate comparers.
        if (type is "System.Collections.Generic.IEqualityComparer`1" or "System.Collections.Generic.IComparer`1" or
            "System.Collections.Generic.Comparer`1")
        {
            var op = name switch { "Equals" => "eq", "GetHashCode" => "hash", "Compare" => "order", _ => null };
            if (op != null)
            {
                string body = ValueOp(op, item, "a0", op == "hash" ? null : "a1", "self->length == 1u");
                site.DefaultCode = $"return {body};";
            }
        }
    }
}

internal sealed partial class MethodEmitter
{
    private bool StaticInterface(MethodReference method, Binding env, TypeReference result, TypeReference[] p,
        Value[] args, TypeReference constraintType)
    {
        if (env.Owner.Namespace == "System.Numerics" && IsNumber(c.Category(constraintType)))
        {
            int n = args.Length;
            string X(int i = 0) => args[i].Name;
            if (n == 2 && method.Name is "op_Division" or "op_CheckedDivision" or "op_Modulus" or
                "op_Multiply" or "op_CheckedMultiply" or "op_CheckedSubtraction" &&
                result.Key() == constraintType.Key() && p[0].Key() == result.Key() && p[1].Key() == result.Key() &&
                c.SizeOf(result) >= 4)
            {
                // LINQ Average and user-defined generic math use static
                // interface calls even on primitive types. Share direct CIL
                // lowering so overflow, unsigned bits and FP remainders agree.
                bool fp = Floating(c.Category(result)), uns = !fp && !Signed(result);
                var op = method.Name switch
                {
                    "op_Multiply" => Code.Mul,
                    "op_CheckedMultiply" => fp ? Code.Mul : uns ? Code.Mul_Ovf_Un : Code.Mul_Ovf,
                    "op_CheckedSubtraction" => fp ? Code.Sub : uns ? Code.Sub_Ovf_Un : Code.Sub_Ovf,
                    "op_Modulus" => uns ? Code.Rem_Un : Code.Rem,
                    _ => uns ? Code.Div_Un : Code.Div
                };
                stack.AddRange(args);
                Binary(op);
                stack[^1] = stack[^1] with { Type = result };
                return true;
            }
            string? operation = method.Name switch
            {
                "op_GreaterThan" => $"{c.ValueOp("order", p[0], X(), X(1))} > 0",
                "op_LessThan" => $"{c.ValueOp("order", p[0], X(), X(1))} < 0",
                "op_Equality" => $"{X()} == {X(1)}",
                "op_Inequality" => $"{X()} != {X(1)}",
                "IsNaN" => Floating(c.Category(p[0])) ? $"std::isnan({X()})" : "false",
                "CreateChecked" when n == 1 && (Floating(c.Category(result)) || c.SizeOf(p[0]) <= c.SizeOf(result) && Signed(p[0]) == Signed(result)) => Widen(args[0], result, !Signed(p[0])),
                "get_Zero" or "get_AdditiveIdentity" => "0",
                "get_One" => "1",
                "op_Increment" => X() + " + 1u",
                "op_Decrement" => X() + " - 1u",
                "op_Addition" => X() + " + " + X(1),
                "op_Subtraction" => X() + " - " + X(1),
                "op_CheckedAddition" when Floating(c.Category(result)) => X() + " + " + X(1),
                "op_CheckedAddition" => $"checked_add({X()}, {X(1)}, {(Signed(result) ? "false" : "true")})",
                "CreateTruncating" when n == 1 => Widen(args[0], result, !Signed(p[0])),
                _ => null
            };
            if (operation != null)
            {
                Push(result, operation);
                Check();
                return true;
            }
        }
        if (!constraintType.Framework() || c.FrameworkIL(constraintType))
        {
            var binding = new Binding(constraintType, env.MethodArgs);
            var target = constraintType.Definition().Methods.FirstOrDefault(m => m.IsStatic && m.HasBody &&
                m.GenericParameters.Count == env.MethodArgs.Length && (m.Name == method.Name || m.Name.EndsWith("." + method.Name, StringComparison.Ordinal)) &&
                m.Parameters.Count == p.Length && m.Parameters.Select(x => binding.Bind(x.ParameterType).Key()).SequenceEqual(p.Select(t => t.Key())));
            if (target != null)
            {
                var fn = c.Request(target, binding);
                Push(result, $"{fn.Name}({string.Join(", ", args.Select((v, i) => As(v, p[i])))})");
                Check();
                return true;
            }
        }
        return false;
    }

    private bool CollectionIntrinsic(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self)
    {
        string type = env.Owner.GetElementType().FullName;
        string X(int i = 0) => a[i].Name;
        bool Return(string expr) { Push(result, expr); return true; }
        bool Algorithm(TypeReference item, string method, params string[] parameters)
        {
            var fn = c.SupportMethod("Algorithms`1", [item], method);
            Push(result, $"{fn.Name}({string.Join(", ", parameters)})");
            Check();
            return true;
        }
        if (type == "System.Array" && env.MethodArgs.Length == 1 && a.Length > 0 && p[0].IsArray &&
            name is "Sort" or "BinarySearch" or "IndexOf")
        {
            var item = env.MethodArgs[0];
            Guard($"!{X()}", "ArgumentNullException");
            string length = $"{X()}->length";
            if (name == "IndexOf")
                return Algorithm(item, "IndexOf", X(), As(a[1], item), a.Length > 2 ? X(2) : "0",
                    a.Length > 3 ? X(3) : a.Length > 2 ? length + " - " + X(2) : length);
            bool range = name == "Sort" ? p.Length >= 3 : p.Length >= 4;
            string start = range ? X(1) : "0", count = range ? X(2) : length;
            if (name == "BinarySearch")
                return Algorithm(item, "BinarySearch", X(), start, count, As(a[range ? 3 : 1], item),
                    p.Length == (range ? 5 : 3) ? X(a.Length - 1) : "nullptr");
            string comparer = p[^1].Name == "IComparer`1" ? X(a.Length - 1) : "nullptr";
            string comparison = p[^1].Name == "Comparison`1" ? X(a.Length - 1) : "nullptr";
            return Algorithm(item, "SortArray", X(), start, count, comparer, comparison);
        }
        if (type == "System.Array" && name == "CopyTo" && self is { } source && p.Length == 2)
        {
            Guard($"!{X()}", "ArgumentNullException");
            Guard($"{X(1)} > {X()}->length || {source.Name}->length > {X()}->length - {X(1)}", "ArgumentException");
            Guard($"{source.Name}->type != {X()}->type", "ArrayTypeMismatchException");
            Line($"if ({source.Name}->length) std::memmove(data({X()}) + size_t({X(1)}) * ({source.Name}->bytes / {source.Name}->length), data({source.Name}), {source.Name}->bytes);");
            return true;
        }
        if (type is "System.MemoryExtensions" or "System.Collections.Generic.ArraySortHelper`1" && name == "Sort" &&
            p[0] is GenericInstanceType span && Meta.Span(span))
        {
            string comparer = p[^1].Name == "IComparer`1" ? X(a.Length - 1) : "nullptr";
            string comparison = p[^1].Name == "Comparison`1" ? X(a.Length - 1) : "nullptr";
            return Algorithm(span.GenericArguments[0], "Sort", X(), comparer, comparison);
        }
        if (type == "System.MemoryExtensions" && name == "BinarySearch" && p.Length == 2 &&
            p[0] is GenericInstanceType search && p[1].Key() == search.GenericArguments[0].Key())
            return Algorithm(p[1], "SpanSearch", X(), As(a[1], p[1]));
        if (type == "System.SpanHelpers" && name == "Reverse" && p.Length == 2)
        {
            string width = c.SizeOf(env.MethodArgs[0]) + "u";
            Line($"reverse_span({Pointer(a[0])}, {X(1)}, {width});");
            return true;
        }
        if (type == "System.Buffer" && name == "BlockCopy" && a.Length == 5)
        {
            Guard($"!{X()} || !{X(2)}", "ArgumentNullException");
            Guard($"signed_bits({X(1)}) < 0 || signed_bits({X(3)}) < 0 || signed_bits({X(4)}) < 0", "ArgumentOutOfRangeException");
            Guard($"uint64_t({X(1)}) + {X(4)} > {X()}->bytes || uint64_t({X(3)}) + {X(4)} > {X(2)}->bytes", "ArgumentException");
            Line($"if ({X(4)}) std::memmove(data({X(2)}) + {X(3)}, data({X()}) + {X(1)}, {X(4)});");
            return true;
        }
        if (type == "System.Buffer" && name == "MemoryCopy")
        {
            Guard($"{X(3)} > {X(2)} || {X(3)} > SIZE_MAX", "ArgumentOutOfRangeException");
            Line($"if ({X(3)}) std::memmove({Pointer(a[1])}, {Pointer(a[0])}, size_t({X(3)}));");
            return true;
        }
        if (type == "System.GC" && name is "AllocateUninitializedArray" or "AllocateArray" && result is ArrayType array)
        {
            Guard($"signed_bits({X()}) < 0", "OverflowException");
            Return($"new_array({c.Describe(array).Name}, {X()}, {c.SizeOf(array.ElementType)}u)");
            Check();
            return true;
        }
        if (type == "System.Environment" && name == "get_CurrentManagedThreadId" && c.Windows)
            return Return("GetCurrentThreadId()");
        if (type == "System.Runtime.CompilerServices.Unsafe" && name is "IsAddressLessThan" or "IsAddressGreaterThan")
            return Return($"reinterpret_cast<uintptr_t>({Pointer(a[0])}) {(name == "IsAddressLessThan" ? "<" : ">")} reinterpret_cast<uintptr_t>({Pointer(a[1])})");
        if (type == "<PrivateImplementationDetails>" && name is "InlineArrayElementRef" or "InlineArrayElementRefReadOnly")
            return Return($"{Pointer(a[0])} + size_t({X(1)}) * {c.SizeOf(env.MethodArgs[1])}u");
        if (type == "System.Collections.Generic.NonRandomizedStringEqualityComparer")
        {
            // WindAOT's comparer has no alternate randomized representation.
            if (name == "GetStringComparer") return Return("nullptr");
            if (name == "GetRandomizedEqualityComparer") return Return(self!.Value.Name);
        }
        if (type == "System.Collections.Generic.IInternalStringEqualityComparer" && name == "GetUnderlyingEqualityComparer") return Return(X());
        if (type == "System.Runtime.CompilerServices.Unsafe" && name == "As" && p.Length == 1 && p[0].MetadataType == MetadataType.Object)
            return Return(X());
        if (type == "System.Buffers.ArrayPool`1" && env.Owner is GenericInstanceType pool)
        {
            if (name == "get_Shared") { Return(c.Shared(env.Owner)); Check(); return true; }
            if (name == "Rent")
            {
                var item = pool.GenericArguments[0];
                Guard($"signed_bits({X()}) < 0", "ArgumentOutOfRangeException");
                Return($"new_array({c.Describe(new ArrayType(item)).Name}, {X()}, {c.SizeOf(item)}u)");
                Check();
                return true;
            }
            if (name == "Return")
            {
                Guard($"!{X()}", "ArgumentNullException");
                if (a.Length == 2) Line($"if ({X(1)}) std::memset(data({X()}), 0, {X()}->bytes);");
                return true;
            }
        }
        if (type == "<PrivateImplementationDetails>" && name is "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan")
        {
            var dest = Temp(result);
            Line($"init_span(addr({dest.Name}), {Pointer(a[0])}, {X(1)});");
            stack.Add(dest);
            return true;
        }
        if (type == "System.Runtime.InteropServices.CollectionsMarshal" && c.Windows && name == "AsSpan" && p.Length == 1)
        {
            var list = c.Describe(p[0]);
            var dest = Temp(result, "{}");
            Line($"if ({X()}) init_span(addr({dest.Name}), data(load<Ref>(data({X()}) + {list.Fields["_items"].Offset})), load<uint32_t>(data({X()}) + {list.Fields["_size"].Offset}));");
            stack.Add(dest);
            return true;
        }
        if (name == "CreateTruncating" && p.Length == 1 && IsNumber(c.Category(result)) && IsNumber(c.Category(p[0])))
            return Return(Widen(a[0], result, !Signed(p[0])));
        return false;
    }
}
