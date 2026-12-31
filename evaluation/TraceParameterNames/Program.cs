using System;
using System.Runtime.CompilerServices;

static class Program
{
    sealed class Fixture<T>
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Published(T published) => Environment.StackTrace;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Ordinary(T ordinary) => Environment.StackTrace;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Pair<U>(T left, U right) => Environment.StackTrace;
    }

    static void Check(string trace, string name, bool expected)
    {
        if (trace.Contains(name) != expected) throw new Exception(name + " in " + trace);
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        bool usage = args.Length != 0;
        typeof(Fixture<object>).GetMethod(nameof(Fixture<object>.Published));
        typeof(Fixture<int>).GetMethod(nameof(Fixture<int>.Pair));
        Check(Fixture<object>.Published(null), "published", true);
        Check(Fixture<object>.Ordinary(null), "ordinary", usage);
        string pair = Fixture<int>.Pair(7, string.Empty);
        Check(pair, "left", true);
        Check(pair, "right", true);
        return 100;
    }
}
