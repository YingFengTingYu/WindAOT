namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    internal string CompileStoreSocketBody()
    {
        if (Comp.StoreSocketTarget(Method) is not { } target)
        {
            Emit($"dn2cpp_throw_platform_not_supported(\"Socket.{Method.Name} is unavailable with Windows Store StreamSocket.\");");
            return RenderWrapperBody("unsupported Store socket operation");
        }
        var args = string.Join(", ", Enumerable.Range(0, target.Signature.ParameterTypes.Length).Select(i => $"a{i}"));
        Emit($"return {GuardEnteredCall(target, $"{DirectCallSym(target)}({ArgsWithRgctx(args, target)})")};");
        return RenderWrapperBody("Store TCP");
    }
}
