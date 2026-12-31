using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    private sealed partial class ConstantEvaluator
    {
        private MethodInfo? InitializerCall(MethodInfo caller, EntityHandle token)
        {
            var module = caller.Module;
            if (token.Kind == HandleKind.MethodDefinition)
                return module.MethodMap.GetValueOrDefault((MethodDefinitionHandle)token);
            if (token.Kind != HandleKind.MethodSpecification
                || module.Reader.GetMethodSpecification((MethodSpecificationHandle)token).Method.Kind != HandleKind.MethodDefinition
                || compilation.ResolveMethodHandle(module, token, caller.Context) is not
                    { IsStatic: true, IsVirtual: false, DeclaringClass.GenericArity: 0, Context.MethodArgs: [var argument] } method
                || method.Module != module || method.Handle.IsNil
                || argument.Class is not { IsValueType: true, IsEnum: false, GenericArity: 0 } self
                || self.Module != module || self.Handle.IsNil || ValueElement(module, self.Handle).Class != self)
                return null;
            var parameters = module.Reader.GetMethodDefinition(method.Handle).GetGenericParameters();
            if (compilation.GenericArgumentsAdmit(module, parameters, method.Context.TypeArgs, method.Context.MethodArgs) != true)
                return null;
            foreach (var parameter in parameters)
                if (module.Reader.GetGenericParameter(parameter).GetCustomAttributes().Count != 0)
                    return null;
            return method;
        }

        private MethodInfo ResolveConstrainedCall(MethodInfo caller, Instruction prefix, Instruction call)
        {
            Spend(1);
            var module = caller.Module;
            var token = SRME.EntityHandle(call.Token);
            if (caller.Context.MethodArgs is not [{ Class: { } self }]
                || compilation.ResolveTypeTokenForScan(module, SRME.EntityHandle(prefix.Token), caller.Context)?.Class != self
                || token.Kind != HandleKind.MethodDefinition
                || !module.MethodMap.TryGetValue((MethodDefinitionHandle)token, out var slot)
                || slot is not { IsVirtual: true, DeclaringClass: { IsInterface: true, GenericArity: 0 } owner }
                || slot.IsStatic != (call.OpCode == ILOpCode.Call)
                || GenericParameterCount(slot) != 0 || owner.DeclaredStaticCctor is not null || !self.Interfaces.Contains(owner))
                throw new NotSupportedException("expected a direct local interface constraint");

            // Use the dispatch resolver's exact implementation, including a
            // static default. An instance method must run directly on the
            // unboxed value. An interface default may need a boxed receiver.
            var target = compilation.MapInterfaceImplementation(self, owner, slot);
            if (target is not { IsAbstract: false, ConstantMode: ConstantMode.None }
                || target.IsStatic != slot.IsStatic || target.Module != module
                || target.DeclaringClass != self && !(slot.IsStatic && target == slot)
                || GenericParameterCount(target) != 0
                || IdentityMangle(slot.Signature.ReturnType) != IdentityMangle(target.Signature.ReturnType)
                || !slot.Signature.ParameterTypes.Select(IdentityMangle)
                    .SequenceEqual(target.Signature.ParameterTypes.Select(IdentityMangle)))
                throw new NotSupportedException("expected a unique constrained implementation");
            NoteHelper(slot);
            return target;
        }
    }
}
