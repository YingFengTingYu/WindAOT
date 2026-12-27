using System.Runtime.CompilerServices;

static class Program
{
    static void Main(string[] args)
    {
        object[] items = [
            new Number(1), new Child(3), new Alternate(5), new Pair(7, 11),
            new Child(1), new Alternate(3), new Pair(7, 11), new Number(3)
        ];
        foreach (var item in items)
            Check(item);
        Console.WriteLine(items[0].Equals(items[4]));
        Console.WriteLine(items[3].Equals(items[6]));
        Console.WriteLine(items[2].Equals(items[1]));
        CheckFallbacks(null);
        object textOnly = new TextOnly();
        object plain = new object();
        object[] sparse = [textOnly, new TextOnly(), plain, new object(), 17, 17, textOnly, plain];
        Console.WriteLine(Sparse(sparse, args.Length == 1 && args[0] == "--sparse" ? 1 << 24 : 1 << 10));
        GC.Collect();

        int count = args.Length == 1 && args[0] == "--stress" ? 1 << 25 : 1 << 14;
        Console.WriteLine(Run(items, count));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check(object item)
    {
        Func<int> hash = item.GetHashCode;
        Func<string?> text = item.ToString;
        Func<object?, bool> equal = item.Equals;
        Console.WriteLine(text() == item.ToString() && hash() == item.GetHashCode() && equal(item) && !equal(null));
        Console.WriteLine(text.Method.DeclaringType!.Name + "/" +
            hash.Method.DeclaringType!.Name + "/" + equal.Method.DeclaringType!.Name);
        var method = typeof(object).GetMethod("ToString", Type.EmptyTypes)!;
        Console.WriteLine((string)method.Invoke(item, null)! == text());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckFallbacks(object? missing)
    {
        object unusual = new Contrary();
        // A virtual Equals can decide both cases itself. Static Equals has
        // reference-identity and null shortcuts before dispatch.
        Console.WriteLine(unusual.Equals(null));
        Console.WriteLine(unusual.Equals(unusual));
        Console.WriteLine(object.Equals(unusual, null));
        Console.WriteLine(object.Equals(unusual, unusual));
        object number = 73;
        Console.WriteLine(number.GetHashCode());
        Console.WriteLine(number.ToString());
        Console.WriteLine(number.Equals(73));
        object plain = new object();
        Console.WriteLine(plain.GetHashCode() == plain.GetHashCode());
        Console.WriteLine(plain.Equals(new object()));
        Console.WriteLine(plain.ToString());
        Console.WriteLine(string.Concat(missing, "tail"));
        try { Console.WriteLine(missing!.ToString()); }
        catch (NullReferenceException) { Console.WriteLine("null text"); }
        try { Console.WriteLine(missing!.GetHashCode()); }
        catch (NullReferenceException) { Console.WriteLine("null hash"); }
        try { Console.WriteLine(missing!.Equals(number)); }
        catch (NullReferenceException) { Console.WriteLine("null equality"); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Sparse(object[] values, int count)
    {
        int hits = 0;
        for (int i = 0; i < count; ++i)
            if (values[i & 7].Equals(values[(i >> 3) & 7])) hits++;
        return hits;
    }

    // All three virtual calls have an observable effect on subsequent lookups.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static uint Run(object[] items, int count)
    {
        uint state = 0x2a6f48c7;
        for (int i = 0; i < count; ++i)
        {
            object x = items[(int)(state & 7)];
            object y = items[i & 7];
            uint delta = x.Equals(y) ? 0x18u : 0x2bu;
            string text = x.ToString()!;
            state = unchecked((state * 1664525u + delta + (uint)text.Length) ^ (uint)x.GetHashCode());
        }
        return state;
    }
}

class Number(int value)
{
    public readonly int Value = value;
    public override int GetHashCode() => Value * 17;
    public override bool Equals(object? other) => other is Number n && n.Value == Value;
    public override string ToString() => "base";
}
sealed class Child(int id) : Number(id);
sealed class TextOnly
{
    public override string ToString() => "text";
}
sealed class Contrary
{
    public override bool Equals(object? other) => other is null;
    public override int GetHashCode() => 73;
}
sealed class Alternate(int id) : Number(id)
{
    public override string ToString() => "alternate";
}
readonly struct Pair(int first, int second)
{
    private readonly int a = first, b = second;
    public override int GetHashCode() => a * 13 + b;
    public override bool Equals(object? other) => other is Pair p && p.a == a && p.b == b;
    public override string ToString() => "pair";
}
