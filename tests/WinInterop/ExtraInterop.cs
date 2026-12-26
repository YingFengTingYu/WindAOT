using System.Collections.Concurrent;
using System.Runtime.InteropServices;

static unsafe class ExtraInterop
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Increment(int input);

    private readonly struct Point(int x, int y)
    {
        internal readonly int X = x, Y = y;
        // This overload is deliberately different from ValueType.Equals.
        public bool Equals(Point other) => false;
    }

    private readonly struct Key(int id)
    {
        private readonly int id = id;
        public override bool Equals(object? other) => other is int value && value == id;
        public override int GetHashCode() => id;
    }

    private static bool Same<T>(T value, object? other) where T : struct => value.Equals(other);

    internal static void Check()
    {
        var point = new Point(1, 3);
        Console.WriteLine(Same(point, new Point(1, 3)));
        Console.WriteLine(Same(point, new Point(1, 2)));
        Console.WriteLine(Same(point, null));
        Console.WriteLine(Same(point, 1));
        Console.WriteLine(Same(new Key(7), 7));
        Console.WriteLine(Same(int.MaxValue, int.MaxValue));
        Console.WriteLine(Same(double.NaN, double.NaN));

        int enabled = 41;
        Increment increment = n => n + enabled;
        nint fn = Marshal.GetFunctionPointerForDelegate(increment);
        GC.Collect();
        Console.WriteLine(fn == Marshal.GetFunctionPointerForDelegate(increment));
        Console.WriteLine(((delegate* unmanaged[Stdcall]<int, int>)fn)(1));
        var recovered = Marshal.GetDelegateForFunctionPointer<Increment>(fn);
        Console.WriteLine(ReferenceEquals(increment, recovered));
        Console.WriteLine(recovered(2));
        try { Marshal.GetFunctionPointerForDelegate<Increment>(null!); }
        catch (ArgumentNullException) { Console.WriteLine("null callback"); }
        GC.KeepAlive(increment);

        Console.WriteLine(string.Format("({0:D3}, {1})", 4, "two"));
        Console.WriteLine(string.Format("{{{2}}} {0} {1}", 1, 2, 3));
        ReadOnlySpan<char> text = "!hello世界!".AsSpan(1, 7);
        Console.WriteLine(string.GetHashCode(text) == "hello世界".GetHashCode());
        Console.WriteLine(string.GetHashCode(text, StringComparison.OrdinalIgnoreCase) ==
            "HELLO世界".GetHashCode(StringComparison.OrdinalIgnoreCase));
        try { Console.WriteLine(string.GetHashCode(text, (StringComparison)100)); }
        catch (ArgumentException) { Console.WriteLine("invalid comparison"); }

        var map = new ConcurrentDictionary<int, string>();
        Console.WriteLine(map.IsEmpty && map.TryAdd(1, "a") && !map.TryAdd(1, "b"));
        Console.WriteLine(map.GetOrAdd(1, "c"));
        Console.WriteLine(map.Count == 1 && map.ContainsKey(1) && map.TryGetValue(1, out string? found) && found == "a");

        int posted = 0;
        var thread = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromMilliseconds(10));
            Volatile.Write(ref posted, 1);
        });
        thread.Start();
        Console.WriteLine(SpinWait.SpinUntil(() => Volatile.Read(ref posted) == 1, TimeSpan.FromSeconds(5)));
        if (!thread.Join(5000)) throw new TimeoutException();
        Console.WriteLine(SpinWait.SpinUntil(() => false, 0));
        try { SpinWait.SpinUntil(() => true, -2); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("timeout"); }
        var spinner = new SpinWait();
        spinner.SpinOnce();
        Console.WriteLine(spinner.Count);
        spinner.Reset();
        Console.WriteLine(spinner.Count);
    }
}
