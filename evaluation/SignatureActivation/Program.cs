using System;
using System.Runtime.CompilerServices;

static class Program
{
    public struct Empty { }
    public struct Cell { }
    public delegate int Factory();

    public static void Register(Factory callback, Empty argument, Cell[] cells) { }
    public static int Run() => 29;

    static int Main()
    {
        var parameters = typeof(Program).GetMethod(nameof(Register)).GetParameters();
        var callback = typeof(Program).GetMethod(nameof(Run)).CreateDelegate(parameters[0].ParameterType);
        if (callback.GetType() != parameters[0].ParameterType || (int)callback.DynamicInvoke() != 29)
            throw new Exception("delegate activation");
        byte value = 0;
        var empty = RuntimeHelpers.Box(ref value, parameters[1].ParameterType.TypeHandle);
        if (empty.GetType() != parameters[1].ParameterType)
            throw new Exception("value activation");
        var vector = parameters[2].ParameterType;
        var array = Array.CreateInstanceFromArrayType(vector, 1);
        if (array.GetType() != vector || array.Length != 1)
            throw new Exception("array activation");
        Console.WriteLine("PASS activation from public method signatures");
        return 100;
    }
}
