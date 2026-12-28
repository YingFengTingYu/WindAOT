using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Box(CancellationTokenRegistration registration) => registration;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Release(IDisposable item) => item.Dispose();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Release<T>(T item) where T : IDisposable => item.Dispose();

    static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }

    static void Main()
    {
        int calls = 0;
        using var source = new CancellationTokenSource();
        var first = source.Token.Register(() => calls += 1);
        var second = source.Token.Register(() => calls += 10);
        var live = source.Token.Register(() => calls += 100);
        object empty = Box(default);
        object boxed = Box(first);
        Check(boxed is IDisposable && empty is IDisposable
            && typeof(IDisposable).IsInstanceOfType(boxed)
            && typeof(IDisposable).IsAssignableFrom(typeof(CancellationTokenRegistration)), "disposal interface");
        Check(boxed is IEquatable<CancellationTokenRegistration> eq && eq.Equals(first)
            && !eq.Equals(second) && ((IEquatable<CancellationTokenRegistration>)empty).Equals(default),
            "registration equality");
        Check(boxed is IAsyncDisposable && typeof(IAsyncDisposable).IsAssignableFrom(boxed.GetType()),
            "asynchronous disposal interface");
        Check(boxed.Equals(Box(first)) && !boxed.Equals(Box(second)) && !boxed.Equals(empty)
            && boxed.GetHashCode() == first.GetHashCode() && empty.Equals(Box(default))
            && empty.GetHashCode() == default(CancellationTokenRegistration).GetHashCode(), "boxed registration identity");
        Release((IDisposable)empty);
        Release((IDisposable)boxed);
        Release((IDisposable)boxed);
        Release(second);
        Check(!first.Unregister() && !second.Unregister() && first.Token == source.Token, "detached handles");
        source.Cancel();
        Check(calls == 100, "disposed callback executed");
        Release((IDisposable)Box(live));
        Console.WriteLine("Registration identity and disposal passed");

        using var other = new CancellationTokenSource();
        IDisposable? self = null;
        self = other.Token.Register(() =>
        {
            self!.Dispose();
            ++calls;
        });
        other.Cancel();
        self.Dispose();
        Check(calls == 101, "reentrant cleanup");
        Console.WriteLine("Reentrant registration disposal passed");
    }
}
