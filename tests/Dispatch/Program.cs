using Rules;
using System.Runtime.CompilerServices;

static class Program
{
    private delegate int Compute(int x, int y);
    private interface IReader { int Read(ref Accumulator value); }
    private sealed class Reader : IReader
    {
        public int Read(ref Accumulator value) => value.Total;
    }

    private static int Add(int x, int y) => x + y;
    private static int Bonus(int x) => x + 42;
    private static Func<int, int> Counter(int start) => x => start += x;

    static void Main()
    {
        Rule[] rules = [new DoubleRule(7), new OffsetRule(11)];
        int score = 1;
        foreach (var rule in rules)
        {
            score = rule.Apply(score) + rule.Bonus();
            IRule r = rule;
            Console.WriteLine(r.Apply(score));
            Console.WriteLine(Score.Run(ref r, 4));
            Func<int, int> handler = rule.Apply;
            GC.Collect();
            Console.WriteLine(handler(2));
        }
        var acc = new Accumulator(10);
        Console.WriteLine(Score.Run(ref acc, 22));
        Console.WriteLine(acc.Total);
        IRule boxed = acc;
        Console.WriteLine(boxed.Apply(33));
        Console.WriteLine(((Accumulator)boxed).Total);
        Console.WriteLine(acc.Total);
        // A previously proven direct call must not lend its byref proof to
        // every future invocation via the same interface dispatch stub.
        var reader = new Reader();
        Console.WriteLine(reader.Read(ref acc));
        IReader indirect = reader;
        try { Console.WriteLine(indirect.Read(ref Unsafe.NullRef<Accumulator>())); }
        catch (NullReferenceException) { Console.WriteLine("null byref"); }
        Compute sum = Add;
        Console.WriteLine(sum(18, 3));
        Console.WriteLine(Score.Invoke(Bonus, 21));
        var counter = Counter(3);
        GC.Collect();
        Console.WriteLine(Score.Invoke(counter, 13));
        Console.WriteLine(Score.Invoke(counter, 27));
        Factor<int>[] items = [new Factor<int>(9), new Triple(4)];
        foreach (var item in items) Console.WriteLine(item.Get());
        object[] covariant = new string[1];
        try { covariant[0] = new OffsetRule(1); }
        catch (ArrayTypeMismatchException) { Console.WriteLine("covariant"); }
        Console.WriteLine(score);
    }
}
