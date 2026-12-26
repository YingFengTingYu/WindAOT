static class Program
{
    private static int Sum(IEnumerable<int> source)
    {
        int n = 0;
        foreach (var item in source) n += item;
        return n;
    }

    private class Device(int id)
    {
        public int Id { get; } = id;
    }
    private sealed class Pair(int id) : Device(id);
    private sealed class ById : IComparer<Device>
    {
        public int Compare(Device? x, Device? y) => x!.Id.CompareTo(y!.Id);
    }

    private static void VariantViews(object source)
    {
        Console.WriteLine(source is IEnumerable<Device>);
        Console.WriteLine(source is IReadOnlyList<Device>);
        if (source is not IEnumerable<Device> devices) return;
        int sum = 0;
        foreach (var item in devices) sum += item.Id;
        Console.WriteLine(sum);
        Console.WriteLine(((IReadOnlyList<Device>)source)[1].Id);
        var target = new List<Device>();
        target.AddRange(devices);
        Console.WriteLine(target.Count);
    }

    private static T Divide<T>(T x, T y) where T : System.Numerics.INumber<T> => x / y;
    private static T Remainder<T>(T x, T y) where T : System.Numerics.INumber<T> => x % y;
    private static T Product<T>(T x, T y) where T : System.Numerics.INumber<T> => checked(x * y);
    private static T Difference<T>(T x, T y) where T : System.Numerics.INumber<T> => checked(x - y);

    private static void Arithmetic()
    {
        long[] ticks = [27, 49, 11, 41];
        Console.WriteLine(ticks.Average() == 32);
        Console.WriteLine(ticks.Where(n => n < 45).Average() == 79d / 3);
        Console.WriteLine(Divide(-19, 5));
        Console.WriteLine(Divide(ulong.MaxValue, 3UL));
        Console.WriteLine(Remainder(-29L, 7L));
        Console.WriteLine(Remainder(uint.MaxValue, 11u));
        Console.WriteLine(Remainder(19.5, 2.0) == 1.5);
        Console.WriteLine(Divide(1.0, 0.0) == double.PositiveInfinity);
        Console.WriteLine(Product(2.5f, 4.0f) == 10.0f);
        Console.WriteLine($"{123456789:N0} {long.MinValue:n2} {ulong.MaxValue:N1}");
        Console.WriteLine($"{999.75:N0} {-7654321.125:N3} {-12:F3}");
        Console.WriteLine($"{123456792f} {1.2345679e8f:G}");
        try { Console.WriteLine(Divide(10L, 0L)); }
        catch (DivideByZeroException) { Console.WriteLine("zero divisor"); }
        try { Console.WriteLine(Divide(long.MinValue, -1L)); }
        catch (OverflowException) { Console.WriteLine("division overflow"); }
        try { Console.WriteLine(Product(ulong.MaxValue, 2UL)); }
        catch (OverflowException) { Console.WriteLine("product overflow"); }
        try { Console.WriteLine(Difference(0u, 1u)); }
        catch (OverflowException) { Console.WriteLine("difference overflow"); }
    }

    private static void Main()
    {
        SortedQueries.Run();
        Arithmetic();
        var pairs = new List<Pair> { new(2), new(7) };
        VariantViews(pairs);
        VariantViews(pairs.ToArray());
        VariantViews(new int[] { 1, 2 });
        IComparer<Pair> comparer = new ById();
        Console.WriteLine(comparer.Compare(pairs[1], pairs[0]));
        int[] array = [7, -3, 4, 12, 3, 6, 7];
        Console.WriteLine(Sum(array));
        var list = new List<int>(array);
        list.AddRange([10, 3, 8, -5]);
        Console.WriteLine(Sum(list));
        var keys = new HashSet<int>(list);
        Console.WriteLine(keys.Count);
        var data = list.Where(i => i > 0).Select(i => i * 2).Distinct().OrderByDescending(i => i).ToArray();
        foreach (var x in data) Console.WriteLine(x);
        var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        dict["Abc"] = 11;
        dict["ABC"]++;
        Console.WriteLine(dict["abc"]);
        foreach (var x in dict.Values) Console.WriteLine(x);
        var numbers = Enumerable.Range(1, 58).Where(x => x % 3 == 1).Select(x => x + 19).ToList();
        Console.WriteLine(numbers.Sum());
        ReadOnlyMemory<int> mem = array.AsMemory(1, 4);
        Console.WriteLine(mem.Span[2]);
        GC.Collect();
        Console.WriteLine(mem.Slice(1, 2).ToArray()[0]);
    }
}
