using System;
using System.Runtime.CompilerServices;

namespace Layout.Check;

static class Outer
{
    internal static class Numbers
    {
        // The unused first overload must still occupy the unsuffixed name.
        public static int Read(string value) => value.Length;
        public static int Read() => 21;
        public static int Read(int value) => value + 12;
        public static int Écho() => 35;
    }
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Last() => 61;
    static int First() => 17;

    static unsafe int Main()
    {
        delegate*<int> first = &First;
        delegate*<int> read = &Outer.Numbers.Read;
        delegate*<int, int> add = &Outer.Numbers.Read;
        delegate*<int> echo = &Outer.Numbers.Écho;
        delegate*<int> last = &Last;
        if (first() != 17 || read() != 21 || add(8) != 20 || echo() != 35 || last() != 61)
            throw new Exception("Unexpected function pointer result");

        nuint[] addresses = [(nuint)first, (nuint)add, (nuint)echo, (nuint)read, (nuint)last];
        for (int i = 1; i < addresses.Length; i++)
            if (addresses[i - 1] >= addresses[i])
                throw new Exception("Address order mismatch at " + i);
        Console.WriteLine("Five methods in symbol order");
        return 100;
    }
}
