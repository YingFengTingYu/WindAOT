using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly HashSet<string> nativeDelegates = [];
    private readonly Dictionary<int, (string? Release, string? Invalid)> safeTypes = [];

    internal void NativeDelegate(TypeReference type)
    {
        if (!Meta.Delegate(type)) throw new Diagnostic($"Expected a delegate, got '{type}'.");
        nativeDelegates.Add(type.Key());
        InvokeFor(type);
        Constructed(type);
    }

    private void PrepareSafeHandle(TypeReference type)
    {
        if (type.IsArray || Category(type) != Kind.Reference) return;
        if (!SafeHandle(type) && (type.Framework() || !Supertypes(type).Contains(SystemType("System.Runtime.InteropServices.SafeHandle").Key()))) return;
        string? Find(string name)
        {
            for (TypeReference? t = type; t != null && !t.Framework(); t = Base(t))
            {
                var impl = t.Definition().Methods.FirstOrDefault(m => m.Name == name && !m.IsStatic && m.HasBody && !m.HasParameters);
                if (impl != null) return Request(impl, new Binding(t)).Name;
            }
            return null;
        }
        safeTypes[Describe(type).Id] = (Find("ReleaseHandle"), Find("get_IsInvalid"));
    }

    private void WriteSafeHandles(StringBuilder sb)
    {
        sb.AppendLine("WA_API bool safe_invalid(Ref r) { switch (r->type) {");
        foreach (var (id, fn) in safeTypes)
            if (fn.Invalid != null) sb.AppendLine($"    case {id}: return {fn.Invalid}(r) != 0;");
        sb.AppendLine("    default: return !safe_value(r) || safe_value(r) == UINTPTR_MAX; } }");
        sb.AppendLine("WA_API void safe_release_impl(Ref r) { switch (r->type) {");
        foreach (var (id, fn) in safeTypes)
            if (fn.Release != null) sb.AppendLine($"    case {id}: {fn.Release}(r); return;");
        sb.AppendLine("    default: CloseHandle(reinterpret_cast<HANDLE>(safe_value(r))); return; } }");
    }

    private void WriteDelegateCases(StringBuilder sb, string key, DispatchSite site)
    {
        var args = site.Parameters.Select((_, i) => $"a{i}").ToArray();
        if (nativeDelegates.Contains(key))
        {
            string call = IndirectExpression("delegate_fn(self)", site.Result, site.Parameters, args, true, DelegateConvention(site.Binding.Owner));
            sb.AppendLine($"    case 0u: return {ReadValue(site.Result, call)};");
        }
        bool returns = Category(site.Result) != Kind.Void;
        string suffix = string.Concat(args.Select(arg => ", " + arg));
        sb.AppendLine("    case UINT32_MAX: {");
        if (returns) sb.AppendLine($"        {Cpp(site.Result)} value{{}};");
        sb.AppendLine("        for (Ref part : resource<InvocationList>(self)->items) {");
        sb.AppendLine($"            {(returns ? "value = " : "")}{site.Name}(part{suffix});");
        sb.AppendLine("            if (error) break;");
        sb.AppendLine("        }");
        sb.AppendLine(returns ? "        return value;" : "        return;");
        sb.AppendLine("    }");
    }
}

internal sealed partial class MethodEmitter
{
    private bool DesktopHandles(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.GetElementType().FullName;
        string r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        string Id() => c.Describe(env.Owner).Name;
        bool Return(string expr)
        {
            Push(create ? env.Owner : result, expr);
            Check();
            return true;
        }
        if (owner == "System.Delegate")
        {
            if (name is "Combine" or "Remove" && p.Length == 2) return Return($"edit_delegates({X()}, {X(1)}, {(name == "Remove" ? "true" : "false")})");
            if (name == "GetInvocationList") return Return($"delegate_array({r}, {c.Describe(result).Name})");
            if (name == "EnumerateInvocationList")
            {
                var iter = Temp(result);
                Line($"{iter.Name} = {{}};");
                Line($"store<Ref>(addr({iter.Name}), {X()});");
                stack.Add(iter);
                return true;
            }
        }
        if (owner == "System.Delegate/InvocationListEnumerator`1")
        {
            var fields = c.Describe(env.Owner).Fields;
            int index = fields["_index"].Offset, item = fields["_current"].Offset;
            if (name == "GetEnumerator") return Return($"load<{c.Storage(result)}>({r})");
            if (name == "MoveNext") return Return($"delegate_next({r}, {index}, {item})");
            if (name == "get_Current") return Return($"load<Ref>({r} + {item})");
        }
        if (Compiler.SafeHandle(env.Owner))
        {
            switch (name)
            {
                case ".ctor" when create && p.Length == 2:
                    c.Constructed(env.Owner);
                    return Return($"safe_handle({Id()}, {X()}, {X(1)})");
                case ".ctor" when !create:
                    return Return(p.Length == 1 ? $"init_safe({r}, UINTPTR_MAX, {X()})" : $"init_safe({r}, {X()}, {X(1)})");
                case "DangerousGetHandle": return Return($"safe_value({r})");
                case "DangerousAddRef": return Return($"safe_add_ref({r}, {Pointer(a[0])})");
                case "DangerousRelease": return Return($"safe_release({r}, false)");
                case "get_IsInvalid": return Return($"safe_invalid({r})");
                case "get_IsClosed": return Return($"resource<SafeState>({r})->closed");
                case "SetHandle": return Return($"store<uintptr_t>(data({r}), {X()})");
                case "SetHandleAsInvalid": return Return($"safe_invalidate({r})");
                case "Dispose": case "Close": return Return($"safe_close({r})");
            }
        }
        if (owner == "System.Runtime.InteropServices.GCHandle")
        {
            switch (name)
            {
                case "Alloc" when p.Length == 1:
                case "FromIntPtr":
                    var handle = Temp(result);
                    if (name == "FromIntPtr") Guard($"!{X()}", "InvalidOperationException");
                    Line($"store<uintptr_t>(addr({handle.Name}), {(name == "Alloc" ? $"handle_new({X()})" : X())});");
                    stack.Add(handle);
                    return true;
                case "ToIntPtr": return Return($"load<uintptr_t>(addr({X()}))");
                case "Free": return Return($"handle_free({r})");
                case "get_Target": return Return($"handle_read(load<uintptr_t>({r}))");
                case "get_IsAllocated": return Return($"load<uintptr_t>({r}) != 0");
            }
        }
        if (owner == "System.WeakReference`1")
        {
            if (name == ".ctor" && create && p.Length == 1) return Return($"weak_new({Id()}, {X()})");
            if (name == "TryGetTarget") return Return($"weak_target({r}, {Pointer(a[0])})");
            if (name == "SetTarget") return Return($"store<Ref>(data({r}), {X()})");
        }
        if (owner == "System.Runtime.CompilerServices.ConditionalWeakTable`2")
        {
            if (name == ".ctor" && create) return Return($"weak_table({Id()})");
            if (name == "TryGetValue") return Return($"weak_access({r}, {X()}, nullptr, {Pointer(a[1])}, 0)");
            if (name == "Remove") return Return($"weak_access({r}, {X()}, nullptr, nullptr, 1)");
            if (name is "Add" or "AddOrUpdate") return Return($"weak_access({r}, {X()}, {X(1)}, nullptr, {(name == "Add" ? 2 : 3)})");
        }
        return false;
    }
}
