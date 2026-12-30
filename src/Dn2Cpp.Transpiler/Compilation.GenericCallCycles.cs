using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private readonly GenericCallCycles _genericCalls = new();
    // Layout edges are independent of dispatch. A field linking two types
    // cannot by itself cause the import of a method to fail.
    private readonly GenericCallCycles _fieldLayouts = new();
    internal bool IsRecursiveReferenceField(FieldInfo field, ClassInfo target) =>
        !target.IsValueType && !target.IsDelegate && !target.Handle.IsNil && !field.Handle.IsNil
        && field.DeclaringClass.Context.TypeArgs.Length != 0 && target.Context.TypeArgs.Length != 0
        && _fieldLayouts.ExpandsField(field, target);
    private HashSet<MethodInfo>? _recursiveImports;
    internal bool HasRecursiveImports => _recursiveImports is not null;
    internal bool RecursiveImport(MethodInfo method) => _recursiveImports?.Contains(method) == true;

    private bool RejectRecursiveImport(MethodInfo caller, EntityHandle operand, MethodInfo target, int offset, bool allocation = false)
    {
        if (caller.Handle.IsNil || target.Handle.IsNil
            || caller.Context.TypeArgs.Length + caller.Context.MethodArgs.Length == 0
            || target.Context.TypeArgs.Length + target.Context.MethodArgs.Length == 0
            || !_genericCalls.ExpandsCycle(caller, operand, target, allocation))
            return false;

        // The import fails before any code in this closed body runs. Other
        // instantiations of the same MethodDef must remain callable.
        if ((_recursiveImports ??= new()).Add(caller))
            Console.Error.WriteLine($"dn2cpp: warning: {caller.Name} will throw TypeLoadException on entry " +
                $"(IL_{offset:x4}, expanding generic call to {target.Name})");
        return true;
    }

    // Follow generic parameters, not closed type names or the diagnostic reach
    // chain. M<T,U> -> M<List<U>,int> grows once. M<T,U> -> M<List<U>,T>
    // keeps growing because the second parameter flows back into the first.
    // As in NativeAOT's GenericCycleDetection, a path must both form a cycle
    // and contain a proper (nested) substitution. Only live calls add edges.
    private sealed class GenericCallCycles
    {
        private readonly record struct Definition(Module Module, EntityHandle Handle);
        // Non-negative slots are !n, negative slots are !!~n.
        private readonly record struct Parameter(Definition Owner, int Slot);
        private readonly record struct Edge(Parameter Source, Parameter Destination, bool Nested);
        private readonly Dictionary<(Definition, EntityHandle, Definition, bool), List<Edge>?> _calls = new();
        private readonly Dictionary<Parameter, HashSet<Edge>> _flows = new();
        private readonly HashSet<(Definition, Definition)> _dispatch = new();

        internal bool ExpandsCycle(MethodInfo caller, EntityHandle operand, MethodInfo target, bool allocation)
        {
            var from = new Definition(caller.Module, caller.Handle);
            var to = new Definition(target.Module, target.Handle);
            var key = (from, operand, to, allocation);
            if (!_calls.TryGetValue(key, out var growth))
            {
                bool baseCtor = !allocation && caller.Name == ".ctor" && target.Name == ".ctor"
                    && target.DeclaringClass == caller.DeclaringClass.BaseClass;
                growth = RecordCall(from, operand, to, allocation || baseCtor ? target.DeclaringClass : null,
                    baseCtor ? caller.DeclaringClass : null);
                _calls.Add(key, growth);
            }
            return Rejects(growth, target.Context);
        }

        internal bool ExpandsField(FieldInfo field, ClassInfo target)
        {
            var owner = field.DeclaringClass;
            var from = new Definition(owner.Module, owner.Handle);
            var to = new Definition(target.Module, target.Handle);
            var key = (from, (EntityHandle)field.Handle, to, false);
            if (!_calls.TryGetValue(key, out var growth))
            {
                var term = owner.Module.Reader.GetFieldDefinition(field.Handle)
                    .DecodeSignature(Variables.Instance, null);
                for (var type = field.Type; type.Kind is TypeKind.SZArray or TypeKind.MDArray; type = type.Element!)
                {
                    if (term.Children.IsDefaultOrEmpty) break;
                    term = term.Children[0];
                }
                var args = term.Children;
                if (!args.IsDefault)
                    for (int i = 0; i < args.Length; i++) Add(from, args[i], new(to, i), false, ref growth);
                _calls.Add(key, growth);
            }
            return Rejects(growth, target.Context);
        }

        private bool Rejects(List<Edge>? growth, GenericContext context)
        {
            if (growth is null) return false;
            foreach (var edge in growth)
            {
                int slot = edge.Destination.Slot;
                var args = slot < 0 ? context.MethodArgs : context.TypeArgs;
                int index = slot < 0 ? ~slot : slot;
                if (index >= args.Length || TypeArgDepth(args[index]) <= DepthLimit) continue;
                if (ClosesCycle(edge) && TooDeep(args[index])) return true;
            }
            return false;
        }

        private bool ClosesCycle(Edge edge)
        {
            if (edge.Nested && edge.Source == edge.Destination) return true;
            var seen = new HashSet<(Parameter, bool)>();
            var work = new Stack<(Parameter Destination, bool Nested)>();
            work.Push((edge.Destination, edge.Nested));
            while (work.TryPop(out var state))
            {
                if (!seen.Add(state) || !_flows.TryGetValue(state.Destination, out var uses)) continue;
                foreach (var use in uses)
                {
                    bool nested = state.Nested || use.Nested;
                    if (nested && use.Destination == edge.Source) return true;
                    work.Push((use.Destination, nested));
                }
            }
            return false;
        }

        private List<Edge>? RecordCall(Definition from, EntityHandle operand, Definition to,
            ClassInfo? receiver, ClassInfo? derived)
        {
            var reader = from.Module.Reader;
            List<Edge>? growth = null;
            if (operand.Kind == HandleKind.MethodSpecification)
            {
                var spec = reader.GetMethodSpecification((MethodSpecificationHandle)operand);
                var args = spec.DecodeSignature(Variables.Instance, null);
                for (int i = 0; i < args.Length; i++) Add(from, args[i], new(to, ~i), false, ref growth);
                operand = spec.Method;
            }
            if (operand.Kind == HandleKind.MemberReference)
            {
                var owner = reader.GetMemberReference((MemberReferenceHandle)operand).Parent;
                if (owner.Kind == HandleKind.TypeSpecification)
                {
                    var args = reader.GetTypeSpecification((TypeSpecificationHandle)owner)
                        .DecodeSignature(Variables.Instance, null).Children;
                    if (!args.IsDefault)
                        for (int i = 0; i < args.Length; i++)
                        {
                            Add(from, args[i], new(to, i), false, ref growth);
                            if (receiver is not null)
                            {
                                var origin = derived is null ? from : new Definition(derived.Module, derived.Handle);
                                Add(origin, args[i], new(new(receiver.Module, receiver.Handle), i), false, ref growth);
                            }
                        }
                }
            }
            else if (operand.Kind == HandleKind.MethodDefinition && from.Module == to.Module)
            {
                var owner = reader.GetMethodDefinition((MethodDefinitionHandle)from.Handle).GetDeclaringType();
                if (owner == reader.GetMethodDefinition((MethodDefinitionHandle)to.Handle).GetDeclaringType())
                {
                    int count = reader.GetTypeDefinition(owner).GetGenericParameters().Count;
                    for (int i = 0; i < count; i++) Link(new(from, i), new(to, i), false);
                }
            }
            return growth;
        }

        private Edge Link(Parameter source, Parameter dest, bool nested)
        {
            if (!_flows.TryGetValue(source, out var uses)) _flows.Add(source, uses = new());
            var edge = new Edge(source, dest, nested);
            uses.Add(edge);
            return edge;
        }

        private void Add(Definition from, Term term, Parameter dest, bool nested, ref List<Edge>? growth)
        {
            if (term.Slot is int index)
            {
                var edge = Link(new(from, index), dest, nested);
                // Even a bare allocation can expand through its base classes.
                if (nested || dest.Owner.Handle.Kind == HandleKind.TypeDefinition)
                    (growth ??= new()).Add(edge);
            }
            if (!term.Children.IsDefault)
                foreach (var child in term.Children) Add(from, child, dest, true, ref growth);
        }

        // Method arguments pass unchanged from a used generic virtual slot to
        // its selected override. The receiver's type arguments instead flow
        // through the actual inheritance substitutions, e.g. D<T> : B<S<T>>.
        internal void RecordDispatch(ClassInfo receiver, MethodInfo slot, MethodInfo impl)
        {
            if (impl.Handle.IsNil) return;
            var to = new Definition(impl.Module, impl.Handle);
            if (slot.Context.MethodArgs.Length != 0 && !slot.Handle.IsNil)
            {
                var from = new Definition(slot.Module, slot.Handle);
                if (from != to && _dispatch.Add((from, to)))
                    for (int i = 0; i < slot.Context.MethodArgs.Length; i++)
                        Link(new(from, ~i), new(to, ~i), false);
            }
            if (receiver.Context.TypeArgs.Length == 0 || impl.Context.TypeArgs.Length == 0
                || impl.DeclaringClass.IsInterface || receiver.Handle.IsNil) return;
            var level = receiver;
            var owner = new Definition(level.Module, level.Handle);
            if (!_dispatch.Add((owner, to))) return;
            while (level != impl.DeclaringClass)
            {
                if (level.BaseClass is not { } parent || parent.Handle.IsNil || parent.Context.TypeArgs.Length == 0) return;
                var next = new Definition(parent.Module, parent.Handle);
                if (_dispatch.Add((owner, next)))
                {
                    var reader = level.Module.Reader;
                    var baseType = reader.GetTypeDefinition(level.Handle).BaseType;
                    if (baseType.Kind != HandleKind.TypeSpecification) return;
                    var args = reader.GetTypeSpecification((TypeSpecificationHandle)baseType)
                        .DecodeSignature(Variables.Instance, null).Children;
                    if (args.IsDefault) return;
                    List<Edge>? unused = null;
                    for (int i = 0; i < args.Length; i++) Add(owner, args[i], new(next, i), false, ref unused);
                }
                owner = next;
                level = parent;
            }
            for (int i = 0; i < impl.Context.TypeArgs.Length; i++) Link(new(owner, i), new(to, i), false);
        }

        private const int DepthLimit = 4;
        private static bool TooDeep(TypeDesc arg)
        {
            // A reference instantiation can still enter the shared body at
            // the boundary. Its next dictionary expansion fails one step later.
            int limit = arg.Kind is TypeKind.SZArray or TypeKind.MDArray
                || arg is { Kind: TypeKind.Class, Class.IsValueType: false } ? DepthLimit + 1 : DepthLimit;
            var path = new List<(Module, TypeDefinitionHandle)>();
            return Visit(arg);

            bool Visit(TypeDesc type)
            {
                int arrays = 0;
                while (type.Kind is TypeKind.SZArray or TypeKind.MDArray)
                {
                    if (++arrays > limit) return true;
                    type = type.Element!;
                }
                if (type is not { Kind: TypeKind.Class, Class: { GenericDepth: > 0 } cls }) return false;
                var def = (cls.Module, cls.Handle);
                int count = 1;
                foreach (var parent in path)
                    if (parent == def && ++count > limit) return true;
                path.Add(def);
                foreach (var child in cls.Context.TypeArgs)
                    if (Visit(child)) return true;
                path.RemoveAt(path.Count - 1);
                return false;
            }
        }

        // Read the open substitutions without materializing open specializations.
        private readonly record struct Term(int? Slot, ImmutableArray<Term> Children = default);
        private sealed class Variables : ISignatureTypeProvider<Term, object?>
        {
            internal static readonly Variables Instance = new();
            public Term GetGenericTypeParameter(object? context, int index) => new(index);
            public Term GetGenericMethodParameter(object? context, int index) => new(~index);
            public Term GetGenericInstantiation(Term type, ImmutableArray<Term> args) => new(null, args);
            public Term GetArrayType(Term element, ArrayShape shape) => GetSZArrayType(element);
            public Term GetSZArrayType(Term element) => new(null, [element]);
            public Term GetByReferenceType(Term element) => GetSZArrayType(element);
            public Term GetPointerType(Term element) => GetSZArrayType(element);
            public Term GetModifiedType(Term modifier, Term element, bool required) => element;
            public Term GetPinnedType(Term element) => element;
            public Term GetFunctionPointerType(MethodSignature<Term> signature) =>
                new(null, signature.ParameterTypes.Add(signature.ReturnType));
            public Term GetPrimitiveType(PrimitiveTypeCode code) => default;
            public Term GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte kind) => default;
            public Term GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte kind) => default;
            public Term GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte kind) =>
                reader.GetTypeSpecification(handle).DecodeSignature(this, context);
        }
    }
}
