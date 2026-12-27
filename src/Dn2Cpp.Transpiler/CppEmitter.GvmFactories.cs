using System.Reflection.Metadata;
using System.Text;
using Tokens = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    // Only the dispatchers and the ordinary reference-shaped reflection
    // invoker may enter one of these bodies. Neither observes the receiver's
    // C++ class. The managed declaration and its method arguments stay exact.
    private readonly Dictionary<MethodInfo, string> _factoryPrototypes = new();

    private sealed class GvmFactoryPool(CppEmitter emitter)
    {
        private sealed class Candidate(MethodInfo method, string prefix)
        {
            internal readonly MethodInfo Method = method;
            internal readonly string Prefix = prefix;
            internal bool Reserved, Dispatched;
        }

        private sealed class Group(string suffix)
        {
            internal readonly string Suffix = suffix;
            internal readonly List<Candidate> Entries = new();
        }

        private readonly Dictionary<(Module, MethodDefinitionHandle), bool> _templates = new();
        private readonly Dictionary<(Module, MethodDefinitionHandle, string Args, string Tail), Group> _groups = new();
        private readonly Dictionary<string, Candidate> _candidates = new(StringComparer.Ordinal);
        // A program can have many entirely distinct templates. Bound the
        // deferred text as well as dictionary entries and stream the rest.
        private const int MaxCharacters = 24 * 1024 * 1024, MaxEntries = 65536;
        private int _characters;

        private bool FactoryIL(MethodInfo method)
        {
            var key = (method.Module, method.Handle);
            if (_templates.TryGetValue(key, out bool eligible))
                return eligible;
            var body = method.Module.PE.GetMethodBody(method.Rva);
            var code = ILDecoder.Decode(body.GetILBytes()!.ToImmutableArrayCompat());
            var reader = method.Module.Reader;
            eligible = body.ExceptionRegions.Length == 0 && code.Count == 3
                && code[0].OpCode == ILOpCode.Ldarg_1 && code[1].OpCode == ILOpCode.Newobj
                && code[2].OpCode == ILOpCode.Ret
                && !ClassTypeParameters.UsesOwnerInSignature(reader, method.Handle, body.LocalSignature)
                && Tokens.EntityHandle(code[1].Token) is { Kind: HandleKind.MemberReference } ctor
                && ClassTypeParameters.Of(reader, ctor) == 0;
            _templates.Add(key, eligible);
            return eligible;
        }

        private static bool ReferenceParameter(TypeDesc t) =>
            !Compilation.ContainsCanonPlaceholder(t) && !Compilation.ContainsGenericVar(t)
            && (t is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Object }
                || t is { Kind: TypeKind.Class, Class: { IsValueType: false, IsEnum: false,
                    IsDelegate: false, IntrinsicCppName: null } c } && !CoreIntrinsics.RuntimeOwnsTypeInfo(c))
            && CppTypes.Of(t).EndsWith("*", StringComparison.Ordinal)
            && !CppTypes.Of(t).StartsWith("const ", StringComparison.Ordinal)
            && !MethodCompiler.IsNfiCppType(CppTypes.Of(t));

        private static bool SameArgument(TypeDesc x, TypeDesc y) =>
            x.Kind == y.Kind && (x.Kind switch
            {
                TypeKind.Primitive => x.Primitive == y.Primitive,
                TypeKind.Class => x.Class is not null && x.Class == y.Class,
                TypeKind.SZArray or TypeKind.MDArray => x.Rank == y.Rank
                    && SameArgument(x.Element!, y.Element!),
                _ => false,
            });

        // The text key is a filter. Require matching model identities as well,
        // even if different metadata types have the same emitted spelling.
        private static bool Compatible(MethodInfo a, MethodInfo b)
        {
            if (a.Module != b.Module || a.Handle != b.Handle ||
                a.DeclaringClass.Handle != b.DeclaringClass.Handle ||
                a.DeclaringClass.BaseClass != b.DeclaringClass.BaseClass ||
                b.RgctxParam || b.RgctxUses || b.IsHotPath || b.IsRuntimeAsync ||
                a.Context.MethodArgs.Length != b.Context.MethodArgs.Length ||
                a.Signature.ParameterTypes.Length != b.Signature.ParameterTypes.Length ||
                !SameArgument(a.Signature.ReturnType, b.Signature.ReturnType))
                return false;
            for (int i = 0; i < a.Context.MethodArgs.Length; i++)
                if (Compilation.ContainsCanonPlaceholder(b.Context.MethodArgs[i])
                    || Compilation.ContainsGenericVar(b.Context.MethodArgs[i])
                    || !SameArgument(a.Context.MethodArgs[i], b.Context.MethodArgs[i]))
                    return false;
            for (int i = 0; i < a.Signature.ParameterTypes.Length; i++)
                if (!SameArgument(a.Signature.ParameterTypes[i], b.Signature.ParameterTypes[i]))
                    return false;
            return true;
        }

        internal bool Defer(MethodInfo m, string body)
        {
            if (_candidates.Count >= MaxEntries || body.Length > MaxCharacters - _characters
                || !Compilation.IsGvmCall(m) || !emitter._c.IsLargeGvmFamily(m)
                || m.SharedImpl is not null || m.RgctxParam || m.RgctxUses || m.IsAbstract
                || m.IsNewSlot || m.IsSynchronized || m.IsHotPath || m.IsUnmanagedCallersOnly
                || m.IsRuntimeAsync || m.Handle.IsNil || m.Rva == 0 || m.ConstantMode != ConstantMode.None
                || m.PInvoke is not null || MethodCompiler.InliningOf(m) != MethodInlining.Default)
                return false;
            var cls = m.DeclaringClass;
            if (!cls.IsSealed || cls.IsValueType || cls.IsDelegate || cls.IsInterface
                || cls.Context.TypeArgs.Length == 0 || cls.BaseClass is null || cls.IntrinsicCppName is not null
                || !cls.MembersReady || cls.Fields.Count != 0 || cls.DeclaredStaticCctor is not null
                || emitter.IsRuntimeTemplateLevel(cls) || emitter.HasReplacedBody(cls, m)
                || !FactoryIL(m) || m.Signature.Header.CallingConvention != SignatureCallingConvention.Default
                || m.Signature.ReturnType is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Object }
                || Compilation.ContainsCanonPlaceholder(m.Signature.ReturnType)
                || m.Signature.ParameterTypes.Length == 0 || !m.Signature.ParameterTypes.All(ReferenceParameter)
                || !Compatible(m, m))
                return false;

            int start = body.IndexOf('\n') + 1;
            string signature = MethodCompiler.Signature(m);
            string prefix = $"Dn2CppObject* {m.CppName}({MethodCompiler.ReceiverCppType(cls)} a0";
            if (start == 0 || !body.StartsWith("// ", StringComparison.Ordinal)
                || !signature.StartsWith(prefix, StringComparison.Ordinal)
                || !body.AsSpan(start).StartsWith(signature + Environment.NewLine + "{", StringComparison.Ordinal))
                return false;
            var implementation = body.AsSpan(start + signature.Length);
            if (implementation.Contains("a0", StringComparison.Ordinal)
                || implementation.Contains("__rgctx", StringComparison.Ordinal)
                || !implementation.Contains("dn2cpp_alloc(sizeof(", StringComparison.Ordinal)
                || !implementation.Contains("->type = &ti_", StringComparison.Ordinal))
                return false;

            int split = start + prefix.Length;
            var args = string.Join(",", m.Context.MethodArgs.Select(Compilation.IdentityMangle));
            if (args.Length > MaxCharacters - _characters - body.Length || _candidates.ContainsKey(m.CppName))
                return false;
            var key = (m.Module, m.Handle, args, body[split..]);
            if (!_groups.TryGetValue(key, out var group))
            {
                _groups.Add(key, group = new Group(key.Item4));
                _characters += group.Suffix.Length + args.Length;
            }
            else if (!Compatible(group.Entries[0].Method, m))
                return false;
            var entry = new Candidate(m, body[..split]);
            _candidates.Add(m.CppName, entry);
            _characters += split;
            group.Entries.Add(entry);
            return true;
        }

        private static string EraseReferenceParameters(MethodInfo method, string body, out string prototype)
        {
            var parameters = method.Signature.ParameterTypes;
            var text = new StringBuilder($"Dn2CppObject* {method.CppName}(void* a0");
            for (int i = 1; i <= parameters.Length; i++)
                text.Append($", void* input{i}");
            prototype = text.Append(')').ToString();
            text.AppendLine().AppendLine("{");
            for (int i = 1; i <= parameters.Length; i++)
            {
                string cpp = CppTypes.Of(parameters[i - 1]);
                text.AppendLine($"    DN2CPP_MAYBE_UNUSED {cpp} a{i} = static_cast<{cpp}>(input{i});");
            }
            int signatureStart = body.IndexOf('\n') + 1;
            int open = signatureStart + MethodCompiler.Signature(method).Length + Environment.NewLine.Length;
            text.Append(body.AsSpan(open + 1));
            return body[..signatureStart] + text.ToString();
        }

        internal void Finish(List<MethodInfo> compiled, Action<MethodInfo, string> write)
        {
            if (_candidates.Count == 0)
                return;
            var c = emitter._c;
            if (c.NamedBodySymbols is null)
            {
                // Folding requires the complete set of typed references from
                // all workers, including code streamed to earlier units.
                foreach (var group in _groups.Values)
                    foreach (var entry in group.Entries)
                        write(entry.Method, entry.Prefix + group.Suffix);
                return;
            }
            void Reserve(MethodInfo method)
            {
                if (_candidates.TryGetValue(method.CppName, out var entry))
                    entry.Reserved = true;
                if (method.Emittable != method && _candidates.TryGetValue(method.Emittable.CppName, out entry))
                    entry.Reserved = true;
            }
            void ReserveAll(IEnumerable<MethodInfo> methods)
            {
                foreach (var method in methods)
                    if (Compilation.IsGvmCall(method))
                        Reserve(method);
            }

            // Every worker has now committed its symbol references, including
            // earlier sealed TUs. Bound or otherwise address-taken methods keep
            // their original typed entry points.
            foreach (var method in c.NamedBodySymbols.Keys)
                Reserve(method);
            ReserveAll(c.BackendCallableTargets);
            ReserveAll(c.PInvokeFtnTargets);
            ReserveAll(c.IntrinsicFtnTargets);
            ReserveAll(c.InterceptFtnTargets);
            ReserveAll(c.GetDelegateIdentityDeclarations());
            ReserveAll(c.DelegateAdapters.Select(a => a.Method));
            foreach (var dispatch in c.UsedGvms)
            {
                Reserve(dispatch.Gvm);
                foreach (var target in dispatch.Cases.Values)
                    if (_candidates.TryGetValue(target.Emittable.CppName, out var entry))
                    {
                        if (dispatch.BindingSite || dispatch.Strips || dispatch.Decl.IsInterface
                            || !dispatch.CallSite || !ReferenceEquals(target.Emittable, entry.Method))
                            entry.Reserved = true;
                        else
                            entry.Dispatched = true;
                    }
            }
            foreach (var m in c.Reachable)
                if (Compilation.IsGvmCall(m)
                    && _candidates.TryGetValue(m.Emittable.CppName, out var entry)
                    && (!ReferenceEquals(m.Emittable, entry.Method) || !Compatible(entry.Method, m)))
                    entry.Reserved = true;

            var remap = new Dictionary<MethodInfo, MethodInfo>();
            foreach (var group in _groups.Values)
            {
                var eligible = group.Entries.Where(e => e.Dispatched && !e.Reserved).ToList();
                foreach (var entry in group.Entries)
                {
                    if (eligible.Count < 2 || entry.Reserved || !entry.Dispatched)
                        write(entry.Method, entry.Prefix + group.Suffix);
                    else if (entry == eligible[0])
                    {
                        string body = EraseReferenceParameters(entry.Method, entry.Prefix + group.Suffix, out string signature);
                        emitter._factoryPrototypes.Add(entry.Method, signature);
                        write(entry.Method, body);
                    }
                    else
                        remap.Add(entry.Method, eligible[0].Method);
                }
            }
            // Emittable is deliberately one hop. Redirect the concrete users
            // and each redundant physical entry directly. No logical method,
            // type, reflection row or GVM target identity is removed.
            if (remap.Count == 0)
                return;
            foreach (var method in c.Reachable)
                if (Compilation.IsGvmCall(method) && remap.TryGetValue(method.Emittable, out var representative))
                    method.SharedImpl = representative;
            compiled.RemoveAll(remap.ContainsKey);
        }
    }
}
