using System.Numerics;
using System.Runtime.CompilerServices;
static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static T Generic<T>(T x) where T : IBinaryInteger<T> => T.Log10(x);
    static void Main()
    {
        ulong p = 1;
        for (int i = 0; i <= 19; ++i)
        {
            foreach (ulong x in new[] { p - 1, p, p + 1 })
            {
                Console.WriteLine($"{x}:{ulong.Log10(x)}:{Generic(x)}");
                if(x <= uint.MaxValue)
                    Console.WriteLine($"uint:{uint.Log10((uint)x)}:{Generic((uint)x)}");
                if(x <= long.MaxValue)
                    Console.WriteLine($"long:{long.Log10((long)x)}:{Generic((long)x)}");
                if(x <= int.MaxValue)
                    Console.WriteLine($"int:{int.Log10((int)x)}:{Generic((int)x)}");
                if(x <= ushort.MaxValue)
                    Console.WriteLine($"ushort:{ushort.Log10((ushort)x)}:{Generic((ushort)x)}");
                if(x <= byte.MaxValue)
                    Console.WriteLine($"byte:{byte.Log10((byte)x)}:{Generic((byte)x)}");
            }
            if(i < 19) p *= 10;
        }
        Console.WriteLine($"max:{ulong.Log10(ulong.MaxValue)}:{Generic(ulong.MaxValue)}");
        Console.WriteLine($"ptr:{nuint.Log10(nuint.MaxValue)}:{Generic(nuint.MaxValue)}");
        try { Console.WriteLine(int.Log10(-1)); } catch (ArgumentOutOfRangeException e) { Console.WriteLine(e.ParamName); }
        try { Console.WriteLine(Generic((sbyte)-1)); } catch (ArgumentOutOfRangeException e) { Console.WriteLine(e.ParamName); }
        try { Console.WriteLine(Generic(-1L)); } catch (ArgumentOutOfRangeException e) { Console.WriteLine(e.ParamName); }
    }
}
