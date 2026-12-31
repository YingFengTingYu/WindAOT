using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// A literal / integer, a direct floating-point store, or a relocation
// to a target CPU capability. The latter is never read on the compiler host.
internal readonly record struct InitialFieldValue(ConstValue Scalar, double? Floating = null, IsaFamily? Capability = null);

internal sealed class InitialArray(TypeDesc element, MethodInfo method, int token, int length)
{
    internal readonly TypeDesc Element = element;
    internal readonly MethodInfo Method = method;
    internal readonly int Token = token;
    internal readonly ulong[] Bits = new ulong[length];
    internal string? TypeInfo;
}

internal sealed partial class Compilation
{
    private readonly bool _preinitializeStatics;
    private HashSet<MethodInfo>? _preinitAttempts;
    private bool _preinitializedIsa;

    private bool TryPreinitialize(MethodInfo cctor)
    {
        var owner = cctor.DeclaringClass;
        if (!_preinitializeStatics || !IsUserModule(owner.Module) || owner.Name == "<Module>" || owner.GenericArity != 0
            || owner.Context.TypeArgs.Length != 0 || owner.IsInterface || owner.IsEnum || !cctor.IsPrivate
            || cctor.Handle.IsNil || Reachable.Contains(cctor) || !(_preinitAttempts ??= new()).Add(cctor)
            || owner.Methods.Count(m => m.Name == ".cctor") != 1
            || PreservesMethod(owner, cctor.Handle) || KeepsUnreachedRow(cctor))
            return false;

        // Only commit stores after interpreting the entire executed path.
        // A failed attempt leaves even the first assignment to the lazy body.
        var evaluator = new ConstantEvaluator(this, cctor);
        try
        {
            evaluator.Execute(cctor, Array.Empty<ConstValue>(), 0);
        }
        catch (NotSupportedException ex) when (!IsMustEscape(ex))
        {
            return false;
        }

        owner.PreinitializedFields = evaluator.Fields!;
        _preinitializedIsa |= owner.PreinitializedFields.Values.Any(value => value.Capability is not null);
        NoteForceEmit(owner);
        foreach (var field in owner.PreinitializedFields.Values)
        {
            if (field.Scalar.Array is not { TypeInfo: null } array)
                continue;
            // Keep the same exact SZArray identity and interface dependencies as
            // MethodCompiler.EmitNewarr. A pointer array uses a TypeSpec recipe.
            if (array.Element.Kind == TypeKind.Pointer)
            {
                var element = CppEmitter.DecodeReflectionType(this, array.Method, array.Token);
                var binding = new CppEmitter.BindingSignature(6, children: new[] { element.Binding });
                array.TypeInfo = NoteReflectionTypeToken(array.Method, array.Token, binding, "_array") + "()";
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
        return true;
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
            {
                if (value.Array is not { } array || IdentityMangle(field.Type.Element!) != IdentityMangle(array.Element))
                    throw new NotSupportedException("expected an array of the declared element type");
            }
            else
                value = Store(ScalarType(field.Type), value);
            Fields![field] = new InitialFieldValue(value);
        }

        private ConstValue LoadStatic(Instruction op)
        {
            var field = StaticField(op);
            if (!Fields!.TryGetValue(field, out var stored))
                return ScalarType(field.Type) switch
                {
                    PrimitiveTypeCode.String => ConstValue.String(null),
                    PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr => ConstValue.Native(0),
                    PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 => ConstValue.I8(0),
                    _ => Store(field.Type.Primitive, ConstValue.I4(0)),
                };
            if (stored.Floating.HasValue || stored.Capability is not null)
                throw new NotSupportedException("static field lacks a known scalar value");
            return stored.Scalar;
        }

        private FieldInfo StaticField(Instruction op)
        {
            var owner = initializer!.DeclaringClass;
            var handle = SRME.EntityHandle(op.Token);
            if (handle.Kind != HandleKind.FieldDefinition
                || owner.Fields.FirstOrDefault(f => f.Handle == (FieldDefinitionHandle)handle) is not
                    { IsStatic: true, IsThreadStatic: false, IsLiteral: false } field
                || (field.Attributes & FieldAttributes.HasFieldRVA) != 0
                || owner.Module.Reader.GetFieldDefinition(field.Handle).GetCustomAttributes().Count != 0)
                throw new NotSupportedException("preinitialization requires an ordinary static field on the same type");
            return field;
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
                if (type is { Kind: TypeKind.Pointer, IsFunctionPointer: false, Element.Kind: TypeKind.Primitive })
                    element = type;
            }
            if (element is null || ScalarType(element) is not (>= PrimitiveTypeCode.Boolean and <= PrimitiveTypeCode.UInt64
                or PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr))
                throw new NotSupportedException("unsupported constant array element type");
            return ConstValue.Vector(new InitialArray(element, method, op.Token, (int)count.Bits));
        }

        private void StoreElement(ILOpCode op, ConstValue instance, ConstValue index, ConstValue value)
        {
            if (instance.Array is not { } array || index.Kind != StackKind.I4
                || (uint)index.Bits >= (uint)array.Bits.Length)
                throw new NotSupportedException("invalid constant array store");
            var type = ScalarType(array.Element);
            var expected = type switch
            {
                PrimitiveTypeCode.Boolean or PrimitiveTypeCode.Byte or PrimitiveTypeCode.SByte => ILOpCode.Stelem_i1,
                PrimitiveTypeCode.Char or PrimitiveTypeCode.Int16 or PrimitiveTypeCode.UInt16 => ILOpCode.Stelem_i2,
                PrimitiveTypeCode.Int32 or PrimitiveTypeCode.UInt32 => ILOpCode.Stelem_i4,
                PrimitiveTypeCode.Int64 or PrimitiveTypeCode.UInt64 => ILOpCode.Stelem_i8,
                _ => ILOpCode.Stelem_i,
            };
            if (op != expected)
                throw new NotSupportedException("array store width disagrees with its element type");
            array.Bits[(int)index.Bits] = Store(type, value).Unsigned;
        }

        // Relocations and floating-point stores have no integer stack semantics.
        // Consume only a direct store and refuse to fold branches using their value.
        private bool TryStoreSpecial(MethodInfo method, Instruction op, Instruction store)
        {
            if (op.OpCode is ILOpCode.Ldc_r4 or ILOpCode.Ldc_r8)
            {
                var field = StaticField(store);
                if (field.Type.Primitive != (op.OpCode == ILOpCode.Ldc_r4 ? PrimitiveTypeCode.Single : PrimitiveTypeCode.Double)
                    || !double.IsFinite(op.FloatOperand))
                    return false;
                Fields![field] = new(default, Floating: op.FloatOperand);
                return true;
            }
            if (op.OpCode != ILOpCode.Call)
                return false;
            var handle = SRME.EntityHandle(op.Token);
            if (handle.Kind != HandleKind.MemberReference
                || CallTargetQualifiedTypeName(method.Module, handle) is not { } name
                || CoreIntrinsics.PlatformIsaFamily(name) is not { Arch: IsaArch.X86 } family
                || compilation.ResolveMethodHandle(method.Module, handle, method.Context) is not
                    { Name: "get_IsSupported", IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
                        Signature.ParameterTypes.Length: 0, Signature.ReturnType.Primitive: PrimitiveTypeCode.Boolean } getter
                || getter.DeclaringClass.PlatformIsa != family || !CoreIntrinsics.IsaLowered(family))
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
