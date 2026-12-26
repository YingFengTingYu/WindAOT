using Mono.Cecil;

namespace WindAOT;

internal sealed partial class MethodEmitter
{
    private bool HashOperation(string name, Binding env, TypeReference result, TypeReference[] p, Value[] a, Value? self, bool create)
    {
        string owner = env.Owner.FullName, r = self?.Name ?? "";
        string X(int i = 0) => a[i].Name;
        bool Return(string expr)
        {
            Push(result, expr);
            Check();
            return true;
        }
        if (owner == "System.Random")
        {
            if (name == "get_Shared") return Return(c.Shared(result));
            // Keep the seeded sequence identical to the input framework by
            // compiling its compatibility generator. Random.Shared uses the OS.
            if (!(create && name == ".ctor" && p.Length == 1) && name is not ("NextInt64" or "NextBytes")) return false;
            var impl = c.SystemType("System.Random/CompatSeedImpl");
            var def = impl.Definition().Methods.SingleOrDefault(m => m.Name == name &&
                m.Parameters.Select(q => q.ParameterType.Key()).SequenceEqual(p.Select(t => t.Key())));
            if (def == null) return false;
            var target = c.Request(def, new Binding(impl));
            c.Constructed(impl);
            if (create)
            {
                var record = c.Describe(impl);
                c.Constructed(env.Owner);
                var container = Temp(env.Owner, $"allocate({c.Describe(env.Owner).Name}, sizeof(Ref))");
                Check();
                var state = Temp(impl, $"allocate({record.Name}, {record.Size}u)");
                Check();
                Line($"store<Ref>(data({container.Name}), {state.Name});");
                Line($"{target.Name}({state.Name}, {X()});");
                Check();
                stack.Add(container);
                return true;
            }
            string arguments = string.Concat(a.Select((v, i) => ", " + As(v, p[i])));
            string call = $"{target.Name}(load<Ref>(data({r})){arguments})";
            if (name == "NextInt64")
            {
                if (p.Length == 1) Guard($"signed_bits({X()}) < 0", "ArgumentOutOfRangeException");
                if (p.Length == 2) Guard($"signed_bits({X()}) > signed_bits({X(1)})", "ArgumentOutOfRangeException");
                string start = p.Length == 2 ? X() : "0ull";
                string end = p.Length == 0 ? "uint64_t(INT64_MAX)" : X(p.Length - 1);
                return Return($"{r}->bytes ? {call} : {start} + random_less_than({end} - {start})");
            }
            if (p[0].IsArray) Guard($"!{X()}", "ArgumentNullException");
            string buffer = p[0].IsArray ? $"data({X()}), {X()}->length" :
                $"span_ptr(addr({X()})), span_length(addr({X()}))";
            return Return($"{r}->bytes ? {call} : random_bytes({buffer})");
        }
        if (owner == "System.Security.Cryptography.HashAlgorithmName" && name == "get_SHA256")
        {
            var value = Temp(result);
            Line($"store<Ref>(addr({value.Name}), {c.Literal("SHA256")});");
            Check();
            stack.Add(value);
            return true;
        }
        if (owner == "System.Security.Cryptography.IncrementalHash")
        {
            switch (name)
            {
                case "CreateHash":
                    c.Constructed(result);
                    return Return($"hash_new({c.Describe(result).Name}, load<Ref>(addr({X()})))");
                case "AppendData" when p[0].IsArray && p.Length == 1:
                    Guard($"!{X()}", "ArgumentNullException");
                    return Return($"hash_append({r}, data({X()}), {X()}->length)");
                case "AppendData" when Meta.Span(p[0]):
                    return Return($"hash_append({r}, span_ptr(addr({X()})), span_length(addr({X()})))");
                case "TryGetHashAndReset": return Return($"hash_try({r}, addr({X()}), {Pointer(a[1])})");
                case "GetHashAndReset" when p.Length == 0: return Return($"hash_finish({r}, {c.Describe(result).Name})");
                case "Dispose": return Return($"attach({r}).resource.reset()");
            }
        }
        if (owner == "System.Security.Cryptography.SHA256" && name == "HashData" && Meta.Span(p[0]))
            return Return(p.Length == 1 ? $"hash_array(addr({X()}), {c.Describe(result).Name})" :
                $"hash256(addr({X()}), span_ptr(addr({X(1)})), span_length(addr({X(1)})))");
        return false;
    }
}
