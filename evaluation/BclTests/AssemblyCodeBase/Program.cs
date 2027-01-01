using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
#if MANAGED_BASE_CONTRACT
    // CoreCLR RuntimeAssembly has a file URI. Only this managed base-class
    // control shares the inherited default implementation used by NativeAOT.
    private sealed class BaseAssembly : Assembly { }
#endif
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? ReadCodeBase(Assembly a) => a.CodeBase;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string? ReadEscapedCodeBase(Assembly a) => a.EscapedCodeBase;
    private static int Main()
    {
#if MANAGED_BASE_CONTRACT
        Assembly assembly = new BaseAssembly();
#else
        Assembly assembly = typeof(Program).Assembly;
#endif
        try { _ = ReadCodeBase(assembly); throw new Exception("CodeBase returned"); }
        catch (NotImplementedException) { Console.WriteLine("PASS CodeBase NotImplementedException"); }
        try { _ = ReadEscapedCodeBase(assembly); throw new Exception("EscapedCodeBase returned"); }
        catch (NotImplementedException) { Console.WriteLine("PASS EscapedCodeBase NotImplementedException"); }
        try { _ = ReadCodeBase(null!); throw new Exception("null CodeBase returned"); }
        catch (NullReferenceException) { Console.WriteLine("PASS null receiver NullReferenceException"); }
        return 0;
    }
}
