using System.Runtime.CompilerServices;

public static class WindowsCase
{
    static int _value;
    [ModuleInitializer]
    internal static void RegisterWindows() => _value = 1;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Load() => _value;
}
