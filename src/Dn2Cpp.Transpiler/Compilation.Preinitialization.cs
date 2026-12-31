using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// A literal / integer, a direct floating-point store, or a relocation
// to a target CPU capability. The latter is never read on the compiler host.
internal readonly record struct InitialFieldValue(ConstValue Scalar, double? Floating = null, IsaFamily? Capability = null);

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
        NoteFoldedMethodUse(cctor);
        if (evaluator.Helpers is { } helpers)
            foreach (var method in helpers)
                NoteFoldedMethodUse(method);
        return true;
    }

    private sealed partial class ConstantEvaluator
    {
        internal readonly Dictionary<FieldInfo, InitialFieldValue>? Fields = initializer is null ? null : new();

        private ConstValue LoadStatic(Instruction op)
        {
            var field = StaticField(op);
            if (!Fields!.TryGetValue(field, out var stored))
                return field.Type.Primitive switch
                {
                    PrimitiveTypeCode.String => ConstValue.String(null),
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
                    { IsStatic: true, IsThreadStatic: false, IsLiteral: false, Type.Kind: TypeKind.Primitive } field
                || (field.Attributes & FieldAttributes.HasFieldRVA) != 0
                || owner.Module.Reader.GetFieldDefinition(field.Handle).GetCustomAttributes().Count != 0)
                throw new NotSupportedException("preinitialization requires an ordinary static field on the same type");
            return field;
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
