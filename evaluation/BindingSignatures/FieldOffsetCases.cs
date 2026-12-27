#nullable enable
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Byte-addressed field operations retain each explicit layout and source observation.
internal static class FieldOffsetCases
{
    // Same field spelling, different member designator and displacement.
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct First
    {
        [FieldOffset(0)] public int Header;
        [FieldOffset(4)] public int Count;
        [FieldOffset(8)] public int Other;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Second
    {
        [FieldOffset(0)] public int Header;
        [FieldOffset(4)] public int Other;
        [FieldOffset(8)] public int Count;
    }

    private struct Cell<T>
    {
        public IntPtr Prefix;
        public T Item;
        public int Count;
    }

    private sealed class Holder { public Cell<object> Data; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Bump(ref int value) => value++;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Pair(int before, int after) => 10 * before + after;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Change(ref int target) => target = 7;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Snapshot(ref First value)
    {
        value.Count = 3;
        if (Pair(value.Count, Change(ref value.Count)) != 37) return false;
        value.Count = 2;
        return Pair(Unsafe.ReadUnaligned<int>(ref Unsafe.As<int, byte>(ref value.Count)), Change(ref value.Count)) == 27;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Cross(ref First a, ref Second b)
    {
        a.Count += 7;
        Bump(ref b.Count);
        b.Count += a.Count + 1;
        a.Count = b.Count - a.Count;
        return a.Count * 13 + b.Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int WholeSlot()
    {
        // The two complete slots have the same size. This read/write view is
        // valid on either byte order and still requires the slot-width checks.
        var value = new First { Header = 9, Count = 12, Other = 8 };
        Unsafe.As<First, Second>(ref value).Count += 5;
        Bump(ref Unsafe.As<First, Second>(ref value).Count);
        if (value.Header != 9 || value.Count != 12 || value.Other != 14)
            throw new InvalidOperationException("Slot alias");
        return Unsafe.As<First, Second>(ref value).Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Update<T>(ref Cell<T> a, ref Cell<T> b, T first, T second, bool stop)
    {
        a.Item = first;
        try
        {
            for (int i = 0; i < 3; i++) a.Count++;
            if (stop) throw new InvalidOperationException();
            b.Item = second;
            b.Count += a.Count;
            return a.Item;
        }
        catch (InvalidOperationException)
        {
            a.Count += 10;
            return a.Item;
        }
        finally
        {
            b.Count += 20;
        }
    }

    public static void Verify()
    {
        var a = new First { Header = 1, Other = 19, Count = 2 };
        var b = new Second { Header = 3, Other = 29, Count = 5 };
        if (Cross(ref a, ref b) != 107 || a.Count != 7 || b.Count != 16
            || a.Header != 1 || b.Header != 3 || a.Other != 19 || b.Other != 29 || WholeSlot() != 14 || !Snapshot(ref a))
            throw new InvalidOperationException("Wrong field offset");
        var holder = new Holder();
        holder.Data.Prefix = new IntPtr(61);
        object x = new object(), y = new object();
        if (Update(ref holder.Data, ref holder.Data, x, y, false) != y || holder.Data.Count != 26)
            throw new InvalidOperationException("Shared receiver");
        GC.Collect();
        if (holder.Data.Item != y || holder.Data.Prefix != new IntPtr(61))
            throw new InvalidOperationException("Reference field");
        var p = new Cell<string> { Prefix = new IntPtr(5) };
        var q = new Cell<string> { Prefix = new IntPtr(6) };
        if (Update(ref p, ref q, "before", "after", true) != "before" || p.Count != 13
            || q.Count != 20 || q.Item != null || p.Prefix != new IntPtr(5) || q.Prefix != new IntPtr(6))
            throw new InvalidOperationException("Exception boundary");
        var wide = new Cell<long>();
        var value = new Cell<long>();
        if (Update(ref wide, ref value, 0x11223344_55667788L, -9L, false) != 0x11223344_55667788L
            || value.Item != -9 || wide.Count != 3 || value.Count != 23)
            throw new InvalidOperationException("Closed value layout");
    }
}
