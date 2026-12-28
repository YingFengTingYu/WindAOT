using System.Runtime.CompilerServices;


public static class CallbackCase
{
    static int _value;
    [ModuleInitializer]
    internal static void RegisterCallback() => _value = 42;
    public static int Unused() => 3;
    public static int NativeRead() => _value;
}
