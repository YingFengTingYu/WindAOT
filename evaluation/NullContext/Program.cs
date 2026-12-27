using System;
using System.Runtime.CompilerServices;

// A top-level generic reference type. The first methods can write to Hits
// before looking at the receiver. The last two start with a field read.
sealed class Subject<T>
{
    [ThreadStatic] internal static object? Cell;
    private readonly int code = 17;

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

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool ReadFirst(bool skip)
    {
        int before = code;
        Program.Hits++;
        if (skip) return before != 0;
        return Array.Empty<T>().Length < before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool ReadInHandler(bool skip)
    {
        try
        {
            int before = code;
            Program.Hits++;
            if (skip) return before != 0;
            return Array.Empty<T>().Length < before;
        }
        catch (NullReferenceException)
        {
            Program.Hits++;
            return false;
        }
    }
}

static class Program
{
    internal static int Hits;

    // Patch-Calls.ps1 changes these fourteen calls to plain call. The marker
    // comparison on Empty lets us see a null result without touching the array.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Text(Subject<string> item, int op, bool skip)
    {
        if (op == 0) return item.Primitive(skip);
        if (op == 1) return item.Equal(skip);
        if (op == 2) return item.ThreadCell(skip);
        if (op == 3) return item.Empty(skip) != null;
        if (op == 4) return item.Relay(skip);
        if (op == 5) return item.ReadFirst(skip);
        return item.ReadInHandler(skip);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Other(Subject<object> item, int op, bool skip)
    {
        if (op == 0) return item.Primitive(skip);
        if (op == 1) return item.Equal(skip);
        if (op == 2) return item.ThreadCell(skip);
        if (op == 3) return item.Empty(skip) != null;
        if (op == 4) return item.Relay(skip);
        if (op == 5) return item.ReadFirst(skip);
        return item.ReadInHandler(skip);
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
        for (int op = 0; op < 7; ++op)
            for (int i = 0; i < 2; ++i)
            {
                int skipped = Run(i == 0, op, true, true);
                int used = Run(i == 0, op, false, true);
                int live = Run(i == 0, op, false, false);
                Console.WriteLine(10000 * skipped + 100 * used + live);
            }
    }
}
