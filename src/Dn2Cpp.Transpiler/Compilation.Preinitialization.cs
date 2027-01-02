using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// A constant or a relocation to a target CPU capability. The latter is
// never read on the compiler host.
internal readonly record struct InitialFieldValue(ConstValue Scalar, IsaFamily? Capability = null);

internal sealed class InitialStruct(ClassInfo type, FieldInfo? storage = null)
{
    internal readonly ClassInfo Type = type;
    internal readonly FieldInfo? Storage = storage;
    internal Dictionary<FieldInfo, ConstValue> Fields = new();
}

internal sealed record InitialMember(InitialStruct Value, FieldInfo Field);

// A managed frame slot stays live only within the evaluating call. Keep its
// storage and index so a later starg or stloc is visible through the address.
internal sealed record InitialIntegerSlot(PrimitiveTypeCode Type, ConstValue[] Values, int Index);

// An allocation site in the evaluated path. Identity is by reference even if the
// contents match. A plain System.Object has no instance data to serialize.
internal class InitialObject { }

internal sealed class InitialInstance(ClassInfo type) : InitialObject
{
    internal readonly ClassInfo Type = type;
    internal readonly Dictionary<FieldInfo, ConstValue> Fields = new();
}

internal sealed class InitialDelegate(ClassInfo type, MethodInfo method, ConstValue target) : InitialObject
{
    internal readonly ClassInfo Type = type;
    internal readonly MethodInfo Method = method;
    internal readonly ConstValue Target = target;
}

internal sealed class InitialArray(TypeDesc element, MethodInfo method, int token, int length) : InitialObject
{
    internal readonly TypeDesc Element = element;
    internal readonly MethodInfo Method = method;
    internal readonly int Token = token;
    internal readonly ulong[] Bits = new ulong[length];
    internal Dictionary<int, InitialStruct>? Structs;
    internal string? TypeInfo;
}

internal sealed partial class Compilation
{
    private readonly bool _preinitializeStatics;
    private readonly TargetCpu _targetCpu;
    private HashSet<MethodInfo>? _preinitAttempts;
    private bool _preinitializedIsa;
    private HashSet<MethodInfo>? _directStaticCalls;
    private HashSet<ClassInfo>? _directGenericStatics;

    // A reflection recipe can create concrete MethodInfo/ClassInfo rows at compile
    // time even though the constructed type only comes into existence at runtime.
    // Require evidence from direct static IL edges starting at the entry point.
    // A late edge never reconsiders a constructor already reached for runtime use.
    private bool OnDirectStaticPath(MethodInfo caller) =>
        caller == EntryPoint || _directStaticCalls?.Contains(caller) == true;

    private void NoteDirectStaticCall(MethodInfo caller, MethodInfo target)
    {
        if (target.IsStatic && !target.IsVirtual && IsUserModule(target.Module) && OnDirectStaticPath(caller)
            && target.DeclaringClass.Context.TypeArgs.Length == target.DeclaringClass.GenericArity
            && !IsCanonicalMethod(target) && !ContainsGenericVar(target.DeclaringClass)
            && !target.Context.MethodArgs.Any(ContainsGenericVar) && !IsOpenGenericMethod(target))
            (_directStaticCalls ??= new()).Add(target);
    }

    private void NoteDirectGenericStatic(MethodInfo caller, ClassInfo owner)
    {
        if (owner.GenericArity > 0 && IsUserModule(owner.Module) && OnDirectStaticPath(caller)
            && owner.IsBeforeFieldInit && owner.Context.TypeArgs.Length == owner.GenericArity
            && !ContainsCanonPlaceholder(owner) && !ContainsGenericVar(owner)
            && !owner.Context.TypeArgs.Any(ContainsCanonAny)
            && owner.Context.TypeArgs.All(t => t is { Kind: TypeKind.Class,
                Class: { GenericArity: 0, IsValueType: false, IsEnum: false } }
                or { Kind: TypeKind.Primitive, Primitive: >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.Double
                    or PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr }))
            (_directGenericStatics ??= new()).Add(owner);
    }

    internal bool MayPreinitializeGenericStatics(Module module) => _preinitializeStatics && IsUserModule(module);

    private bool CanPreinitialize(MethodInfo cctor)
    {
        var owner = cctor.DeclaringClass;
        return owner.Name != "<Module>" && (owner.GenericArity == 0 && owner.Context.TypeArgs.Length == 0
            || _directGenericStatics?.Contains(owner) == true)
            && !owner.IsInterface && !owner.IsEnum && cctor.IsPrivate
            && !cctor.Handle.IsNil && !Reachable.Contains(cctor) && owner.Methods.Count(m => m.Name == ".cctor") == 1
            && !PreservesMethod(owner, cctor.Handle) && !KeepsUnreachedRow(cctor);
    }

    private bool TryPreinitialize(MethodInfo cctor)
    {
        if (!_preinitializeStatics || !IsUserModule(cctor.Module) || !(_preinitAttempts ??= new()).Add(cctor)
            || !CanPreinitialize(cctor))
            return false;

        // A null entry is currently executing. Do not publish a nested result
        // until the root and all its dependencies succeed without a cycle.
        var plan = new Dictionary<MethodInfo, ConstantEvaluator?> { [cctor] = null };
        try
        {
            var evaluator = new ConstantEvaluator(this, cctor, plan);
            evaluator.Execute(cctor, Array.Empty<ConstValue>(), 0);
            plan[cctor] = evaluator;
        }
        catch (NotSupportedException ex) when (!IsMustEscape(ex))
        {
            return false;
        }

        // A callback publication guard is a permanent change to first-use
        // entry points. Never install one on a tentative initializer.
        if (plan.Values.Any(v => v is { RequiresCallbackPublication: true, ReadOnlyInputs: not null }))
            return false;
        foreach (var (method, result) in plan)
        {
            method.DeclaringClass.PreinitializedFields = result!.Fields!;
            if (result.ReadOnlyInputs is { } inputs)
                (_conditionalInitializers ??= new()).Add(method.DeclaringClass, (method, inputs));
        }
        foreach (var (method, result) in plan)
            CommitPreinitialization(method, result!);
        return true;
    }

    private void CommitPreinitialization(MethodInfo cctor, ConstantEvaluator evaluator)
    {
        var owner = cctor.DeclaringClass;
        _preinitializedIsa |= owner.PreinitializedFields!.Values.Any(value => value.Capability is not null);
        if (evaluator.RequiresCallbackPublication)
        {
            owner.StaticPublicationGuard = "dn2cpp_enable_native_delegate_callback_gc_registration";
            HasInitialIUnknownSlots = true;
        }
        NoteForceEmit(owner);
        foreach (var field in owner.PreinitializedFields.Values)
        {
            if (field.Scalar.Struct is { } table)
            {
                foreach (var value in table.Fields.Values)
                    if (value.MethodAddress is { } method)
                    {
                        Reach(method);
                        NoteCallableBody(method, address: true);
                    }
                continue;
            }
            if (field.Scalar.Object is InitialType { TypeInfo: null, Definition: { } key } type)
            {
                type.TypeInfo = MethodCompiler.OpenGenericDefTypeInfoExpr(this, key);
                continue;
            }
            if (field.Scalar.Object is InitialDelegate binding)
            {
                Reach(binding.Method);
                // Match MethodCompiler.NoteFtnTargetBody. Some intrinsic
                // methods have no normal IL body but still need a callable.
                NoteCallableBody(binding.Method, address: true);
                NoteReferencedType(binding.Type);
                ReachAllocatedType(binding.Type);
                if (binding.Target.Object is InitialInstance target)
                    ReachAllocatedType(target.Type);
                continue;
            }
            if (field.Scalar.Object is InitialInstance instance)
            {
                // A folded newobj still needs virtual dispatch and interface
                // metadata, exactly as an allocation reached from runtime IL.
                ReachAllocatedType(instance.Type);
                continue;
            }
            if (field.Scalar.Array is not { TypeInfo: null } array)
                continue;
            // Keep the same exact SZArray identity and interface dependencies as
            // MethodCompiler.EmitNewarr. A pointer array uses a TypeSpec recipe.
            if (array.Element.Kind == TypeKind.Pointer)
            {
                var element = CppEmitter.DecodeReflectionType(this, array.Method, array.Token);
                var signature = new CppEmitter.BindingSignature(6, children: new[] { element.Binding });
                array.TypeInfo = NoteReflectionTypeToken(array.Method, array.Token, signature, "_array") + "()";
            }
            else
            {
                NoteConstructedArrayElement(array.Element);
                array.TypeInfo = MethodCompiler.PreciseArrayTypeInfoExprOf(array.Element);
            }
            AddConservativeArraySearchType(array.Element);
        }
        NoteFoldedMethodUse(cctor);
        if (evaluator.Helpers is { } helpers)
            foreach (var method in helpers)
                NoteFoldedMethodUse(method);
    }

    private sealed partial class ConstantEvaluator
    {
        internal readonly Dictionary<FieldInfo, InitialFieldValue>? Fields = initializer is null ? null : new();

        private PrimitiveTypeCode ScalarType(TypeDesc type) => type.Kind switch
        {
            TypeKind.Primitive => type.Primitive,
            TypeKind.Pointer when initializer is not null && !type.IsFunctionPointer => PrimitiveTypeCode.UIntPtr,
            _ => throw new NotSupportedException("expected a supported scalar"),
        };

        private void StoreStatic(Instruction op, ConstValue value)
        {
            var field = StaticField(op);
            if (field.Type.Kind == TypeKind.SZArray)
                value = StoreCallValue(field.Type, value);
            else if (value is { Kind: StackKind.Struct, Struct: { } item } && field.Type.Class == item.Type)
            {
                if (Fields!.TryGetValue(field, out var previous) && previous.Scalar.Struct is { } storage)
                {
                    Spend(item.Fields.Count + 1);
                    storage.Fields = new(item.Fields);
                    value = ConstValue.Value(storage);
                }
                else
                    value = CopyValue(item, field);
            }
            else if (value.Object is InitialType type)
            {
                if (field.Type.Class is not { FullName: "System.Type", Module.AssemblyName: "System.Private.CoreLib" }
                    || type.TypeInfo is null && type.Definition is null)
                    throw new NotSupportedException("unsupported runtime type object storage");
            }
            else if (field.Type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Object })
            {
                if (value.Object is null or InitialArray or InitialInstance or InitialDelegate)
                    throw new NotSupportedException("expected a System.Object instance");
            }
            else if (value.Object is InitialDelegate binding)
            {
                if (field.Type.Class != binding.Type)
                    throw new NotSupportedException("expected a delegate of the declared type");
            }
            else if (value.Object is InitialInstance instance)
            {
                if (field.Type.Class != instance.Type)
                    throw new NotSupportedException("expected a reference of the declared class");
            }
            else
                value = Store(ScalarType(field.Type), value);
            Fields![field] = new InitialFieldValue(value);
        }

        private Dictionary<FieldInfo, InitialFieldValue> ReadOnlyFields(ClassInfo owner, int depth)
        {
            if (owner.StaticPublicationGuard is not null)
                RequireCallbackPublication();
            if (owner.PreinitializedFields is { } ready)
            {
                if (compilation._conditionalInitializers?.TryGetValue(owner, out var previous) == true)
                    InheritReadOnlyInputs(previous.Inputs);
                return ready;
            }
            if (owner.StaticCctor is not { } cctor)
                throw new NotSupportedException("dependency requires a runtime initializer");
            if (dependencies!.TryGetValue(cctor, out var prior))
            {
                if (prior is null) throw new NotSupportedException("cyclic type initialization");
                if (prior.RequiresCallbackPublication)
                    RequireCallbackPublication();
                InheritReadOnlyInputs(prior.ReadOnlyInputs);
                return prior.Fields!;
            }
            if (!compilation.CanPreinitialize(cctor))
                throw new NotSupportedException("dependency is not eligible for preinitialization");
            dependencies[cctor] = null;
            var nested = new ConstantEvaluator(compilation, cctor, dependencies) { _remaining = _remaining };
            nested.Execute(cctor, Array.Empty<ConstValue>(), depth + 1);
            _remaining = nested._remaining;
            dependencies[cctor] = nested;
            if (nested.RequiresCallbackPublication)
                RequireCallbackPublication();
            InheritReadOnlyInputs(nested.ReadOnlyInputs);
            return nested.Fields!;
        }

        private ConstValue LoadStatic(Instruction op, int depth)
        {
            var field = StaticField(op, read: true);
            bool foreign = field.DeclaringClass != initializer!.DeclaringClass;
            var fields = foreign ? ReadOnlyFields(field.DeclaringClass, depth) : Fields!;
            if (!fields.TryGetValue(field, out var stored))
                return ScalarType(field.Type) switch
                {
                    PrimitiveTypeCode.String => ConstValue.String(null),
                    PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr => ConstValue.Native(0),
                    PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 => ConstValue.I8(0),
                    PrimitiveTypeCode.Single or PrimitiveTypeCode.Double => ConstValue.Real(0),
                    _ => Store(field.Type.Primitive, ConstValue.I4(0)),
                };
            if (stored.Capability is not null)
                throw new NotSupportedException("static field lacks a known scalar value");
            // InitOnly guards a reference, not the contents of an array or
            // mutable struct. Never let speculative stores modify a dependency.
            if (foreign && (stored.Scalar.Array is not null
                || stored.Scalar.Struct is { } item && !IsFunctionTable(item.Type)))
                throw new NotSupportedException("unsupported shared mutable data");
            return stored.Scalar.Struct is { } value ? CopyValue(value) : stored.Scalar;
        }

        private ConstValue CopyValue(InitialStruct value, FieldInfo? storage = null)
        {
            Spend(value.Fields.Count + 1);
            return ConstValue.Value(new InitialStruct(value.Type, storage) { Fields = new(value.Fields) });
        }

        private ConstValue AddressStatic(Instruction op, int depth)
        {
            var field = StaticField(op, read: true);
            if (field.DeclaringClass != initializer!.DeclaringClass)
                return AddressDependency(field, depth);
            if (field.Type is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Byte })
                return ConstValue.Address(field);
            if (!Fields!.TryGetValue(field, out var stored))
            {
                if (field.Type.Class is not { IsValueType: true, GenericArity: 0 } cls
                    || cls.Module != initializer!.Module || ValueElement(cls.Module, cls.Handle, allowTable: true).Class != cls)
                    throw new NotSupportedException("expected a local numeric struct");
                Fields[field] = stored = new(ConstValue.Value(new InitialStruct(cls, field)));
            }
            return ConstValue.Address(stored.Scalar.Struct
                ?? throw new NotSupportedException("unsupported static address"));
        }

        private void FillStaticByte(ConstValue[] stack, ref int top)
        {
            // As with TypePreinit's initblk, the referenced location bounds the
            // write. An adjacent field is never part of the speculative buffer.
            if (top < 3 || stack[top - 3].StaticByte is not { } field
                || stack[top - 2].Kind != StackKind.I4 || stack[top - 1] is not { Kind: StackKind.I4, Bits: 0 or 1 })
                throw new NotSupportedException("unsupported or out-of-bounds block initialization");
            if (stack[top - 1].Bits == 1)
                Fields![field] = new InitialFieldValue(Store(PrimitiveTypeCode.Byte, stack[top - 2]));
            top -= 3;
        }

        // A constrained helper can borrow its caller's local while that
        // frame is live. Results still require a static storage address.
        private static ConstValue StructReference(ClassInfo? expected, ConstValue address, bool allowLocal)
        {
            if (address.Kind != StackKind.Ptr || address.Struct is not { } value
                || value.Type != expected || !allowLocal && value.Storage is null)
                throw new NotSupportedException("unexpected type or lifetime of managed structure reference");
            return address;
        }

        private ConstValue StoreCallValue(TypeDesc type, ConstValue value, bool allowLocal = false)
        {
            if (initializer is not null && value.FieldAddress is { Native: true } && IsAddressType(type))
                return value;
            if (initializer is not null && value is { Kind: StackKind.Struct, Struct: { } table }
                && type.Class == table.Type && IsFunctionTable(table.Type))
                return CopyValue(table);
            if (initializer is not null && type.Kind == TypeKind.ByRef)
            {
                if (value is { Kind: StackKind.Ptr, Data.Type: { } payload } && type.Element?.Class == payload)
                    return value;
                return StructReference(type.Element?.Class, value, allowLocal);
            }
            if (initializer is not null && IsReadOnlySpan(type))
            {
                if (value.Span is not { ReadOnly: true, Written: null } span
                    || span.Type.Element != type.Class!.Context.TypeArgs[0].Primitive)
                    throw new NotSupportedException("expected a readonly span with non-stack storage");
                return value;
            }
            if (initializer is not null && type.Kind == TypeKind.SZArray)
            {
                if (value.Array is not { } array || IdentityMangle(type.Element!) != IdentityMangle(array.Element))
                    throw new NotSupportedException("expected an array of the declared element type");
                return value;
            }
            return Store(ScalarType(type), value, temporary: true);
        }

        private FieldInfo StaticField(Instruction op, bool read = false)
        {
            var owner = initializer!.DeclaringClass;
            var handle = SRME.EntityHandle(op.Token);
            if (handle.Kind == HandleKind.MemberReference && owner.GenericArity > 0
                && compilation.ResolveFieldClass(initializer, handle) == owner)
            {
                // Within G<T> the token for G<T>.Field is a MemberRef on a
                // TypeSpec. Only use the unique exact field of this instance.
                var reader = owner.Module.Reader;
                var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                if (member.GetKind() != MemberReferenceKind.Field)
                    throw new NotSupportedException("expected a field reference");
                string name = reader.GetString(member.Name);
                var matches = owner.Fields.Where(f => f.Name == name).Take(2).ToArray();
                if (matches.Length != 1 || matches[0].Handle.IsNil
                    || IdentityMangle(member.DecodeFieldSignature(compilation.SigProvider, initializer.Context))
                        != IdentityMangle(matches[0].Type))
                    throw new NotSupportedException("expected a unique field of this instantiation");
                handle = matches[0].Handle;
            }
            if (handle.Kind != HandleKind.FieldDefinition)
                throw new NotSupportedException("expected a local field definition");
            var definition = owner.Module.Reader.GetFieldDefinition((FieldDefinitionHandle)handle);
            if (definition.GetDeclaringType() != owner.Handle)
            {
                if (!read
                    || compilation.GetTypeDescForDefinition(owner.Module, definition.GetDeclaringType()).Class is not
                        { GenericArity: 0 } dependency)
                    throw new NotSupportedException("expected a readonly static dependency");
                owner = dependency;
            }
            if (owner.Fields.FirstOrDefault(f => f.Handle == (FieldDefinitionHandle)handle) is not
                    { IsStatic: true, IsThreadStatic: false, IsLiteral: false } field
                || (field.Attributes & FieldAttributes.HasFieldRVA) != 0
                || !SupportedInitialFieldAttributes(owner.Module, definition))
                throw new NotSupportedException("expected an ordinary static field");
            if (owner != initializer.DeclaringClass && (definition.Attributes & FieldAttributes.InitOnly) == 0)
            {
                if (op.OpCode != ILOpCode.Ldsfld || !IsInstanceScalar(field.Type))
                    throw new NotSupportedException("expected a scalar read from a static dependency");
                RequireReadOnly(field);
            }
            return field;
        }

        private static bool IsObjectConstructor(Module module, Instruction op)
        {
            var token = SRME.EntityHandle(op.Token);
            if (token.Kind != HandleKind.MemberReference)
                return false;
            var reader = module.Reader;
            var member = reader.GetMemberReference((MemberReferenceHandle)token);
            if (member.Parent.Kind != HandleKind.TypeReference || !reader.StringComparer.Equals(member.Name, ".ctor")
                || !IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)member.Parent, "Object"))
                return false;
            var signature = reader.GetBlobReader(member.Signature);
            return signature.Length == 3 && signature.ReadByte() == 0x20 && signature.ReadByte() == 0
                && signature.ReadSignatureTypeCode() == SignatureTypeCode.Void;
        }

        private ConstValue NewDelegate(MethodInfo caller, Instruction load, Instruction create, ConstValue target)
        {
            // Preserve the ordinary ldftn binding. Never evaluate the body of
            // a method merely because the initializer takes its address.
            var module = caller.Module;
            var token = SRME.EntityHandle(load.Token);
            MethodInfo? method;
            if (target.Text is not null)
            {
                // A literal can bind a public, nonvirtual System.Object method
                // through the same CoreLib callable as an ordinary ldftn.
                if (token.Kind != HandleKind.MemberReference
                    || compilation.ResolveMethodHandle(module, token, caller.Context) is not
                        { DeclaringClass.FullName: "System.Object", Module.AssemblyName: "System.Private.CoreLib",
                            IsStatic: false, IsPublic: true } member)
                    throw new NotSupportedException("unsupported literal delegate target");
                method = member;
            }
            else if (token.Kind != HandleKind.MethodDefinition
                || !module.MethodMap.TryGetValue((MethodDefinitionHandle)token, out method)
                || method.Rva == 0 || method.DeclaringClass.IsIntrinsicType || compilation.ReplacesReachableBody(method)
                || (method.IsStatic ? target.IsTrue : target.Object is not InitialInstance receiver
                    || receiver.Type != method.DeclaringClass))
                throw new NotSupportedException("unsupported delegate binding");
            if (method.IsVirtual || method.IsAbstract || method.IsUnmanagedCallersOnly
                || method.IsRuntimeAsync || method.IsObfuscationTarget || method.InlineCppBody is not null
                || method.Name is ".ctor" or ".cctor" || method.Signature.Header.IsGeneric
                || method.DeclaringClass is not { GenericArity: 0, IsValueType: false }
                || CoreIntrinsics.TryFindCallable(method, CallableBody.Refused, out _)
                || MethodCompiler.NeedsNfiErasedAdapter(method)
                || target.Kind != StackKind.Ref)
                throw new NotSupportedException("unsupported delegate target");

            var constructor = SRME.EntityHandle(create.Token);
            if (constructor.Kind is not (HandleKind.MethodDefinition or HandleKind.MemberReference)
                || compilation.ResolveMethodHandle(module, constructor, caller.Context) is not
                    { Name: ".ctor", DeclaringClass.IsDelegate: true, Signature.ParameterTypes.Length: 2 } ctor
                || !ctor.Signature.ParameterTypes[0].IsObject
                || ctor.Signature.ParameterTypes[1].Primitive != PrimitiveTypeCode.IntPtr)
                throw new NotSupportedException("expected a managed delegate constructor");
            var type = ctor.DeclaringClass.EnsureMembers();
            var invoke = type.Methods.FirstOrDefault(m => m.Name == "Invoke" && !m.IsStatic);
            if (type.DeclaredStaticCctor is not null || invoke is null
                || invoke.Signature.ParameterTypes.Length != method.Signature.ParameterTypes.Length
                || !Exact(invoke.Signature.ReturnType, method.Signature.ReturnType))
                throw new NotSupportedException("unsupported delegate signature");
            for (int i = 0; i < invoke.Signature.ParameterTypes.Length; i++)
                if (!Exact(invoke.Signature.ParameterTypes[i], method.Signature.ParameterTypes[i]))
                    throw new NotSupportedException("delegate parameter mismatch");
            return ConstValue.Reference(new InitialDelegate(type, method, target));

            static bool Exact(TypeDesc a, TypeDesc b) => a.Kind == b.Kind && a.Kind switch
            {
                TypeKind.Primitive => a.Primitive == b.Primitive
                    && a.Primitive is >= PrimitiveTypeCode.Void and <= PrimitiveTypeCode.String,
                TypeKind.Class => a.Class is { IsValueType: false, IsEnum: false, GenericArity: 0 } cls && cls == b.Class,
                _ => false,
            };
        }

        private ConstValue NewObject(MethodInfo caller, Instruction op, ConstValue[] stack, ref int top, int depth)
        {
            var module = caller.Module;
            if (IsObjectConstructor(module, op))
                return ConstValue.Reference(new InitialObject());

            // A beforefieldinit class does not trigger its initializer on a
            // newobj. The instance constructor cannot touch any static fields.
            var token = SRME.EntityHandle(op.Token);
            if (top >= 11 && token.Kind == HandleKind.MemberReference
                && module.Reader.GetMemberReference((MemberReferenceHandle)token).Parent is
                    { Kind: HandleKind.TypeReference } guidType
                && IsRuntimeSystemTypeReference(module, (TypeReferenceHandle)guidType, "Guid")
                && compilation.ResolveMethodHandle(module, token, caller.Context) is
                    { Name: ".ctor", IsStatic: false, Signature.ReturnType.IsVoid: true,
                        DeclaringClass.FullName: "System.Guid", Module.AssemblyName: "System.Private.CoreLib" } guid)
                return NewGuid(guid, stack, ref top, depth);
            if (token.Kind != HandleKind.MethodDefinition
                || compilation.ResolveMethodHandle(module, token, caller.Context) is not
                    { Name: ".ctor", IsStatic: false, Signature.ReturnType.IsVoid: true } ctor
                || ctor.DeclaringClass is not { GenericArity: 0, IsAbstract: false, IsExplicitLayout: false } owner
                || !HasRuntimeObjectBase(owner) || owner.Module != module
                || module.Reader.GetTypeDefinition(owner.Handle).GetMethodImplementations().Count != 0
                || module.Reader.GetMethodDefinition(ctor.Handle).GetCustomAttributes().Count != 0)
                throw new NotSupportedException("unsupported instance constructor");
            int count = ctor.Signature.ParameterTypes.Length;
            Spend(owner.Fields.Count + owner.Methods.Count + count + 1);
            if (count > top || ctor.Signature.ParameterTypes.Any(t => !IsInstanceScalar(t))
                || owner.InvalidStaticCctor is not null
                || owner.Methods.Any(m => m.Name == "Finalize"
                    || m.Name == ".cctor" && m != initializer && !owner.IsBeforeFieldInit))
                throw new NotSupportedException("unsupported constructor or instance layout");
            foreach (var field in owner.Fields)
            {
                if (field.IsStatic) continue;
                var definition = module.Reader.GetFieldDefinition(field.Handle);
                if (IsInstanceScalar(field.Type) && definition.GetCustomAttributes().Count == 0) continue;
                // A reference can stay in the allocator's zero-filled slot.
                // A setter (including init), address or reflected field still
                // makes a readonly-looking slot writable.
                if (!field.IsObjectSlot || !SupportedInitialFieldAttributes(module, definition))
                    throw new NotSupportedException("unsupported instance field");
                RequireReadOnly(field);
            }
            var receiver = new InitialInstance(owner);
            var args = new ConstValue[count + 1];
            args[0] = ConstValue.Reference(receiver);
            top -= count;
            Array.Copy(stack, top, args, 1, count);
            NoteHelper(ctor);
            Execute(ctor, args, depth + 1, receiver);
            return args[0];
        }

        private static bool IsInstanceScalar(TypeDesc type) => type.Kind == TypeKind.Primitive
            && type.Primitive is >= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.Double;

        private static void StoreObjectField(InitialInstance receiver, Instruction op, ConstValue value)
        {
            var handle = SRME.EntityHandle(op.Token);
            if (handle.Kind != HandleKind.FieldDefinition || receiver.Type.Fields.FirstOrDefault(
                f => f.Handle == (FieldDefinitionHandle)handle) is not { IsStatic: false } field)
                throw new NotSupportedException("expected an instance field on the receiver");
            if (!IsInstanceScalar(field.Type))
            {
                if (value.Kind == StackKind.Ref && !value.IsTrue) return;
                throw new NotSupportedException("unsupported non-null reference in an initial object");
            }
            receiver.Fields[field] = Store(field.Type.Primitive, value);
        }

        // Limit speculative value types to non-generic local definitions.
        // Ordinary sequential numeric fields can include a checked integer
        // payload. The target compiler lays out the fields.
        private TypeDesc ValueElement(Module module, EntityHandle token, bool allowTable = false)
        {
            if (token.Kind != HandleKind.TypeDefinition)
                throw new NotSupportedException("expected a local value type definition");
            var type = compilation.GetTypeDescForDefinition(module, (TypeDefinitionHandle)token);
            if (type.Class is not { GenericArity: 0, IsByRefLike: false, IntrinsicCppName: null,
                IsIntrinsicType: false } cls || !cls.IsValueType && !cls.IsEnum)
                throw new NotSupportedException("unsupported value type");
            compilation.EnsureCompleted(cls);
            Spend(cls.Fields.Count + 1);
            if (cls.IsEnum)
            {
                if (cls.EnumUnderlying is < PrimitiveTypeCode.SByte or > PrimitiveTypeCode.UInt64)
                    throw new NotSupportedException("unsupported enum underlying type");
                return type;
            }
            bool table = allowTable && (IsFunctionTable(cls) || IsComEntryTable(cls));
            if (cls.IsExplicitLayout || cls.IsAutoLayout || cls.InlineArrayLength > 0
                || cls.Methods.Any(m => m.Name == ".cctor")
                || cls.Fields.Any(f => !f.IsStatic && ((!table && !IsInstanceScalar(f.Type) && PayloadSize(f.Type) is null)
                    || module.Reader.GetFieldDefinition(f.Handle).GetCustomAttributes().Any(h =>
                        AttributeTypeName(module.Reader, module.Reader.GetCustomAttribute(h)) is not
                            ("System.Runtime.CompilerServices.CompilerGeneratedAttribute"
                            or "System.Diagnostics.DebuggerBrowsableAttribute")))))
                throw new NotSupportedException("unsupported value type layout");
            return type;
        }

        private static InitialStruct AddressedLocal(Module module, ConstValue address, Instruction op)
        {
            if (address.Kind != StackKind.Ptr || address.Struct is not { } local || local.Type.Module != module
                || local.Type.IsEnum || op.OpCode == ILOpCode.Initobj && SRME.EntityHandle(op.Token) != local.Type.Handle)
                throw new NotSupportedException("expected an address of the declared local type");
            return local;
        }

        private static InitialMember StructField(Module module, Instruction op, ConstValue address)
        {
            var local = AddressedLocal(module, address, op);
            var handle = SRME.EntityHandle(op.Token);
            if (handle.Kind != HandleKind.FieldDefinition || local.Type.Fields.FirstOrDefault(
                f => f.Handle == (FieldDefinitionHandle)handle) is not { IsStatic: false } field)
                throw new NotSupportedException("expected an ordinary instance field");
            return new InitialMember(local, field);
        }

        private static InitialMember IndirectField(ConstValue address, ILOpCode op)
        {
            if (address.Member is not { } member)
                throw new NotSupportedException("expected an address of a numeric field");
            bool compatible = member.Field.Type.Primitive switch
            {
                PrimitiveTypeCode.Boolean or PrimitiveTypeCode.Byte => op is ILOpCode.Ldind_u1 or ILOpCode.Stind_i1,
                PrimitiveTypeCode.SByte => op is ILOpCode.Ldind_i1 or ILOpCode.Stind_i1,
                PrimitiveTypeCode.Char or PrimitiveTypeCode.UInt16 => op is ILOpCode.Ldind_u2 or ILOpCode.Stind_i2,
                PrimitiveTypeCode.Int16 => op is ILOpCode.Ldind_i2 or ILOpCode.Stind_i2,
                PrimitiveTypeCode.Int32 or PrimitiveTypeCode.UInt32 => op is ILOpCode.Ldind_i4 or ILOpCode.Ldind_u4 or ILOpCode.Stind_i4,
                PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 => op is ILOpCode.Ldind_i8 or ILOpCode.Stind_i8,
                PrimitiveTypeCode.Single => op is ILOpCode.Ldind_r4 or ILOpCode.Stind_r4,
                PrimitiveTypeCode.Double => op is ILOpCode.Ldind_r8 or ILOpCode.Stind_r8,
                _ => false,
            };
            return compatible ? member : throw new NotSupportedException("indirect access type mismatch");
        }

        private static ConstValue LoadInteger(InitialIntegerSlot slot, ILOpCode op)
        {
            var target = op switch
            {
                ILOpCode.Ldind_i1 => PrimitiveTypeCode.SByte,
                ILOpCode.Ldind_u1 => PrimitiveTypeCode.Byte,
                ILOpCode.Ldind_i2 => PrimitiveTypeCode.Int16,
                ILOpCode.Ldind_u2 => PrimitiveTypeCode.UInt16,
                ILOpCode.Ldind_i4 or ILOpCode.Ldind_u4 => PrimitiveTypeCode.Int32,
                ILOpCode.Ldind_i8 => PrimitiveTypeCode.Int64,
                _ => throw new NotSupportedException("expected an integer load"),
            };
            // A same-width load changes only the extension to stack width.
            // Narrower reads would need the target's byte order.
            if (MethodCompiler.PrimitiveByteWidth(slot.Type) != MethodCompiler.PrimitiveByteWidth(target))
                throw new NotSupportedException("indirect load width mismatch");
            return Store(target, slot.Values[slot.Index]);
        }

        private static void StoreInstanceField(InitialMember member, ConstValue value)
        {
            if (member.Field.Type.IsFunctionPointer)
            {
                StoreFunctionSlot(member, value);
                return;
            }
            member.Value.Fields[member.Field] = value is { Kind: StackKind.Struct, Data.Type: { } type }
                && type == member.Field.Type.Class ? value : Store(member.Field.Type.Primitive, value);
        }

        private static ConstValue ReadInstanceField(InitialMember member)
        {
            var (instance, field) = member;
            if (field.Type.Kind != TypeKind.Primitive)
                throw new NotSupportedException("unsupported nested field read");
            return instance.Fields.TryGetValue(field, out var value) ? value : field.Type.Primitive switch
            {
                PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 => ConstValue.I8(0),
                PrimitiveTypeCode.Single or PrimitiveTypeCode.Double => ConstValue.Real(0),
                _ => ConstValue.I4(0),
            };
        }

        private ConstValue NewArray(MethodInfo method, Instruction op, ConstValue count)
        {
            // Match TypePreinit's per-array limit and charge allocations to the
            // shared evaluation budget even if a loop drops each object.
            if (count.Kind != StackKind.I4 || count.Bits is < 0 or > 8192)
                throw new NotSupportedException("unsupported constant array length");
            Spend((int)count.Bits + 1);
            var module = method.Module;
            var handle = SRME.EntityHandle(op.Token);
            TypeDesc? element = null;
            if (handle.Kind == HandleKind.TypeReference)
            {
                var reference = (TypeReferenceHandle)handle;
                string name = module.Reader.GetString(module.Reader.GetTypeReference(reference).Name);
                if (IsRuntimeSystemTypeReference(module, reference, name))
                    element = WellKnownPrimitive("System." + name);
            }
            else if (handle.Kind == HandleKind.TypeSpecification)
            {
                var type = module.Reader.GetTypeSpecification((TypeSpecificationHandle)handle)
                    .DecodeSignature(compilation.SigProvider, method.Context);
                if (type is { Kind: TypeKind.Pointer, IsFunctionPointer: false, Element.Kind: TypeKind.Primitive }
                    || count.Bits == 0 && IsConcreteReference(type))
                    element = type;
            }
            else if (handle.Kind == HandleKind.TypeDefinition)
            {
                var type = compilation.GetTypeDescForDefinition(module, (TypeDefinitionHandle)handle);
                element = count.Bits == 0 && IsConcreteReference(type) ? type : ValueElement(module, handle);
            }
            if (element is null || element.Kind != TypeKind.Class
                && ScalarType(element) is not (>= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.UInt64
                or PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr))
                throw new NotSupportedException("unsupported constant array element type");
            return ConstValue.Reference(new InitialArray(element, method, op.Token, (int)count.Bits));

            // A zero-length reference array contains no GC slots.
            static bool IsConcreteReference(TypeDesc type) =>
                type is { Kind: TypeKind.Class, Class: { GenericArity: 0, IsValueType: false, IsEnum: false,
                    IsIntrinsicType: false, IntrinsicCppName: null } } && !ContainsCanonPlaceholder(type);
        }

        private static PrimitiveTypeCode IntegerElement(InitialArray array) => array.Element switch
        {
            { Kind: TypeKind.Primitive } type => type.Primitive,
            { Class.IsEnum: true } type => type.Class.EnumUnderlying,
            _ => throw new NotSupportedException("expected an integer vector"),
        };

        private void InitializeArray(MethodInfo method, Instruction token, Instruction call, ConstValue instance)
        {
            var module = method.Module;
            var field = SRME.EntityHandle(token.Token);
            if (instance.Array is not { } array || field.Kind != HandleKind.FieldDefinition
                || MethodCompiler.PrimitiveByteWidth(IntegerElement(array)) is not { } width
                || compilation.ResolveMethodHandle(module, SRME.EntityHandle(call.Token), method.Context) is not
                    { Name: "InitializeArray", IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
                        DeclaringClass.FullName: "System.Runtime.CompilerServices.RuntimeHelpers",
                        Signature.ParameterTypes.Length: 2, Signature.ReturnType.Primitive: PrimitiveTypeCode.Void })
                throw new NotSupportedException("unsupported field token use");
            var definition = module.Reader.GetFieldDefinition((FieldDefinitionHandle)field);
            if ((definition.Attributes & FieldAttributes.Static) == 0 || definition.GetRelativeVirtualAddress() == 0)
                throw new NotSupportedException("expected a static RVA field");
            Spend(array.Bits.Length);
            var data = MethodCompiler.FieldRvaBlob(compilation, method, (FieldDefinitionHandle)field, width * array.Bits.Length);
            CopyRvaData(array, width, data);
        }

        private static void CopyRvaData(InitialArray array, int width, byte[] data)
        {
            // Metadata stores the initializer bytes in little-endian order.
            for (int i = 0; i < array.Bits.Length; i++)
            {
                ulong bits = 0;
                for (int j = 0; j < width; j++)
                    bits |= (ulong)data[i * width + j] << (8 * j);
                array.Bits[i] = bits;
            }
        }

        private static InitialArray CheckIndex(ConstValue instance, ConstValue index)
        {
            if (instance.Array is not { } array || index.Kind != StackKind.I4
                || (uint)index.Bits >= (uint)array.Bits.Length)
                throw new NotSupportedException("invalid constant array access");
            return array;
        }

        private static ConstValue LoadElement(ILOpCode op, ConstValue instance, ConstValue index)
        {
            var array = CheckIndex(instance, index);
            var bits = unchecked((long)array.Bits[(int)index.Bits]);
            return (MethodCompiler.PrimitiveByteWidth(IntegerElement(array)), op) switch
            {
                (1, ILOpCode.Ldelem_i1) => ConstValue.I4(unchecked((sbyte)bits)),
                (1, ILOpCode.Ldelem_u1) => ConstValue.I4(unchecked((byte)bits)),
                (2, ILOpCode.Ldelem_i2) => ConstValue.I4(unchecked((short)bits)),
                (2, ILOpCode.Ldelem_u2) => ConstValue.I4(unchecked((ushort)bits)),
                (4, ILOpCode.Ldelem_i4 or ILOpCode.Ldelem_u4) => ConstValue.I4(bits),
                (8, ILOpCode.Ldelem_i8) => ConstValue.I8(bits),
                _ => throw new NotSupportedException("unsupported constant array load"),
            };
        }

        private static void StoreElement(Module module, Instruction op, ConstValue instance, ConstValue index, ConstValue value)
        {
            var array = CheckIndex(instance, index);
            if (op.OpCode == ILOpCode.Stelem && value is { Kind: StackKind.Struct, Struct: { } item }
                && item.Type == array.Element.Class && !item.Type.IsEnum && item.Type.Module == module
                && SRME.EntityHandle(op.Token) == item.Type.Handle)
            {
                (array.Structs ??= new())[(int)index.Bits] = item;
                return;
            }
            var type = array.Element.Kind == TypeKind.Pointer ? PrimitiveTypeCode.UIntPtr : IntegerElement(array);
            var expected = type switch
            {
                PrimitiveTypeCode.Boolean or PrimitiveTypeCode.Byte or PrimitiveTypeCode.SByte => ILOpCode.Stelem_i1,
                PrimitiveTypeCode.Char or PrimitiveTypeCode.Int16 or PrimitiveTypeCode.UInt16 => ILOpCode.Stelem_i2,
                PrimitiveTypeCode.Int32 or PrimitiveTypeCode.UInt32 => ILOpCode.Stelem_i4,
                PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 => ILOpCode.Stelem_i8,
                _ => ILOpCode.Stelem_i,
            };
            if (op.OpCode != expected)
                throw new NotSupportedException("array store width disagrees with its element type");
            array.Bits[(int)index.Bits] = Store(type, value).Unsigned;
        }

        // A runtime capability relocation can only be used for a direct store.
        // Never use feature flags from the machine running the compiler.
        private bool TryStoreCapability(MethodInfo method, Instruction op, Instruction store)
        {
            if (op.OpCode != ILOpCode.Call)
                return false;
            var handle = SRME.EntityHandle(op.Token);
            if (handle.Kind != HandleKind.MemberReference
                || CallTargetQualifiedTypeName(method.Module, handle) is not { } name
                || CoreIntrinsics.PlatformIsaFamily(name) is not { } family
                || compilation.ResolveMethodHandle(method.Module, handle, method.Context) is not
                    { Name: "get_IsSupported", IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
                        Signature.ParameterTypes.Length: 0, Signature.ReturnType.Primitive: PrimitiveTypeCode.Boolean } getter
                || getter.DeclaringClass.PlatformIsa != family)
                return false;

            // As in NativeAOT's HardwareIntrinsicHelpers, an intrinsic from
            // another architecture is never available. The generated ISA
            // tokens are constant zero on those targets, even under a mask.
            var cpu = compilation._targetCpu;
            if (cpu != TargetCpu.Auto && family.Arch switch
                {
                    IsaArch.X86 => cpu is not (TargetCpu.X86 or TargetCpu.X64),
                    IsaArch.Arm => cpu is not (TargetCpu.Arm32 or TargetCpu.Arm64 or TargetCpu.Armv7k or TargetCpu.Arm64_32 or TargetCpu.Armv5 or TargetCpu.Armv6),
                    _ => false,
                })
            {
                StoreStatic(store, ConstValue.I4(0));
                return true;
            }
            if (family.Arch != IsaArch.X86 || !CoreIntrinsics.IsaLowered(family))
                return false;

            // NativeAOT InstructionSetHelpers.ConfigureInstructionSetSupport:
            // the x86-64-v2 baseline is known, AVX families are outside the
            // default optimistic set. Leave opportunistic instructions lazy.
            // WindAOT supports older CPUs and a narrowing mask, so relocate to
            // the image's own feature token after CPU detection in either case.
            var root = family;
            while (root.Enclosing is { } parent)
                root = parent;
            const string prefix = "System.Runtime.Intrinsics.X86.";
            var isa = root.QualifiedName[prefix.Length..];
            if (isa is not ("X86Base" or "Sse" or "Sse2" or "Sse3" or "Ssse3" or "Sse41" or "Sse42" or "Popcnt")
                && !isa.StartsWith("Avx", StringComparison.Ordinal))
                return false;
            var target = StaticField(store);
            if (target.Type.Primitive != PrimitiveTypeCode.Boolean)
                return false;
            Fields![target] = new(default, Capability: family);
            return true;
        }
    }
}
