namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    internal string CompileWindowsDnsBody()
    {
        if (Comp.WindowsDnsTarget(Method) is not { } target)
        {
            Emit($"dn2cpp_throw_platform_not_supported(\"{Method.DeclaringClass.Name}.{Method.Name} is unavailable in the selected Windows app model.\");");
            return RenderWrapperBody("unavailable WinRT DNS operation");
        }
        var args = string.Join(", ", Enumerable.Range(0, Method.Signature.ParameterTypes.Length).Select(i => $"a{i}"));
        Emit($"return {GuardEnteredCall(target, $"{DirectCallSym(target)}({ArgsWithRgctx(args, target)})")};");
        return RenderWrapperBody("WinRT forward DNS");
    }
}
