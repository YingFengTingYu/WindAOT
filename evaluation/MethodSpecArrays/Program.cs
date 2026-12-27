using System;
using System.Runtime.CompilerServices;

enum Tiny : byte { A = 0xC1, B = 0x2F }
enum ShortCode : ushort { A = 0x1234, B = 0xA1FE }
enum Wide : uint { A = 0xF1234567, B = 0x2FEDCBA9 }

sealed class Node(int number)
{
    public readonly int Number = number;
}

readonly struct Cell<T, U>(T first, U second)
{
    public readonly T First = first;
    public readonly U Second = second;
}

static class Owner<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T[] Empty() => Array.Empty<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object Choose<U>(bool outer)
    {
        if (outer) return Array.Empty<T>();
        return Array.Empty<U>();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Cell<T, U>[] Cells<U>() => GC.AllocateUninitializedArray<Cell<T, U>>(2);
}

static class Program
{
    // Keep each intrinsic in a small body with no other reason to specialize.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static T[] Empty<T>() => Array.Empty<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T[] Allocate<T>(int n) => GC.AllocateArray<T>(n);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T[] Raw<T>(int n) => GC.AllocateUninitializedArray<T>(n);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T[][] EmptyRows<T>() => Array.Empty<T[]>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T[][] Rows<T>() => GC.AllocateArray<T[]>(2);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T[] New<T>(int n) => new T[n];

    static void Check<T>()
    {
        T[] empty = Empty<T>();
        if (empty.Length != 0 || empty.GetType() != typeof(T[]) || empty.GetType().GetElementType() != typeof(T)
            || !ReferenceEquals(empty, Empty<T>()) || !ReferenceEquals(empty, Owner<T>.Empty()))
            throw new Exception("Wrong closed empty array.");
        T[] a = Allocate<T>(3);
        T[] b = Raw<T>(4);
        if (a.Length != 3 || b.Length != 4 || a.GetType() != typeof(T[]) || b.GetType() != typeof(T[])
            || New<T>(1).GetType() != a.GetType() || ReferenceEquals(a, Allocate<T>(3)))
            throw new Exception("Wrong allocation type, length or identity.");
    }

    static void Main()
    {
        Check<string>();
        Check<Node>();
        Check<Node[]>();
        Check<string[]>();
        Check<Node[,]>();
        Check<string[,]>();
        Check<byte>();
        Check<Tiny>();
        Check<ushort>();
        Check<ShortCode>();
        Check<uint>();
        Check<Wide>();

        if (ReferenceEquals(Empty<string>(), Empty<Node>()) || ReferenceEquals(Empty<byte>(), Empty<Tiny>())
            || !ReferenceEquals(Owner<Node>.Choose<string>(true), Empty<Node>())
            || !ReferenceEquals(Owner<Node>.Choose<string>(false), Empty<string>())
            || !ReferenceEquals(Owner<string>.Choose<Node>(true), Empty<string>())
            || !ReferenceEquals(Owner<string>.Choose<Node>(false), Empty<Node>()))
            throw new Exception("Distinct owner and method slots collapsed.");

        var rows = Rows<Node>();
        rows[1] = [new Node(47)];
        if (rows.GetType() != typeof(Node[][]) || Rows<string>().GetType() != typeof(string[][])
            || !ReferenceEquals(EmptyRows<Node>(), Empty<Node[]>())
            || !ReferenceEquals(EmptyRows<string>(), Empty<string[]>()))
            throw new Exception("An array-valued element lost one level.");

        var tiny = Raw<Tiny>(3);
        tiny[0] = Tiny.A;
        tiny[1] = Tiny.B;
        tiny[2] = Tiny.A;
        var shorts = Allocate<ShortCode>(2);
        shorts[1] = ShortCode.B;
        var wide = Raw<Wide>(2);
        wide[0] = Wide.A;
        wide[1] = Wide.B;
        if (tiny[0] != Tiny.A || tiny[1] != Tiny.B || tiny[2] != Tiny.A || (ushort)shorts[0] != 0
            || shorts[1] != ShortCode.B || wide[0] != Wide.A || wide[1] != Wide.B)
            throw new Exception("Wrong element width or initialization.");

        var first = Owner<Node>.Cells<string>();
        var second = Owner<string>.Cells<Node>();
        first[1] = new Cell<Node, string>(new Node(11), "left");
        second[0] = new Cell<string, Node>("right", new Node(29));
        GC.Collect();
        if (first.GetType() != typeof(Cell<Node, string>[]) || second.GetType() != typeof(Cell<string, Node>[])
            || first[1].First.Number != 11 || first[1].Second != "left"
            || second[0].First != "right" || second[0].Second.Number != 29 || rows[1][0].Number != 47)
            throw new Exception("Wrong closed struct or lost a managed reference.");

        // Address-taken intrinsic wrappers have no call-site MethodSpec.
        Func<string[]> text = Array.Empty<string>;
        Func<Node[]> nodes = Array.Empty<Node>;
        if (!ReferenceEquals(text(), Empty<string>()) || !ReferenceEquals(nodes(), Empty<Node>()))
            throw new Exception("A token-free wrapper used another singleton.");
        Console.WriteLine("methodspec arrays ok");
    }
}
