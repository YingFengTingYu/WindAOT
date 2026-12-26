using System.Runtime.CompilerServices;

internal static class TemporaryRoots
{
    private sealed class Cell
    {
        public int Value;
        public Cell? Next;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Cell Make(int value)
    {
        GC.Collect();
        return new Cell { Value = value };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Sum(Cell a, Cell b, Cell c)
    {
        GC.Collect();
        return a.Value + b.Value + c.Value;
    }

    private static int Branch(bool choose) =>
        Sum(Make(1), choose ? Make(2) : Make(3), Make(4));

    private static int Read(ref int interior, Cell other)
    {
        GC.Collect();
        return interior + other.Value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Fresh(out WeakReference<object> weak)
    {
        var cell = Make(41);
        weak = new WeakReference<object>(cell);
        return cell;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Use(Cell cell)
    {
        GC.Collect();
        return cell.Value + 1;
    }

    internal static void Released()
    {
        // Fresh returns the only strong reference. The cast must preserve it
        // through Use, but the evaluation stack is empty at the collection.
        int value = Use((Cell)Fresh(out var weak));
        GC.Collect();
        Console.WriteLine(value);
        Console.WriteLine(weak.TryGetTarget(out _));
    }

    internal static void Check()
    {
        // The initializer keeps a duplicated receiver across allocations.
        var head = new Cell { Value = 13, Next = Make(17) };
        if (head.Value != 13 || head.Next.Value != 17 || Branch(true) != 7 || Branch(false) != 8 ||
            Read(ref Make(23).Value, Make(31)) != 54)
            throw new InvalidOperationException("Lost a live operand during a collection.");
        Console.WriteLine("temporary roots ok");
    }
}
