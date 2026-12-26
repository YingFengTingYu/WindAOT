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

    private static void Main()
    {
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
