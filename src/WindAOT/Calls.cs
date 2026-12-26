using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    // Audit only. Preserve the declared result type after an unsupported call so independent
    // diagnostics can be collected. This path is never used to emit a program.
    private void CheckCall(MethodReference call, Code op)
    {
        int consumed = call.Parameters.Count + (call.HasThis && op != Code.Newobj ? 1 : 0);
        int depth = stack.Count - consumed;
        if (depth < 0) throw new Diagnostic("Not enough call arguments.");
        try { Call(call, op); }
        catch (Exception ex) when (ex is Diagnostic or AssemblyResolutionException or ResolutionException or OverflowException)
        {
            c.Issue(plan.Display + $" IL_{current.Offset:x4}", ex.Message);
            if (stack.Count < depth) throw;
            stack.RemoveRange(depth, stack.Count - depth);
            var env = plan.Context.For(call);
            var result = op == Code.Newobj ? env.Owner : env.Bind(call.ReturnType);
            if (result.MetadataType != MetadataType.Void) stack.Add(new Value(result, "audit"));
        }
    }

    private void CreateDelegate(TypeReference owner, Value receiver, int function)
    {
        c.BindDelegate(owner, function);
        var l = c.Describe(owner);
        var d = Temp(owner, $"allocate({l.Name}, {l.Size})");
        Check();
        Line($"store<Ref>(data({d.Name}), {receiver.Name});");
        Line($"store<uint32_t>(data({d.Name}) + sizeof(Ref), {function}u);");
        stack.Add(d);
    }

    private void Call(MethodReference call, Code op)
    {
        var binding = plan.Context.For(call);
        var result = binding.Bind(call.ReturnType);
        var p = call.Parameters.Select(x => binding.Bind(x.ParameterType)).ToArray();
        var args = Pop(p.Length);
        bool create = op == Code.Newobj;
        Value? receiver = call.HasThis && !create ? Pop() : null;
        var owner = binding.Owner;
        if (owner is ArrayType { IsVector: false } array)
        {
            Rectangular(call.Name, array, receiver, args);
            return;
        }
        if (constraint != null && receiver == null && StaticInterface(call, binding, result, p, args, constraint)) return;
        if (constraint != null && receiver is { } address)
        {
            if (c.Windows && owner.Definition().IsInterface && c.Replacement(constraint) is { } replacementType)
                constraint = replacementType;
            if ((Meta.ListIterator(constraint) || constraint.GetElementType().FullName == "System.Collections.Generic.Dictionary`2/Enumerator")
                && owner.FullName == "System.IDisposable" && call.Name == "Dispose")
            {
                c.Intrinsic(call);
                return;
            }
            if (c.Category(constraint) == Kind.Value || IsNumber(c.Category(constraint)))
            {
                if (owner.FullName == "System.Object" && call.Name == "Equals" && p.Length == 1)
                {
                    ConstrainedEquals(constraint, address, args[0]);
                    return;
                }
                if (owner.FullName == "System.Object" && call.Name == "GetHashCode")
                {
                    Push(result, c.ValueOp("hash", constraint, $"load<{c.Storage(constraint)}>({Pointer(address)})"));
                    Check();
                    return;
                }
                if (owner.GetElementType().FullName.StartsWith("System.IEquatable", StringComparison.Ordinal) && call.Name == "Equals")
                {
                    Push(result, c.ValueOp("eq", constraint, $"load<{c.Storage(constraint)}>({Pointer(address)})", args[0].Name));
                    Check();
                    return;
                }
            }
            if (c.Category(constraint) == Kind.Reference)
                receiver = Temp(constraint, $"load<Ref>({Pointer(address)})");
            else if (!owner.Framework() || (!constraint.Framework() || c.FrameworkIL(constraint)) && owner.Definition().IsInterface)
            {
                var resolved = c.ResolveVirtual(constraint, call, binding);
                var operands = new List<string> { Pointer(address) };
                operands.AddRange(args.Select((v, k) => As(v, p[k])));
                Push(result, $"{resolved.Name}({string.Join(", ", operands)})");
                Check();
                return;
            }
            else if (owner.FullName == "System.Object" && call.Name == "ToString")
            {
                if (c.Windows)
                {
                    var value = Temp(constraint, c.ReadValue(constraint, $"load<{c.Storage(constraint)}>({Pointer(address)})"));
                    if (Text(constraint, value.Name, "nullptr") is { } text)
                    {
                        Push(result, text);
                        Check();
                        return;
                    }
                }
                owner = constraint;
                binding = new Binding(owner);
            }
            else throw new Diagnostic($"Unsupported constrained call {call.FullName} on {constraint}.");
        }
        if (op == Code.Callvirt && receiver is { } thisArg) NotNull(thisArg);
        if (Meta.Delegate(owner))
        {
            if (create && args.Length == 2 && args[1].Token == "function")
            {
                CreateDelegate(owner, args[0], int.Parse(args[1].Name));
                return;
            }
            if (call.Name == "Invoke" && receiver is { } dSelf)
            {
                string symbol = c.DelegateInvoke(call, binding);
                var operands = args.Select((v, k) => As(v, p[k])).Prepend(dSelf.Name);
                Push(result, $"{symbol}({string.Join(", ", operands)})");
                Check();
                return;
            }
            throw new Diagnostic($"Unsupported delegate operation {call.FullName}.");
        }
        if (c.Windows && owner.FullName == "WindAOT.Managed.Files" && call.Name == "NativePath" && owner.Definition().Module == c.Support)
        {
            Push(result, $"native_file_path({args[0].Name})");
            Check();
            return;
        }
        if (c.Windows && owner.FullName == "WindAOT.Managed.BackgroundWorker" && call.Name == "ResetThread" &&
            owner.Definition().Module == c.Support)
        {
            Line("reset_pool_worker();");
            return;
        }
        if (c.Windows && owner.FullName == "WindAOT.Managed.SocketHandle" && call.Name != ".ctor" && receiver is { } socket)
        {
            SocketOperation(call.Name, result, args, socket);
            return;
        }
        if (c.Windows && owner.FullName == "WindAOT.Managed.JsonOutput" && call.Name == "Write" &&
            owner.Definition().Module == c.Support && receiver is { } writer)
        {
            JsonWrite(writer, binding.MethodArgs[0], args[0]);
            return;
        }
        if (c.Windows && owner.FullName == "WindAOT.Managed.XmlSource" && call.Name == "Tokenize")
        {
            var failure = c.Support.GetTypeReferences().First(t => t.FullName == "System.Xml.XmlException");
            Push(result, $"xml_events({string.Join(", ", args.Select(x => x.Name))}, {c.Describe(result).Name}, {c.Describe(failure).Name})");
            Check();
            return;
        }
        MethodDefinition? replacement = null;
        if (c.Replacement(owner) is { } mapped)
        {
            replacement = c.ReplacementMethod(mapped, call.Name, p, result, binding.MethodArgs);
            owner = mapped;
            binding = new Binding(owner, binding.MethodArgs);
        }
        if (op == Code.Callvirt && receiver is { } selfInterface && owner.Framework() &&
            (owner.FullName == "System.IDisposable" ||
             owner.GetElementType().FullName is "System.Collections.Generic.IEqualityComparer`1" or "System.Collections.Generic.IComparer`1" ||
             c.Windows && call.Name == "Compare" && owner.GetElementType().FullName == "System.Collections.Generic.Comparer`1" ||
             c.Windows && owner.FullName == "System.Threading.SynchronizationContext" && call.Name == "Post" || c.Windows &&
                (owner.Namespace.StartsWith("System.Collections", StringComparison.Ordinal) ||
                 owner.Namespace == "System.Linq") && owner.Name.StartsWith('I') && owner.Definition().IsInterface))
        {
            string symbol = c.Virtual(call, binding);
            var operands = args.Select((v, k) => As(v, p[k])).Prepend(selfInterface.Name);
            Push(result, $"{symbol}({string.Join(", ", operands)})");
            Check();
            return;
        }
        if (owner.Framework())
        {
            if (Intrinsic(call.Name, binding, result, p, args, receiver, create))
            {
                c.Intrinsic(call);
                return;
            }
            if (!c.FrameworkBody(owner, call.Name)) throw new Diagnostic($"Unsupported framework call '{call.FullName}'.");
        }
        MethodDefinition def = replacement ?? call.Definition();
        if (KeyIntrinsic(def, owner, args)) return;
        if (def.IsPInvokeImpl)
        {
            if (c.Windows && def.PInvokeInfo.Module.Name != "__Internal") WindowsImport(def, args);
            else ImportCall(def, args);
            return;
        }
        if (op == Code.Callvirt && def.IsVirtual && !def.IsFinal && !def.DeclaringType.IsSealed)
        {
            string symbol = c.Virtual(call, binding);
            var operands = args.Select((v, k) => As(v, p[k])).Prepend(receiver!.Value.Name);
            Push(result, $"{symbol}({string.Join(", ", operands)})");
            Check();
            return;
        }
        MethodPlan target = c.Request(def, binding);
        List<string> arguments = [];
        Value constructed = default;
        if (create)
        {
            if (!def.DeclaringType.IsBeforeFieldInit) Init(owner);
            var layout = c.Describe(owner);
            if (c.Category(owner) == Kind.Value)
            {
                constructed = Temp(owner);
                Line($"{constructed.Name} = {{}};");
                arguments.Add($"addr({constructed.Name})");
            }
            else
            {
                c.Constructed(owner);
                constructed = Temp(owner, $"allocate({layout.Name}, {layout.Size}u)");
                Check();
                arguments.Add(constructed.Name);
            }
        }
        else if (receiver is { } self) arguments.Add(As(self, target.Arguments[0]));
        arguments.AddRange(args.Select((v, k) => As(v, p[k])));
        string invocation = $"{target.Name}({string.Join(", ", arguments)})";
        // A direct call can carry a null receiver. Only specialize a proven
        // non-null instance (newobj, checked callvirt, or a frame address).
        bool safeReceiver = create || !def.HasThis || receiver is { } instance && (op == Code.Callvirt || instance.NonNull);
        if (safeReceiver && c.InlineLeaf(target, args))
            LeafCall(result, invocation);
        else if (c.TryValuePath(target))
            CallValuePath(result, target.Name, arguments);
        else
        {
            Push(result, invocation);
            Check();
        }
        if (create) stack.Add(constructed);
    }

    private bool Intrinsic(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName;
        string receiver = self?.Name ?? "";
        string Args() => string.Join(", ", a.Select(x => x.Name));
        string X(int index = 0) => a[index].Name;
        bool Simple(string expr)
        {
            Push(result, expr);
            return true;
        }
        bool Alloc(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }

        if (owner == "System.Runtime.CompilerServices.DefaultInterpolatedStringHandler")
        {
            if (create)
            {
                var handler = Temp(env.Owner);
                stack.Add(handler);
                receiver = $"addr({handler.Name})";
            }
            return Interpolation(name, result, p, a, receiver);
        }
        if (c.Windows && KnownMethod(name, env.Owner, result, p, a, self)) return true;
        if (ValueIntrinsic(name, env, result, p, a, self, create)) return true;
        if (c.Windows && NetworkOperation(name, env, result, p, a, self, create)) return true;
        if (c.Windows && DesktopPatterns(name, env, result, p, a, self)) return true;
        if (c.Windows && HashOperation(name, env, result, p, a, self, create)) return true;
        if (c.Windows && PlatformOperation(name, env, result, p, a, self, create)) return true;
        if (c.Windows && JsonOperation(name, env, result, p, a, self, create)) return true;
        if (c.Windows && DesktopFiles(name, env, result, p, a, self, create)) return true;
        if (c.Windows && DesktopHandles(name, env, result, p, a, self, create)) return true;
        if (c.Windows && DesktopNative(name, env, result, p, a, self, create)) return true;
        if (c.Windows && DesktopPaths(name, env, result, p, a, self, create)) return true;
        if (c.Windows && DesktopStrings(name, env, result, p, a, self, create)) return true;
        if (owner == "System.MemoryExtensions" && SpanSearch(name, env, result, p, a)) return true;
        if (c.Windows && DesktopScalars(name, env, result, p, a, self)) return true;
        if (c.Windows && ThreadIntrinsic(name, env, result, p, a, self, create)) return true;
        if (CollectionIntrinsic(name, env, result, p, a, self)) return true;
        if (ProcessorIntrinsic(name, env, result, p, a)) return true;
        if (ThrowHelper(owner, name)) return true;
        if (!c.FrameworkIL(env.Owner) && ListIntrinsic(name, env.Owner, result, p, a, self, create)) return true;
        if (MathIntrinsic(owner, name, result, p, a)) return true;
        if (BufferIntrinsic(name, env, result, p, a, self, create)) return true;
        if (owner == "System.ArgumentOutOfRangeException" && name == "ThrowIfLessThan" && p.Length >= 2)
        {
            Guard(c.ValueOp("order", p[0], X(), X(1)) + " < 0", "ArgumentOutOfRangeException");
            return true;
        }
        if (owner == "System.ArgumentNullException" && name == "ThrowIfNull" && p.Length is 1 or 2)
        {
            Guard($"!{X()}", "ArgumentNullException");
            return true;
        }
        if (owner == "System.ArgumentOutOfRangeException" && name == "ThrowIfNegative" &&
            p.Length is 1 or 2 && Signed(p[0]))
        {
            Guard($"signed_bits({X()}) < 0", "ArgumentOutOfRangeException");
            return true;
        }
        if (owner == "System.Console" && name is "WriteLine" or "Write")
        {
            if (p.Length > 1) return false;
            if (p.Length == 1 && !Print(p[0], X())) return false;
            if (name == "WriteLine") Line(c.Windows ? "write_newline(stdout);" : "std::putchar(10);");
            return true;
        }
        if (owner == "System.Object")
        {
            if (name == ".ctor" && !create) return true;
            if (name == ".ctor" && create) return Alloc($"allocate({c.Describe(Core.Object).Name}, 0)");
            if (name == "ReferenceEquals") return Simple($"{X()} == {X(1)}");
        }
        if (owner == "System.String")
        {
            switch (name)
            {
                case "get_Length": return Simple($"{receiver}->length");
                case "get_Chars":
                    Guard($"{X()} >= {receiver}->length", "IndexOutOfRangeException");
                    return Simple($"char_at({receiver}, {X()})");
                case "op_Equality":
                case "op_Inequality":
                    return Simple($"{(name == "op_Inequality" ? "!" : "")}string_equal({Args()})");
                case "Equals" when p.All(t => t.FullName == "System.String") && p.Length == (self.HasValue ? 1 : 2):
                    return Simple(self.HasValue ? $"string_equal({receiver}, {X()})" : $"string_equal({Args()})");
                case "IsNullOrEmpty": return Simple($"!{X()} || {X()}->length == 0");
                case "ToString": return Simple(receiver);
                case "Concat" when p.Length is >= 2 and <= 4 && p.All(t => t.FullName == "System.String"):
                    return Alloc($"concat({Args()})");
                case "Substring":
                    string count = p.Length == 1 ? $"{receiver}->length - {X()}" : X(1);
                    return Alloc($"substring({receiver}, {X()}, {count})");
                case ".ctor" when p.Length == 2 && p[0].MetadataType == MetadataType.Char:
                    return Alloc($"char_string({Args()})");
                case ".ctor" when create && p.Length == 1 && p[0].FullName == "System.ReadOnlySpan`1<System.Char>":
                    string length = $"span_length(addr({X()}))";
                    var text = Temp(Core.String, $"new_string({length})");
                    Check();
                    Line($"if ({length}) std::memcpy(data({text.Name}), span_ptr(addr({X()})), size_t({length}) * 2u);");
                    stack.Add(text);
                    return true;
            }
        }
        if (owner is "System.IntPtr" or "System.UIntPtr" && name == "get_Size")
        {
            stack.Add(Temp(result, "sizeof(void*)") with { Constant = c.Target.PointerSize });
            return true;
        }
        if (owner == "System.GC")
        {
            if (name == "Collect" && p.Length == 0) { Line("collect();"); return true; }
            if (name == "KeepAlive") return true;
        }
        if (owner == "System.Runtime.CompilerServices.RuntimeHelpers" && name == "InitializeArray" && a.Length == 2)
        {
            if (a[0].Type is not ArrayType arr || a[1].Token != "rva" ||
                c.Category(arr.ElementType) is Kind.Reference or Kind.Value or Kind.Address)
                throw new Diagnostic("InitializeArray expects a primitive array and static data token.");
            Line($"fill_rva({X()}, {X(1)}, sizeof({X(1)}), {c.SizeOf(arr.ElementType)}u);");
            Check();
            return true;
        }
        if (owner == "System.Runtime.CompilerServices.Unsafe" && name == "SizeOf" && env.MethodArgs.Length == 1)
            return Simple($"{c.SizeOf(env.MethodArgs[0])}u");
        if (owner == "System.Array") return ArrayIntrinsic(name, env, result, p, a, receiver);
        if (owner.StartsWith("System.", StringComparison.Ordinal) && owner.EndsWith("Exception", StringComparison.Ordinal)
            && c.IsException(env.Owner))
        {
            if (name == ".ctor" && p.Length <= 2 && p.All(t => t.FullName == "System.String"))
            {
                if (create)
                {
                    var l = c.Describe(env.Owner);
                    Alloc($"allocate({l.Name}, {l.Size}u)");
                    receiver = stack[^1].Name;
                }
                int message = p.Length == 2 && owner is "System.ArgumentNullException" or "System.ArgumentOutOfRangeException" ? 1 : 0;
                if (p.Length > 0) Line($"store<Ref>(data({receiver}), {X(message)});");
                return true;
            }
            if (c.Windows && name == "get_HResult") return Simple($"{receiver}->length");
            if (c.Windows && name == "set_HResult") return Simple($"{receiver}->length = {X()}");
            if (c.Windows && name == ".ctor" && create && p.Length == 2 && p[0].MetadataType == MetadataType.String && p[1].MetadataType == MetadataType.Int32)
                return Alloc($"native_error({c.Describe(env.Owner).Name}, {X(1)}, {X()})");
            if (c.Windows && name == ".ctor" && p.Length == 2 && p[0].MetadataType == MetadataType.String && p[1].FullName == "System.Exception")
            {
                if (create)
                {
                    Alloc($"allocate({c.Describe(env.Owner).Name}, 2*sizeof(Ref))");
                    receiver = stack[^1].Name;
                }
                Line($"store<Ref>(data({receiver}), {X()});");
                Line($"store<Ref>(data({receiver}) + sizeof(Ref), {X(1)});");
                return true;
            }
            if (c.Windows && name == "get_InnerException")
                return Simple($"{receiver} == &out_of_memory ? nullptr : load<Ref>(data({receiver}) + sizeof(Ref))");
            if (name == "get_Message") return Simple($"{receiver} == &out_of_memory ? nullptr : load<Ref>(data({receiver}))");
        }
        if (name == "ToString" && (p.Length == 0 || p.Length == 1 && p[0].MetadataType == MetadataType.String)
            && self is { } value && c.Category(value.Type) == Kind.Address)
        {
            var s = c.ReadValue(env.Owner, $"load<{c.Storage(env.Owner)}>({receiver})");
            if (c.Windows && c.Category(env.Owner) == Kind.Value) s = Temp(env.Owner, s).Name;
            if (Text(env.Owner, s, p.Length == 0 ? "nullptr" : X()) is { } expression)
                return Alloc(expression);
        }
        return false;
    }

    private static string? Format(TypeReference t, string v) => t.MetadataType switch
    {
        MetadataType.SByte or MetadataType.Int16 or MetadataType.Int32 => $"\"%d\", int(signed_bits({v}))",
        MetadataType.Byte or MetadataType.UInt16 or MetadataType.UInt32 => $"\"%u\", unsigned({v})",
        MetadataType.Int64 or MetadataType.IntPtr => $"\"%lld\", static_cast<long long>(signed_bits({v}))",
        MetadataType.UInt64 or MetadataType.UIntPtr => $"\"%llu\", static_cast<unsigned long long>({v})",
        MetadataType.Single => $"\"%.9g\", double({v})",
        MetadataType.Double => $"\"%.17g\", {v}",
        _ => null
    };

    private bool Print(TypeReference type, string v)
    {
        if (type.MetadataType == MetadataType.String) Line($"write_string({v});");
        else if (type.MetadataType == MetadataType.Boolean) Line($"std::fputs({v} ? \"True\" : \"False\", stdout);");
        else if (type.MetadataType == MetadataType.Char) Line($"write_codepoint({v});");
        else if (type.MetadataType is MetadataType.Single or MetadataType.Double) Line($"write_decimal({v});");
        else if (Format(type, v) is { } fmt) Line($"std::printf({fmt});");
        else return false;
        return true;
    }
}
