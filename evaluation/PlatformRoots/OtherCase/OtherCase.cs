using System.Runtime.CompilerServices;

public static class OtherCase
{
    [ModuleInitializer]
    internal static void RegisterOther() => System.Console.WriteLine("Non-Windows module initialized");
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Apple() => 2;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Linux() => 3;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Bsd() => 4;
}
