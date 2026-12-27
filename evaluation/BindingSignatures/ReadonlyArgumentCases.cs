#nullable enable
using System;
using System.Runtime.CompilerServices;

internal static class ReadonlyArgumentCases
{
    private class Node
    {
        public int Number;
        public Node? Next;
        public int Read() => Number;
        public void Set(int value) => Number = value;
        public void Link(Node next) => Next = next;
    }

    private sealed class Derived : Node { }

    private struct Counter
    {
        public int Number;
        public void Increment() => Number++;
    }

    private sealed class Cell<T> where T : class
    {
        public T Value;
        public Cell(T value) => Value = value;
        public T Read() => Value;
    }

    private static Node Identity(Node value) => value;
    private static int Field(Node value) => value.Number;
    private static int Inherited(Derived value) => value.Number;
    private static int Optional(Node? value) => value == null ? -1 : value.Number;
    private static ref int Address(Node value) => ref value.Number;
    private static int Pair(Node first, Node second) => first.Number * 10 + second.Number;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Node Replace(ref Node slot, Node replacement) => slot = replacement;

    private static int Reseated(Node value, Node replacement) =>
        Pair(value, value = replacement) * 10 + value.Number;

    private static int Aliased(Node value, Node replacement) =>
        Pair(value, Replace(ref value, replacement)) * 10 + value.Number;

    private static int AssignAndRead(Node value, Node next) => (value.Next = next).Number;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Node Swap(Node first, Node second, int remaining) =>
        remaining == 0 ? first : Swap(second, first, remaining - 1);

    private static int Protected(Node? value, ref int exits)
    {
        try { return value!.Number; }
        catch (NullReferenceException) { return -1; }
        finally { exits++; }
    }

    public static void Verify()
    {
        var a = new Node();
        var b = new Derived();
        a.Set(2);
        b.Set(7);
        a.Link(b);
        if (a.Read() != 2 || Field(b) != 7 || Inherited(b) != 7 || Identity(a) != a
            || a.Next != b || Optional(null) != -1 || Optional(a) != 2)
            throw new InvalidOperationException("Direct reference or field access");
        if (Reseated(a, b) != 277 || Aliased(a, b) != 277 || Swap(a, b, 3) != b
            || AssignAndRead(b, a) != 2 || b.Next != a)
            throw new InvalidOperationException("An evaluation stack snapshot changed");
        int exits = 0;
        if (Protected(null, ref exits) != -1 || Protected(a, ref exits) != 2 || exits != 2)
            throw new InvalidOperationException("Exception path");
        bool caught = false;
        try { _ = Field(null!); }
        catch (NullReferenceException) { caught = true; }
        if (!caught) throw new InvalidOperationException("Lost null guard");
        Address(a) = 4;
        var counter = new Counter();
        counter.Increment();
        if (a.Number != 4 || counter.Number != 1 || new Cell<Node>(a).Read() != a
            || new Cell<Derived>(b).Read() != b)
            throw new InvalidOperationException("Byref or generic field layout");
    }
}
