using System;
using System.Runtime.CompilerServices;

// A top-level generic reference type. None of these nonvirtual instance
// methods reads this. Only the path below the early return depends on T.
sealed class Subject<T>
{
    [ThreadStatic] internal static object? Cell;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Primitive(bool skip)
    {
        Program.Hits++;
        if (skip) return true;
        return typeof(T).IsPrimitive;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Equal(bool skip)
    {
        Program.Hits++;
        if (skip) return true;
        return typeof(T) == typeof(string);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool ThreadCell(bool skip)
    {
        Program.Hits++;
        if (skip) return true;
        return Cell != null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public object? Empty(bool skip)
    {
        Program.Hits++;
        if (skip) return null;
        return Array.Empty<T>();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Relay(bool skip) => Relayed(skip);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool Relayed(bool skip)
    {
        Program.Hits++;
        if (skip) return true;
        return typeof(T) == typeof(string);
    }
}

static class Program
{
    internal static int Hits;

    // Patch-Calls.ps1 changes these ten calls to plain call. The marker
    // comparison on Empty lets us see a null result without touching the array.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Text(Subject<string> item, int op, bool skip)
    {
        if (op == 0) return item.Primitive(skip);
        if (op == 1) return item.Equal(skip);
        if (op == 2) return item.ThreadCell(skip);
        if (op == 3) return item.Empty(skip) != null;
        return item.Relay(skip);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Other(Subject<object> item, int op, bool skip)
    {
        if (op == 0) return item.Primitive(skip);
        if (op == 1) return item.Equal(skip);
        if (op == 2) return item.ThreadCell(skip);
        if (op == 3) return item.Empty(skip) != null;
        return item.Relay(skip);
    }

    // Tens digit counts writes. Units are 0 for false, 1 for true, 2 for NRE.
    static int Run(bool text, int op, bool skip, bool missing)
    {
        Hits = 0;
        int result;
        try
        {
            bool value = text
                ? Text(missing ? null! : new Subject<string>(), op, skip)
                : Other(missing ? null! : new Subject<object>(), op, skip);
            result = value ? 1 : 0;
        }
        catch (NullReferenceException) { result = 2; }
        return 10 * Hits + result;
    }

    static void Main()
    {
        Subject<string>.Cell = "text";
        Subject<object>.Cell = null;
        // Each line groups skip+null, use+null, use+live as two-digit codes.
        // Calls for string and object alternate within each operation.
        for (int op = 0; op < 5; ++op)
            for (int i = 0; i < 2; ++i)
            {
                int skipped = Run(i == 0, op, true, true);
                int used = Run(i == 0, op, false, true);
                int live = Run(i == 0, op, false, false);
                Console.WriteLine(10000 * skipped + 100 * used + live);
            }
    }
}
