using System.Runtime.CompilerServices;
using System.Threading.Tasks.Sources;

internal static class Program
{
    static void Check(bool value, [CallerLineNumber] int line = 0)
    {
        if (!value) throw new InvalidOperationException("ValueTask equality failed at " + line);
    }

    static void Compare(ValueTask a, ValueTask b, bool same, [CallerLineNumber] int line = 0)
    {
        Check((a == b) == same && (a != b) != same && a.Equals(b) == same, line);
        Check((b == a) == same && (b != a) != same && b.Equals(a) == same, line);
    }

    static void Compare<T>(ValueTask<T> a, ValueTask<T> b, bool same, [CallerLineNumber] int line = 0)
    {
        Check((a == b) == same && (a != b) != same && a.Equals(b) == same, line);
        Check((b == a) == same && (b != a) != same && b.Equals(a) == same, line);
    }

    readonly struct Parity : IEquatable<Parity>
    {
        readonly int value;
        public Parity(int value) => this.value = value;
        public bool Equals(Parity other) => (value & 1) == (other.value & 1);
    }

    sealed class Source : IValueTaskSource, IValueTaskSource<int>
    {
        public int Queries, Reads;
        public short LastToken;
        public ValueTaskSourceStatus GetStatus(short token)
        {
            Queries++;
            return ValueTaskSourceStatus.Succeeded;
        }
        public void OnCompleted(Action<object?> continuation, object? state, short token,
            ValueTaskSourceOnCompletedFlags flags) => throw new InvalidOperationException("Unexpected subscription");

        void IValueTaskSource.GetResult(short token) => Read(token);
        int IValueTaskSource<int>.GetResult(short token) => Read(token);
        int Read(short token)
        {
            Reads++;
            LastToken = token;
            return 1;
        }
    }

    static void Sources()
    {
        var first = new Source();
        var other = new Source();
        var value = new ValueTask<int>(first, -1);
        Compare(value, new ValueTask<int>(first, -1), true);
        Compare(value, new ValueTask<int>(first, 0), false);
        Compare(value, new ValueTask<int>(other, -1), false);
        Compare(value, new ValueTask<int>(1), false);
        var plain = new ValueTask(other, short.MinValue);
        Compare(plain, new ValueTask(other, short.MinValue), true);
        Compare(plain, new ValueTask(other, 0), false);
        Compare(plain, new ValueTask(first, short.MinValue), false);
        Compare(plain, default, false);
        Check(first.Queries == 0 && other.Queries == 0 && first.Reads == 0 && other.Reads == 0);

        var preserved = value.Preserve();
        var preservedPlain = plain.Preserve();
        Check(first.Reads == 1 && first.LastToken == -1);
        Check(other.Reads == 1 && other.LastToken == short.MinValue);
        Compare(preserved, new ValueTask<int>(Task.FromResult(1)), true);
        Compare(preserved, new ValueTask<int>(1), false);
        Compare(preservedPlain, new ValueTask(Task.CompletedTask), true);
        Compare(preservedPlain, default, false);
        Check(first.Reads == 1 && other.Reads == 1);
        Console.WriteLine("source identity, token and preservation");
    }

    static async ValueTask<int> Number(Task? gate)
    {
        if (gate != null) await gate;
        return 1;
    }

    static async ValueTask Plain(Task? gate)
    {
        if (gate != null) await gate;
    }

    static async Task Main()
    {
        Compare(default, ValueTask.CompletedTask, true);
        Compare(default, new ValueTask(Task.CompletedTask), false);
        Compare(default(ValueTask).Preserve(), default, true);
        Compare<int>(default, new ValueTask<int>(0), true);
        Compare<int>(default, new ValueTask<int>(Task.FromResult(0)), false);
        Compare<int>(default, new ValueTask<int>(1), false);
        Compare<double>(new(double.NaN), new(-double.NaN), true);
        Compare<double>(new(-0.0), new(0.0), true);
        Compare<string?>(default, new((string?)null), true);
        Compare<string>(new("abc"), new(new string(['a', 'b', 'c'])), true);
        Compare<string>(new("abc"), new("xyz"), false);
        Compare<Parity>(new(new Parity(1)), new(new Parity(3)), true);
        Compare<Parity>(new(new Parity(1)), new(new Parity(2)), false);
        Console.WriteLine("defaults and inline result equality");

        var cached = new ValueTask<int>(Task.FromResult(1));
        Compare(cached, new ValueTask<int>(Task.FromResult(1)), true);
        Compare(cached, new ValueTask<int>(1), false);
        Compare(cached, cached.Preserve(), true);
        var task = Task.FromResult(12345);
        Compare<int>(new(task), new(task), true);
        Compare<int>(new(task), new(Task.FromResult(12345)), false);
        Compare<int>(new(12345), new ValueTask<int>(12345).Preserve(), true);
        Compare(new ValueTask(task), new ValueTask(task), true);
        Compare(new ValueTask(task), new ValueTask(Task.FromResult(12345)), false);
        var nested = new ValueTask<Task<int>>(task);
        Check(ReferenceEquals(nested.Result, task));
        Check(ReferenceEquals(await nested.AsTask(), task));
        Compare(nested, new ValueTask<Task<int>>(task), true);
        Compare(nested, new ValueTask<Task<int>>(Task.FromResult(task)), false);
        Check(ReferenceEquals(default(ValueTask).AsTask(), Task.CompletedTask));
        Check(ReferenceEquals(default(ValueTask<int>).AsTask(), Task.FromResult(0)));
        Check(!ReferenceEquals(new ValueTask<int>(12345).AsTask(), new ValueTask<int>(12345).AsTask()));
        Console.WriteLine("explicit task identity and cached results");

        Compare(Number(null), new ValueTask<int>(1), true);
        Compare(Plain(null), default, true);
        var gate = new TaskCompletionSource<bool>();
        var a = Number(gate.Task);
        var b = Number(gate.Task);
        var c = Plain(gate.Task);
        var d = Plain(gate.Task);
        Compare(a, a, true);
        Compare(a, b, false);
        Compare(c, c, true);
        Compare(c, d, false);
        gate.SetResult(true);
        await a;
        await b;
        await c;
        await d;
        Compare(a, b, false);
        Compare(a, new ValueTask<int>(1), false);
        Compare(c, d, false);
        Compare(c, default, false);
        Console.WriteLine("synchronous and suspended async methods");
        Sources();
    }
}
