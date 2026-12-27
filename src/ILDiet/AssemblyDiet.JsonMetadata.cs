using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Dn2Cpp;

internal sealed partial class AssemblyDiet
{
    private readonly HashSet<TypeDefinition> _jsonDataTypes = new();

    // Reflection over a boxed DTO can enter a getter even though no IL call
    // references it. Use the original operand list before bodies become stubs.
    private void PreserveJsonMetadata(MethodDefinition caller, BodyDeps body)
    {
        if (!IsStripped(caller.DeclaringType)) return;
        bool dynamicValues = false;
        foreach (var (operand, op, instruction) in body.Operands)
        {
            if (op != Code.Call || operand is not MethodReference call
                || call.Name is not ("Serialize" or "Deserialize" or "SerializeToElement" or "SerializeToNode" or "SerializeToUtf8Bytes")
                || call.DeclaringType.FullName != "System.Text.Json.JsonSerializer"
                || !call.Parameters.Any(p => p.ParameterType.FullName == "System.Text.Json.JsonSerializerOptions")
                || Resolve(call.DeclaringType)?.Module.Assembly.Name.Name != "System.Text.Json") continue;
            TypeReference root;
            if (call is GenericInstanceMethod { GenericArguments.Count: 1 } generic)
                root = generic.GenericArguments[0];
            else if (call.Parameters.Count >= 2 && call.Parameters[^2].ParameterType.FullName == "System.Type"
                && instruction.Previous?.OpCode.Code is Code.Ldnull or Code.Ldsfld
                    or Code.Ldarg or Code.Ldarg_S or Code.Ldarg_0 or Code.Ldarg_1 or Code.Ldarg_2 or Code.Ldarg_3
                    or Code.Ldloc or Code.Ldloc_S or Code.Ldloc_0 or Code.Ldloc_1 or Code.Ldloc_2 or Code.Ldloc_3
                && instruction.Previous?.Previous is { OpCode.Code: Code.Call,
                    Operand: MethodReference { Name: "GetTypeFromHandle", DeclaringType.FullName: "System.Type" },
                    Previous: { OpCode.Code: Code.Ldtoken, Operand: TypeReference declared } })
                root = declared;
            else continue;
            PreserveJsonType(root);
            dynamicValues |= HasObject(root);
        }
        if (!dynamicValues) return;
        foreach (var (operand, op, _) in body.Operands)
        {
            if (op == Code.Newobj && operand is MethodReference ctor)
                PreserveJsonType(ctor.DeclaringType);
            if (op is Code.Box or Code.Newarr && operand is TypeReference type)
                PreserveJsonType(type);
        }

        static bool HasObject(TypeReference type) => type.MetadataType == MetadataType.Object || type is GenericParameter
            || type is ArrayType array && HasObject(array.ElementType)
            || type is GenericInstanceType closed && closed.GenericArguments.Any(HasObject);
    }

    private void PreserveJsonType(TypeReference reference)
    {
        Spend();
        if (reference is GenericParameter) return;
        if (reference is ArrayType array)
        {
            PreserveJsonType(array.ElementType);
            return;
        }
        if (reference is GenericInstanceType closed)
            foreach (var arg in closed.GenericArguments) PreserveJsonType(arg);
        if (reference is TypeSpecification and not GenericInstanceType ||
            Resolve(reference) is not { } type || !IsStripped(type) || !_jsonDataTypes.Add(type)) return;
        MarkType(type);
        foreach (var ctor in type.Methods)
            if (ctor.IsPublic && ctor.IsConstructor && !ctor.IsStatic) MarkReflectedAccessor(ctor);
        foreach (var property in type.Properties)
        {
            bool get = property.GetMethod is { IsPublic: true, IsStatic: false };
            bool set = property.SetMethod is { IsPublic: true, IsStatic: false };
            if (!(get || set) || property.HasParameters) continue;
            MarkProperty(property, get, set);
            PreserveJsonType(property.PropertyType);
        }
        foreach (var field in type.Fields)
        {
            if (!field.IsPublic || field.IsStatic) continue;
            MarkField(field);
            PreserveJsonType(field.FieldType);
        }
        if (type.BaseType != null) PreserveJsonType(type.BaseType);
    }
}
