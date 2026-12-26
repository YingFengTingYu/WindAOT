using Mono.Cecil;
using Mono.Cecil.Cil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    private sealed record DispatchSite(MethodReference Method, Binding Binding, string Name)
    {
        internal TypeReference Result => Binding.Bind(Method.ReturnType);
        internal TypeReference[] Parameters => Method.Parameters.Select(p => Binding.Bind(p.ParameterType)).ToArray();
        internal Dictionary<int, MethodPlan> Cases { get; } = [];
        internal HashSet<int> LeafCases { get; } = [];
        internal Dictionary<int, string> NativeCases { get; } = [];
        internal int Seen { get; set; }
        internal MethodPlan? ArrayMethod { get; set; }
        internal string? DefaultCode { get; set; }
    }

    private sealed record FunctionTarget(string Symbol, bool Instance, bool ValueInstance, TypeReference Result, TypeReference[] Parameters);
    private readonly HashSet<string> allocated = [];
    private readonly List<TypeReference> concreteTypes = [];
    private readonly Dictionary<string, DispatchSite> virtuals = [];
    private readonly Dictionary<string, DispatchSite> invokes = [];
    private readonly List<FunctionTarget> functions = [];
    private readonly Dictionary<string, List<int>> delegateBindings = [];

    internal void Constructed(TypeReference type)
    {
        type = Replacement(type) ?? type;
        Describe(type);
        if (allocated.Add(type.Key()))
        {
            concreteTypes.Add(type);
            if (Windows)
            {
                PrepareSafeHandle(type);
                PrepareComClass(type);
            }
        }
    }

    private static string DispatchKey(MethodReference method, Binding binding) =>
        binding.Owner.Key() + "::" + method.FullName + "<" + string.Join(",", binding.MethodArgs.Select(t => t.Key())) + ">";

    internal string Virtual(MethodReference method, Binding binding)
    {
        string key = DispatchKey(method, binding);
        if (virtuals.TryGetValue(key, out var site)) return site.Name;
        site = new(method, binding, $"virtual_{virtuals.Count}_{Meta.SymbolPart(method.Name)}");
        virtuals.Add(key, site);
        PrepareInterface(site);
        return site.Name;
    }

    internal string DelegateInvoke(MethodReference method, Binding binding)
    {
        if (!invokes.TryGetValue(binding.Owner.Key(), out var site))
        {
            site = new(method, binding, $"invoke_{invokes.Count}");
            invokes.Add(binding.Owner.Key(), site);
        }
        return site.Name;
    }

    // Delegate targets need an address, even if a normal call is an intrinsic.
    // Lower a typed forwarding method through the regular call pipeline.
    private readonly Dictionary<MethodDefinition, MethodDefinition> adapters = [];
    private MethodDefinition StaticAdapter(MethodDefinition target)
    {
        if (adapters.TryGetValue(target, out var existing)) return existing;
        var owner = new TypeDefinition("WindAOT.Generated", $"Forwarder_{adapters.Count}",
            TypeAttributes.Abstract | TypeAttributes.Sealed, Support.TypeSystem.Object);
        Support.Types.Add(owner);
        var adapter = new MethodDefinition(target.Name, MethodAttributes.Public | MethodAttributes.Static, target.ReturnType);
        owner.Methods.Add(adapter);
        var il = adapter.Body.GetILProcessor();
        foreach (var parameter in target.Parameters)
        {
            var arg = new ParameterDefinition(parameter.ParameterType);
            adapter.Parameters.Add(arg);
            il.Emit(OpCodes.Ldarg, arg);
        }
        il.Emit(OpCodes.Call, target);
        il.Emit(OpCodes.Ret);
        adapters.Add(target, adapter);
        return adapter;
    }

    internal int Function(MethodReference method, Binding binding, bool isVirtual)
    {
        MethodDefinition def;
        if (Replacement(binding.Owner) is { } mapped)
        {
            def = ReplacementMethod(mapped, method.Name, method.Parameters.Select(p => binding.Bind(p.ParameterType)).ToArray(), binding.Bind(method.ReturnType), binding.MethodArgs);
            binding = new Binding(mapped, binding.MethodArgs);
        }
        else def = method.Definition();
        if (Windows && def.IsStatic && !def.HasGenericParameters && !def.DeclaringType.HasGenericParameters &&
            def.DeclaringType.Framework() && !FrameworkBody(def.DeclaringType, def.Name))
        {
            def = StaticAdapter(def);
            binding = new Binding(def.DeclaringType);
        }
        bool valueInstance = def.HasThis && def.DeclaringType.IsValueType;
        var symbol = !valueInstance && isVirtual && def.IsVirtual && !def.IsFinal
            ? Virtual(method, binding) : Request(def, binding).Name;
        int n = functions.FindIndex(f => f.Symbol == symbol);
        if (n >= 0) return n + 1;
        functions.Add(new(symbol, def.HasThis, valueInstance, binding.Bind(def.ReturnType),
            method.Parameters.Select(p => binding.Bind(p.ParameterType)).ToArray()));
        return functions.Count;
    }

    internal void BindDelegate(TypeReference type, int id)
    {
        Constructed(type);
        if (!delegateBindings.TryGetValue(type.Key(), out var ids)) delegateBindings.Add(type.Key(), ids = []);
        if (!ids.Contains(id)) ids.Add(id);
    }

    internal MethodPlan ResolveVirtual(TypeReference actual, MethodReference method, Binding binding)
    {
        var targetParams = method.Parameters.Select(p => binding.Bind(p.ParameterType).Key()).ToArray();
        bool isInterface = binding.Owner.Definition().IsInterface;
        string returnKey = binding.Bind(method.ReturnType).Key();
        for (TypeReference? t = actual; t != null && (!t.Framework() || FrameworkIL(t)); t = Base(t))
        {
            var env = new Binding(t, binding.MethodArgs);
            bool Match(MethodDefinition m) =>
                !m.IsStatic && !m.IsAbstract && m.GenericParameters.Count == binding.MethodArgs.Length &&
                m.Parameters.Count == targetParams.Length &&
                m.Parameters.Select(p => env.Bind(p.ParameterType).Key()).SequenceEqual(targetParams);
            var candidates = t.Definition().Methods.Where(m => m.Name == method.Name || m.HasOverrides).ToList();
            var implementation = candidates.FirstOrDefault(m => m.Overrides.Any(o =>
                o.Name == method.Name && env.Bind(o.DeclaringType).Key() == binding.Owner.Key()) && Match(m));
            implementation ??= candidates.FirstOrDefault(m => m.Name == method.Name &&
                (isInterface ? m.IsPublic : t.Key() == binding.Owner.Key() || m.IsVirtual && !m.IsNewSlot) && Match(m) &&
                // A derived IEnumerator<T>.Current must not hide the inherited
                // IEnumerator.Current implementation when T has a different ABI.
                (!isInterface || env.Bind(m.ReturnType).Key() == returnKey));
            if (implementation != null) return Request(implementation, env);
        }
        if (isInterface && !method.Definition().IsAbstract && Category(actual) == Kind.Reference)
            return Request(method.Definition(), binding);
        throw new Diagnostic($"Cannot resolve '{method}' on '{actual}'.");
    }

    // Discover override bodies only for types that the reachable code can construct.
    // An override can itself instantiate another class, so this runs to a fixed point.
    private void DiscoverOverrides()
    {
        foreach (var site in virtuals.Values)
        {
            string key = site.Binding.Owner.Key();
            bool variant = Windows && HasVariance(site.Binding.Owner);
            for (; site.Seen < concreteTypes.Count; site.Seen++)
            {
                var type = concreteTypes[site.Seen];
                var binding = site.Binding;
                if (!Supertypes(type).Contains(key))
                {
                    if (!variant || Variant(type, (GenericInstanceType)binding.Owner) is not { } view) continue;
                    binding = new Binding(view, binding.MethodArgs);
                }
                var l = Describe(type);
                if (Windows && site.Binding.Owner.FullName == "System.IDisposable" && type.FullName is
                    "System.Threading.EventWaitHandle" or "System.Threading.AutoResetEvent" or "System.Threading.ManualResetEvent" or "System.Threading.ManualResetEventSlim")
                {
                    site.NativeCases[l.Id] = "return close_kernel(self);";
                    continue;
                }
                if (Windows && site.Binding.Owner.FullName == "System.IDisposable" &&
                    type.FullName is "Microsoft.Win32.RegistryKey" or "System.Diagnostics.Process" or "System.Security.Cryptography.IncrementalHash")
                {
                    site.NativeCases[l.Id] = type.FullName == "Microsoft.Win32.RegistryKey" ?
                        "return registry_close(self);" : "attach(self).resource.reset(); return;";
                    continue;
                }
                if (Windows && site.Binding.Owner.FullName == "System.IDisposable" && safeTypes.ContainsKey(l.Id))
                {
                    site.NativeCases[l.Id] = "return safe_close(self);";
                    continue;
                }
                try
                {
                    var target = ResolveVirtual(type, site.Method, binding);
                    site.Cases.Add(l.Id, target);
                    // The type switch establishes a non-null receiver. It says
                    // nothing about byrefs supplied by a particular caller.
                    if (InlineLeaf(target, null)) site.LeafCases.Add(l.Id);
                }
                catch (Diagnostic error) { Issue(type.FullName, error.Message); }
            }
        }
    }

    private string DispatchPrototype(DispatchSite site) =>
        $"WA_API {Cpp(site.Result)} {site.Name}(Ref self" +
        string.Concat(site.Parameters.Select((t, i) => $", {Storage(t)} a{i}")) + ")";

    private void WriteDispatch(StringBuilder sb)
    {
        foreach (var site in virtuals.Values.Concat(invokes.Values))
            sb.AppendLine(DispatchPrototype(site) + ";");
        foreach (var site in virtuals.Values)
        {
            sb.AppendLine(DispatchPrototype(site) + " {");
            string args = string.Concat(site.Parameters.Select((_, i) => $", a{i}"));
            if (site.ArrayMethod is { } arrayMethod)
            {
                bool chars = site.Binding.Owner is GenericInstanceType seq && seq.ElementType.FullName == "System.Collections.Generic.IEnumerable`1" &&
                             seq.GenericArguments[0].MetadataType == MetadataType.Char;
                string condition = chars ? "is_array(self->type) || self->type == string_type" : "is_array(self->type)";
                sb.AppendLine($"    if ({condition}) return {arrayMethod.Name}(self{args});");
            }
            sb.AppendLine("    switch (self->type) {");
            foreach ((var id, var code) in site.NativeCases)
                sb.AppendLine($"    case {id}: {code}");
            foreach ((var id, var target) in site.Cases)
            {
                string receiver = target.Definition.DeclaringType.IsValueType ? "data(self)" : "self";
                string call = $"{target.Name}({receiver}{args})";
                if (!site.LeafCases.Contains(id))
                {
                    sb.AppendLine($"    case {id}: return {call};");
                    continue;
                }
                if (!Windows)
                {
                    sb.AppendLine($"    case {id}: return leaf_{call};");
                    continue;
                }
                // While another thread needs the heap, enter the ordinary
                // method so it roots the arguments before any checkpoint.
                sb.AppendLine($"    case {id}:");
                sb.AppendLine("    #if !defined(WINDAOT_DIAGNOSTICS)");
                sb.AppendLine($"        if (!waiters.load(std::memory_order_relaxed)) return leaf_{call};");
                sb.AppendLine("    #endif");
                sb.AppendLine($"        return {call};");
            }
            EndDispatch(sb, site);
        }
        foreach ((var key, var site) in invokes)
        {
            sb.AppendLine(DispatchPrototype(site) + " {");
            sb.AppendLine("    switch (load<uint32_t>(data(self) + sizeof(Ref))) {");
            if (Windows) WriteDelegateCases(sb, key, site);
            if (delegateBindings.TryGetValue(key, out var ids))
            {
                foreach (int id in ids)
                {
                    var fn = functions[id - 1];
                    if (fn.Parameters.Length != site.Parameters.Length ||
                        !fn.Parameters.Select(Storage).SequenceEqual(site.Parameters.Select(Storage)) || Cpp(fn.Result) != Cpp(site.Result))
                        throw new Diagnostic($"Unsupported delegate binding '{fn.Symbol}' for '{key}'.");
                    var args = site.Parameters.Select((_, i) => $"a{i}");
                    if (fn.Instance) args = args.Prepend(fn.ValueInstance ? "data(load<Ref>(data(self)))" : "load<Ref>(data(self))");
                    sb.AppendLine($"    case {id}u: return {fn.Symbol}({string.Join(", ", args)});");
                }
            }
            EndDispatch(sb, site);
        }
    }

    private void EndDispatch(StringBuilder sb, DispatchSite site)
    {
        if (site.DefaultCode != null)
        {
            sb.AppendLine($"    default: {site.DefaultCode}");
            sb.AppendLine("    }\n}");
            return;
        }
        if (Windows)
            sb.AppendLine($"    default: std::fprintf(stderr, \"Missing dispatch %s on %s\\n\", {Quoted(site.Name)}, type_name(self->type)); raise(E_InvalidOperationException);");
        else sb.AppendLine("    default: raise(E_InvalidOperationException);");
        sb.AppendLine(Category(site.Result) == Kind.Void ? "        return;" : "        return {};");
        sb.AppendLine("    }\n}");
    }
}
