using System;
using System.Reflection;

static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        var repeat = typeof(string).GetConstructor([typeof(char), typeof(int)])!;
        Check((string)repeat.Invoke(['x', 3]) == "xxx", "repeat");
        var copy = typeof(string).GetConstructor([typeof(char[])])!;
        char[] buffer = ['a', 'b', '\0', 'd'];
        string value = (string)copy.Invoke([buffer]);
        buffer[0] = 'X';
        Check(value == "ab\0d", "copy array");
        var slice = typeof(string).GetConstructor([typeof(char[]), typeof(int), typeof(int)])!;
        Check(slice.DeclaringType == typeof(string) && slice.GetParameters()[0].ParameterType == typeof(char[]),
            "constructor metadata");
        Check((string)slice.Invoke([buffer, 1, 2]) == "b\0", "copy range");
        var cached = ConstructorInvoker.Create(slice);
        Check((string)cached.Invoke(buffer, 0, 2) == "Xb", "cached range");
        bool wrapped = false;
        try { slice.Invoke([buffer, -1, 2]); }
        catch (TargetInvocationException e) when (e.InnerException is ArgumentOutOfRangeException) { wrapped = true; }
        Check(wrapped, "wrapped bounds check");
        bool direct = false;
        try { cached.Invoke(buffer, -1, 2); }
        catch (ArgumentOutOfRangeException) { direct = true; }
        Check(direct, "cached bounds check");
        return 100;
    }
}
