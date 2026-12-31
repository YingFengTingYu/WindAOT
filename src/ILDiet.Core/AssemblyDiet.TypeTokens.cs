using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    private readonly Dictionary<MethodReference, TypeReference?> _returnedTypeTokens = new();

    // Match Compilation.ReturnedTypeToken before trimming. A closed invocation
    // discovered later must not find a signature-only substitute for its body.
    private TypeReference? ReturnedTypeToken(MethodReference source)
    {
        if (source.HasThis || source.ReturnType.FullName != "System.Type") return null;
        if (_returnedTypeTokens.TryGetValue(source, out var cached)) return cached;
        return _returnedTypeTokens[source] = ReadToken();

        TypeReference? ReadToken()
        {
            if (ResolveMember(source) is not MethodDefinition
                { IsStatic: true, IsVirtual: false, IsAbstract: false, HasBody: true } producer
                || producer.Body.HasExceptionHandlers || producer.Body.CodeSize > 16)
                return null;
            var code = producer.Body.Instructions.Where(i => i.OpCode.Code != Code.Nop).ToArray();
            if (code is not [
                    { OpCode.Code: Code.Ldtoken, Operand: TypeReference type },
                    { OpCode.Code: Code.Call, Operand: MethodReference call },
                    { OpCode.Code: Code.Ret }]
                || ClassifyReflectionTarget(call)?.Op != ReflectionOp.GetTypeFromHandle
                || ResolveMember(call) is not MethodDefinition { Module.Assembly.Name.Name: "System.Private.CoreLib" or "mscorlib" })
                return null;
            // typeof(G<>) is a definition token, with no arguments to substitute.
            // A subsequent MakeGenericType supplies those at the use site.
            return type is not (TypeSpecification or GenericParameter) ? type
                : SubstituteTypeToken(type, source.DeclaringType as GenericInstanceType, source as GenericInstanceMethod);
        }
    }

    // Rebind !n and !!n in the producer's context. Arguments which are still
    // symbolic in the caller remain symbolic for the normal parameter flow.
    private TypeReference? SubstituteTypeToken(TypeReference reference, GenericInstanceType? owner,
        GenericInstanceMethod? method)
    {
        if (IsClosedAttributeType(reference)) return reference;
        if (owner is null && method is null) return null;
        if (reference is GenericParameter parameter)
        {
            var arguments = parameter.Type == GenericParameterType.Type ? owner?.GenericArguments : method?.GenericArguments;
            return arguments != null && (uint)parameter.Position < (uint)arguments.Count
                ? arguments[parameter.Position] : null;
        }
        if (reference is GenericInstanceType generic)
        {
            var closed = new GenericInstanceType(generic.ElementType);
            foreach (var argument in generic.GenericArguments)
            {
                if (SubstituteTypeToken(argument, owner, method) is not { } actual) return null;
                closed.GenericArguments.Add(actual);
            }
            return closed;
        }
        if (reference is ArrayType array && SubstituteTypeToken(array.ElementType, owner, method) is { } element)
        {
            if (array.IsVector) return new ArrayType(element);
            var closed = new ArrayType(element, array.Rank);
            for (int i = 0; i < array.Rank; i++) closed.Dimensions[i] = array.Dimensions[i];
            return closed;
        }
        return null;
    }
}
