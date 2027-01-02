using System.Text;
using System.Runtime.CompilerServices;
struct Item(int value)
{
    int n = value;
    public override string ToString() { n++; return "item" + n; }
    public int Value => n;
}
static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Concat<T>(IEnumerable<T> x) => string.Concat(x);
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Join<T>(IEnumerable<T> x) => string.Join("|", x);
    static IEnumerable<T> Iter<T>(T[] source) { foreach (var x in source) yield return x; }
    static void Main()
    {
        Rune[] runes = [new Rune('A'), new Rune(0x1F642), new Rune(0x6C49), new Rune(0)];
        Console.WriteLine(string.Concat(runes));
        Console.WriteLine(string.Join("|", runes));
        Console.WriteLine(Concat(runes));
        Console.WriteLine(Join(new List<Rune>(runes)));
        Console.WriteLine(Concat(Iter(runes)));
        Console.WriteLine(Join(Iter(runes)));
        Console.WriteLine("empty:" + Concat(Array.Empty<Rune>()));
        Item[] xs = [new(1),new(2),new(3)];
        Console.WriteLine(Concat(xs));
        Console.WriteLine(string.Join("|", new List<Item>(xs)));
        Console.WriteLine(Join(Iter(xs)));
        Console.WriteLine(xs[0].Value);
        try { Console.WriteLine(Concat<Item>(null!)); } catch (ArgumentNullException e) { Console.WriteLine(e.ParamName); }
        Console.WriteLine(new StringBuilder().AppendJoin(',', runes).ToString());
        Console.WriteLine(new StringBuilder().AppendJoin(',', Iter(xs)).ToString());
    }
}
