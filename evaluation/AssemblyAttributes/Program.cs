using System;
using AttributeContracts;

[assembly: Provider(typeof(Outer.Worker), Extra = typeof(Outer.Extra), Remote = "Outer+Remote, AssemblyAttributes")]
[assembly: Unused(typeof(Outer.Other))]

public static class Outer
{
    public sealed class Worker : IWorker
    {
        public Worker() { }
        public Worker(int arg) => throw new InvalidOperationException();
        public int Value() => 73;
    }
    public sealed class Extra { }
    public sealed class Remote { }
    public sealed class Other { }
}

internal static class Program
{
    static void Main()
    {
        var assembly = typeof(Program).Assembly;
        int value = Providers.Read([assembly, assembly]);
        if (value != 73) throw new InvalidOperationException("Provider was not invoked.");
        Console.WriteLine(value);
    }
}
