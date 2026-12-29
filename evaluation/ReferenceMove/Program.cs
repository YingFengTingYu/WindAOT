using System;
using System.Runtime.CompilerServices;

// Mono's Buffer uses an element count and a type handle. CoreCLR passes
// a byte count. In both cases the managed operation has memmove semantics.
class Program
{
    sealed class Value(int id)
    {
        internal readonly int Id = id;
    }

    readonly struct Pair(Value first, long stamp, Value second)
    {
        internal readonly Value First = first;
        internal readonly long Stamp = stamp;
        internal readonly Value Second = second;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Move<T>(T[] array, int source, int target, int count)
    {
        array.AsSpan(source, count).CopyTo(array.AsSpan(target, count));
    }

    static void Main()
    {
        Value[] values = new Value[9];
        Pair[] pairs = new Pair[values.Length];
        for (int i = 0; i < values.Length; ++i)
        {
            values[i] = new Value(i);
            pairs[i] = new Pair(values[i], 0x100000001L * i, new Value(100 + i));
        }
        GC.Collect();
        Move(values, 1, 3, 5);
        Move(pairs, 1, 3, 5);
        Move(values, 4, 2, 5);
        Move(pairs, 4, 2, 5);
        Move(values, 0, 8, 0);
        Move(pairs, 0, 8, 0);
        GC.Collect();
        int[] expected = [0, 1, 2, 3, 4, 5, 8, 5, 8];
        for (int i = 0; i < values.Length; ++i)
        {
            int id = expected[i];
            if (values[i].Id != id || !ReferenceEquals(pairs[i].First, values[i])
                || pairs[i].Stamp != 0x100000001L * id || pairs[i].Second.Id != 100 + id)
                throw new InvalidOperationException("Corrupt reference move at " + i);
        }
        Console.WriteLine("Reference move passed");
    }
}
