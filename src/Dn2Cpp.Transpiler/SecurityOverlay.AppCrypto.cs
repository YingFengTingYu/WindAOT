using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Dn2Cpp;

internal sealed partial class SecurityOverlay
{
    private static MethodDefinition StaticMethod(TypeDefinition type, string name, string result, params string[] parameters)
    {
        var matches = type.Methods.Where(m => m.Name == name && m.HasBody && m.IsStatic && !m.HasGenericParameters &&
            m.ReturnType.FullName == result && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters)).ToArray();
        return matches is [var entry] ? entry : throw new InvalidDataException(
            $"Incompatible .NET 11 crypto contract at {type.FullName}::{name}({string.Join(", ", parameters)}).");
    }

    private static void ForwardStatic(MethodDefinition method, MethodDefinition target)
    {
        method.Body = new MethodBody(method);
        ILProcessor il = method.Body.GetILProcessor();
        foreach (var p in method.Parameters) il.Emit(OpCodes.Ldarg, p);
        il.Emit(OpCodes.Call, method.Module.ImportReference(target));
        il.Emit(OpCodes.Ret);
    }

    // The Windows framework uses RSABCrypt and ECDsaCng even on targets
    // without CNG. Only redirect the verified .NET 11 factories that construct
    // those providers. Keep all framework codecs, argument checks and wrappers.
    private static void PatchAppKeys(ModuleDefinition m, ModuleDefinition adapter)
    {
        var keys = Type(adapter, "WindAOT.Security.AppKeys");
        Factory("RSA");
        Factory("ECDsa");
        Factory("ECDsa", Crypto + ".ECCurve");
        Factory("ECDsa", Crypto + ".ECParameters");

        void Factory(string name, params string[] parameters)
        {
            var type = Type(m, Crypto + "." + name);
            var create = StaticMethod(type, "Create", type.FullName, parameters);
            var target = StaticMethod(keys, "Create" + name, type.FullName, parameters);
            ForwardStatic(create, target);
        }
    }
}
