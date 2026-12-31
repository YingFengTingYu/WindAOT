using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed class InitialType(string? typeInfo, string? definition, bool? isValueType) : InitialObject
{
    internal string? TypeInfo = typeInfo;
    internal readonly string? Definition = definition;
    internal readonly bool? IsValueType = isValueType;
}

internal sealed partial class Compilation
{
    // Intern across evaluators, including readonly field dependencies, just as
    // the runtime maps each exact handle to a single System.Type instance.
    private Dictionary<(TypeKind, PrimitiveTypeCode, string?), InitialType>? _initialTypes;

    private sealed partial class ConstantEvaluator
    {
        private ConstValue TypeFromHandle(MethodInfo caller, Instruction token, Instruction call)
        {
            var module = caller.Module;
            var handle = SRME.EntityHandle(token.Token);
            if (compilation.ResolveMethodHandle(module, SRME.EntityHandle(call.Token), caller.Context) is not
                { Name: "GetTypeFromHandle", IsStatic: true, Module.AssemblyName: "System.Private.CoreLib",
                    DeclaringClass.FullName: "System.Type", Signature.ReturnType.Class.FullName: "System.Type",
                    Signature.ParameterTypes: [{ Class.FullName: "System.RuntimeTypeHandle" }] })
                throw new NotSupportedException("expected Type.GetTypeFromHandle");

            var type = compilation.ResolveTypeTokenForScan(module, handle, caller.Context);
            // A TypeRef resolves to its CoreLib ClassInfo, while an argument
            // substituted into a TypeSpec can already use a primitive code.
            if (type is null || ContainsCanonPlaceholder(type) || ContainsCanonAny(type) || ContainsGenericVar(type))
                throw new NotSupportedException("expected a concrete type handle");
            if (type.Class is { Module.AssemblyName: "System.Private.CoreLib" } cls)
                type = WellKnownPrimitive(cls.FullName) ?? type;
            string? definition = null, typeInfo = null;
            bool? isValueType = null;
            PrimitiveTypeCode primitive = default;
            if (type is { Kind: TypeKind.Primitive } && MethodCompiler.TypeInfoExprOf(type) is { } symbol
                && handle.Kind != HandleKind.TypeDefinition)
            {
                primitive = type.Primitive;
                typeInfo = symbol;
                isValueType = primitive is not (PrimitiveTypeCode.String or PrimitiveTypeCode.Object);
            }
            else if (type is { Kind: TypeKind.Pointer, IsFunctionPointer: false, Element.Kind: TypeKind.Primitive })
            {
                // A pointer predicate needs no runtime TypeSpec recipe.
                primitive = type.Element.Primitive;
                isValueType = false;
            }
            else if (type is { Kind: TypeKind.Template } && type.TemplateModule == module
                && handle.Kind == HandleKind.TypeDefinition && compilation.OpenGenericDefinitionKey(type) is { } key)
                definition = key;
            else
                throw new NotSupportedException("unsupported type handle");

            var types = compilation._initialTypes ??= new();
            var identity = (type.Kind, primitive, definition);
            if (!types.TryGetValue(identity, out var value))
                types.Add(identity, value = new InitialType(typeInfo, definition, isValueType));
            return ConstValue.Reference(value);
        }

        private ConstValue TypePredicate(MethodInfo caller, Instruction call, ConstValue[] stack, ref int top)
        {
            if (compilation.ResolveMethodHandle(caller.Module, SRME.EntityHandle(call.Token), caller.Context) is not
                { Module.AssemblyName: "System.Private.CoreLib", DeclaringClass.FullName: "System.Type",
                    Signature.ReturnType.Primitive: PrimitiveTypeCode.Boolean } method
                || top == 0 || stack[--top].Object is not InitialType right)
                throw new NotSupportedException("expected a System.Type predicate");
            if (method is { Name: "get_IsValueType", IsStatic: false, Signature.ParameterTypes.Length: 0 }
                && right.IsValueType is bool value)
                return ConstValue.I4(value ? 1 : 0);
            if (method is { Name: "op_Equality", IsStatic: true,
                Signature.ParameterTypes: [{ Class.FullName: "System.Type" }, { Class.FullName: "System.Type" }] }
                && call.OpCode == ILOpCode.Call && top > 0 && stack[--top].Object is InitialType left)
                return ConstValue.I4(left == right ? 1 : 0);
            throw new NotSupportedException("unsupported System.Type predicate");
        }
    }
}
