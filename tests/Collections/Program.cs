record struct Player(int Id, string Name);

static class Program
{
    static void Main()
    {
        var players = new List<Player>();
        for (int i = 0; i < 33; ++i)
            players.Add(new Player(i, "p" + i.ToString()));
        players.RemoveAt(1);
        players.Insert(2, new Player(99, "Alice"));
        players[1] = new Player(-9, "Bob");
        GC.Collect();
        Console.WriteLine(players.Count);
        Console.WriteLine(players[2].Name);
        int sum = 0;
        foreach (var player in players)
        {
            sum += player.Id;
            if (player.Id % 7 == 0) Console.WriteLine(player.Name);
        }
        Console.WriteLine(sum);
        Console.WriteLine($"players: {players.Count,4} · {players[1].Name,-8} | {players[1].Id:D4} | score {sum:X8}");
        double q = -123.5;
        Console.WriteLine($"double = {q:F3}, packed = {(-1L):X16}");
        Console.WriteLine($"max = {ulong.MaxValue}, value = {int.MinValue}");
        Console.WriteLine(12345.625);
        Console.WriteLine(0.1f);
        Console.WriteLine(double.NaN);
        Console.WriteLine(1.5e-15);
        var copy = players.ToArray();
        players.Clear();
        GC.Collect();
        Console.WriteLine(players.Count);
        Console.WriteLine(copy[1].Name);
        var scores = new List<long>(3) { -13, 7, long.MaxValue };
        Console.WriteLine(scores.Capacity);
        Console.WriteLine(scores[2]);
        try
        {
            foreach (long n in scores)
                if (n < 0) scores.RemoveAt(0);
        }
        catch (InvalidOperationException) { Console.WriteLine("mutated"); }
        try { Console.WriteLine(scores[-1]); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("bad index"); }
        var names = new List<string> { "first", "end" };
        names.Insert(1, "middle");
        foreach (string name in names) Console.WriteLine(name);
    }
}
