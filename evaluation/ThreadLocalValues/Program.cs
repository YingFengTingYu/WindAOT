using System.Threading;

static class Program
{
    readonly record struct Pair(long A, int B);

    static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception(typeof(T).Name);
    }

    static void Require(bool condition)
    {
        if (!condition) throw new Exception("ThreadLocal invariant failed");
    }

    static void Main()
    {
        using var ordinary = new ThreadLocal<int>();
        Expect<InvalidOperationException>(() => _ = ordinary.Values);
        Require(!ordinary.IsValueCreated && ordinary.Value == 0 && ordinary.IsValueCreated);

        int calls = 0;
        var values = new ThreadLocal<string?>(() => { Interlocked.Increment(ref calls); return "default"; }, true);
        using var pairs = new ThreadLocal<Pair>(() => new Pair(41, 1), true);
        Require(values.Values.Count == 0 && !values.IsValueCreated && calls == 0);
        Require(values.Value == "default" && values.Value == "default" && calls == 1);
        IList<string?> before = values.Values;
        values.Value = "owner";
        pairs.Value = new Pair(10, 20);

        Thread worker = new(() =>
        {
            Require(!values.IsValueCreated && values.Value == "default" && pairs.Value == new Pair(41, 1));
            values.Value = null;
            pairs.Value = new Pair(13, 37);
        });
        worker.Start();
        worker.Join();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Require(calls == 2 && before.Count == 1 && before[0] == "default");
        IList<string?> after = values.Values;
        Require(after.Count == 2 && after.Contains(null) && after.Contains("owner"));
        Require(values.Value == "owner" && pairs.Value == new Pair(10, 20));
        Require(pairs.Values.Count == 2 && pairs.Values.Contains(new Pair(13, 37)));
        after.Clear();
        Require(values.Values.Count == 2);
        ((IDisposable)values).Dispose();
        values.Dispose();
        Expect<ObjectDisposedException>(() => _ = values.Value);
        Expect<ObjectDisposedException>(() => _ = values.Values);
        Expect<ObjectDisposedException>(() => _ = values.IsValueCreated);
        Expect<ObjectDisposedException>(() => values.Value = null);

        using var retry = new ThreadLocal<int>(() =>
        {
            if (Interlocked.Increment(ref calls) == 3) throw new FormatException();
            return 123;
        }, true);
        Expect<FormatException>(() => _ = retry.Value);
        Require(!retry.IsValueCreated && retry.Values.Count == 0 && retry.Value == 123 && calls == 4);
        using var fresh = new ThreadLocal<string?>(true);
        Require(fresh.Values.Count == 0 && !fresh.IsValueCreated);
        Console.WriteLine("PASS ThreadLocal factory, snapshots, thread exit, disposal and retry");
    }
}
