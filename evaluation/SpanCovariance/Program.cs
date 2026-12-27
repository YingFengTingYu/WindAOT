using System.Runtime.CompilerServices;

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Check(object[] values)
    {
        ReadOnlySpan<object> readable = values;
        Console.WriteLine(readable.Length);
        try { Span<object> write = values; Console.WriteLine(write.Length); }
        catch (ArrayTypeMismatchException e) { Console.WriteLine(e.HResult); }
        try { Console.WriteLine(values.AsSpan(0, values.Length).Length); }
        catch (ArrayTypeMismatchException) { Console.WriteLine("slice"); }
        if (values.Length == 0) return;
        try
        {
            ref var slot = ref values[0];
            slot = new object();
            Console.WriteLine("write");
        }
        catch (ArrayTypeMismatchException) { Console.WriteLine("address"); }
    }

    private static void Main()
    {
        Check(new string[1]);
        Check(Array.Empty<string>());
        Check(new object[1]);
        Check(Array.Empty<object>());
    }
}
