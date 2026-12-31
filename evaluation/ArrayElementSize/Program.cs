using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[StructLayout(LayoutKind.Sequential, Size = 65535)]
struct Fits { public byte First; }

[StructLayout(LayoutKind.Sequential, Size = 65536)]
struct TooLarge { public byte First; }

[InlineArray(8192)]
struct Buffer<T> { T element; }

[InlineArray(32768)]
struct LargeBuffer { long element; }

static class Program
{
    static int entered;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Create()
    {
        entered++;
        try { GC.KeepAlive(new TooLarge[0]); }
        catch (TypeLoadException) { entered++; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CreateRectangular()
    {
        entered++;
        GC.KeepAlive(new TooLarge[1, 1]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CreateLargeBuffer()
    {
        entered++;
        GC.KeepAlive(new LargeBuffer[1]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Array Make<T>() => new Buffer<T>[1];

    static void Verify(Action test)
    {
        try { test(); }
        catch (TypeLoadException)
        {
            if (entered != 0) throw new Exception("Array import ran the method");
            return;
        }
        throw new Exception("Missing TypeLoadException");
    }

    static int Main()
    {
        if (new Fits[2].Length != 2 || Make<int>().Length != 1)
            throw new Exception("Admissible sizes");
        Verify(Create);
        Verify(CreateRectangular);
        Verify(CreateLargeBuffer);

        var method = typeof(Program).GetMethod(nameof(Make))!.MakeGenericMethod(typeof(object));
        try
        {
            var result = (Array)method.Invoke(null, null)!;
            if (IntPtr.Size == 8 || result.Length != 1)
                throw new Exception("Reference storage size");
        }
        catch (TargetInvocationException e) when (e.InnerException is TypeLoadException && IntPtr.Size == 8) { }

        Console.WriteLine("PASS array component size");
        return 100;
    }
}
