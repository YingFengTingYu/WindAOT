namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // These are the typed field walks minted for boxed value types. They have
    // no metadata rows. Every type keeps its own boxed entry point, including
    // the exact unboxing guard, type comparison and GC liveness operations.
    private sealed class StructuralBodyPool
    {
        private readonly Dictionary<string, MethodInfo> _implementations = new(StringComparer.Ordinal);
        private readonly List<(MethodInfo Method, MethodInfo Owner, string Prefix, string Tail)> _duplicates = new();

        internal bool Defer(MethodInfo method, string body)
        {
            if (!method.IsSynthetic || !method.Handle.IsNil || method.IsStatic || method.IsVirtual
                || method.NameSuffix is not ("__vteq" or "__vthash") || method.SharedImpl != null)
                return false;

            // RenderWrapperBody writes a comment, then the signature. Compare
            // everything after the exact result type and function name. This
            // includes all parameter types, field reads, offsets, initializer
            // guards, runtime handles, nested calls and both pointer widths.
            const string result = "int32_t ";
            int signature = body.IndexOf('\n') + 1;
            if (signature == 0 || !body.AsSpan(signature).StartsWith(result, StringComparison.Ordinal))
                return false;
            int name = signature + result.Length;
            int start = name + method.CppName.Length;
            if (start >= body.Length || body[start] != '(' ||
                !body.AsSpan(name, method.CppName.Length).SequenceEqual(method.CppName))
                return false;
            var tail = body.AsSpan(start);
            if (!_implementations.GetAlternateLookup<ReadOnlySpan<char>>()
                .TryGetValue(tail, out string? existing, out var owner))
            {
                _implementations.Add(tail.ToString(), method);
                return false;
            }
            _duplicates.Add((method, owner, body[..start], existing));
            return true;
        }

        internal void Finish(Compilation compilation, Action<MethodInfo, string>? emit,
            List<MethodInfo> compiled)
        {
            if (_duplicates.Count == 0) return;

            // Wait for every body worker and every discovery round. A nested
            // walk, a constrained call or a comparer may already name a helper
            // in a sealed TU. Keep such symbols, including shared-source twins.
            var reserved = new HashSet<string>(StringComparer.Ordinal);
            void Reserve(IEnumerable<MethodInfo> methods)
            {
                foreach (var method in methods)
                    if (method.IsSynthetic) reserved.Add(method.CppName);
            }
            Reserve(compilation.NamedBodySymbols!.Keys);
            Reserve(compilation.BackendCallableTargets);
            Reserve(compilation.PInvokeFtnTargets);
            Reserve(compilation.IntrinsicFtnTargets);
            Reserve(compilation.InterceptFtnTargets);
            Reserve(compilation.GetDelegateIdentityDeclarations());

            var shared = new Dictionary<string, MethodInfo>(StringComparer.Ordinal);
            foreach (var (method, owner, prefix, tail) in _duplicates)
            {
                if (reserved.Contains(method.CppName))
                {
                    emit?.Invoke(method, prefix + tail);
                    compiled.Add(method);
                }
                else
                    shared.Add(method.CppName, owner);
            }
            // A symbol can be modeled by several MethodInfo instances. The
            // metadata emitter must see the same donor on every one of them.
            foreach (var method in compilation.SynthesizedValueBodies)
                if (compilation.Reachable.Contains(method) && shared.TryGetValue(method.CppName, out var owner))
                    method.SharedImpl = owner;
        }
    }
}
