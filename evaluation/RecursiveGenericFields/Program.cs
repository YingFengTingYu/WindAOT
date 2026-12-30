using System.Runtime.CompilerServices;

sealed class Chain<T>
{
    public Chain<T[]>? Next;
    public int Id;
}

sealed class Left<T>
{
    public Right<T[]>? Other;
}

sealed class Right<T>
{
    public Left<T>? Other;
}

sealed class Stable<T>
{
    public Stable<T>? Next;
}

sealed class Branch<T>
{
    public Branch<T[]>[]? Children;
}

sealed class Reset<T>
{
    public Reset<bool>? Next;
}

struct Slot<T>
{
    public int Value;
    public Chain<T>? Chain;
}

static class Program
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool CheckDeep(Chain<int[][][][][][]> item) => item.Next?.Id == 71;

    static int Main()
    {
        var item = new Chain<int> { Id = 4, Next = new Chain<int[]> { Id = 5 } };
        Check(item.Next!.Id - item.Id == 1, "reference field read and write");
        var fields = typeof(Chain<int>).GetFields();
        Check(fields.Length == 2, "public fields");
        var next = typeof(Chain<int>).GetField(nameof(Chain<int>.Next))!;
        Check(next.FieldType == typeof(Chain<int[]>), "constructed field type");
        Check(ReferenceEquals(next.GetValue(item), item.Next), "field value");
        var pair = new Left<byte> { Other = new Right<byte[]> { Other = new Left<byte[]>() } };
        Check(pair.Other.Other.Other == null, "mutual recursion");
        Check(typeof(Right<byte[]>).GetField("Other")!.FieldType == typeof(Left<byte[]>), "mutual field type");
        Check(CheckDeep(new Chain<int[][][][][][]> { Next = new Chain<int[][][][][][][]> { Id = 71 } }),
            "explicit deep access");
        Check(typeof(Chain<int[][][][][][]>).GetField("Next")!.FieldType == typeof(Chain<int[][][][][][][]>),
            "explicit deep field type");
        Check(new Stable<int> { Next = new Stable<int>() }.Next.Next == null, "identity substitution");
        Check(new Reset<string> { Next = new Reset<bool>() }.Next.Next == null, "fixed substitution");
        var branch = new Branch<byte> { Children = [new Branch<byte[]>()] };
        Check(branch.Children[0].Children == null, "array of recursive references");
        Check(typeof(Branch<byte>).GetField("Children")!.FieldType == typeof(Branch<byte[]>[]),
            "recursive array field type");
        var slot = new Slot<int> { Value = 8, Chain = item };
        Check(slot.Value + slot.Chain.Next!.Id == 13 && Unsafe.SizeOf<Slot<int>>() == IntPtr.Size * 2,
            "by-value container layout");
        return 100;
    }
}
