record struct Reward(string Label, int Points);

static class Program
{
    static void Main()
    {
        var rewards = new Dictionary<int, Reward>(1);
        for (int i = 0; i < 70; ++i)
            rewards.Add(i * 64, new Reward("reward" + i.ToString(), i * 3));
        rewards.Remove(64, out var removed);
        Console.WriteLine(removed.Label);
        Console.WriteLine(rewards.ContainsKey(64));
        Console.WriteLine(rewards.TryAdd(128, new Reward("unused", 0)));
        rewards[7] = removed;
        GC.Collect();
        Console.WriteLine(rewards[7].Label);
        int total = 0;
        foreach (var pair in rewards) total += pair.Key + pair.Value.Points;
        Console.WriteLine(total);
        Console.WriteLine(rewards.Count);
        try { Console.WriteLine(rewards[900].Points); }
        catch (KeyNotFoundException) { Console.WriteLine("missing"); }
        var counts = new Dictionary<string, int>();
        counts.Add("Aa", 1);
        counts.Add("BB", 2);
        string prefix = "测试";
        counts.Add(prefix + "键", 3);
        counts["BB"] += counts["测试键"];
        Console.WriteLine(counts["BB"]);
        Console.WriteLine(counts["Aa"]);
        try { counts.Add("BB", 0); }
        catch (ArgumentException) { Console.WriteLine("duplicate"); }
        try { counts.Add(null!, 0); }
        catch (ArgumentNullException) { Console.WriteLine("null"); }
        Console.WriteLine(counts.TryGetValue("none", out int n));
        Console.WriteLine(n);
        counts.Remove("Aa");
        foreach (var (key, value) in counts) Console.WriteLine($"{key}={value}");
        counts.Clear();
        GC.Collect();
        Console.WriteLine(counts.Count);
        Reward? maybe = new Reward("nullable", 9);
        object? boxed = maybe;
        GC.Collect();
        var restored = (Reward?)boxed;
        Console.WriteLine(restored.HasValue);
        Console.WriteLine(restored!.Value.Label);
        int? optional = null;
        boxed = optional;
        Console.WriteLine(boxed == null);
        Console.WriteLine(((int?)boxed).GetValueOrDefault(-1));
        optional = 41;
        Console.WriteLine((optional + 1).GetValueOrDefault());
        try { Console.WriteLine(((int?)boxed)!.Value); }
        catch (InvalidOperationException) { Console.WriteLine("empty"); }
    }
}
