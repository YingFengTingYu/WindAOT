using System.Runtime.CompilerServices;

static class Program
{
    static readonly AsyncLocal<int> Flow = new();

    enum Failure { None, Check, Result }

    sealed class Gate(bool ready, Failure failure)
    {
        internal readonly Exception Error = new InvalidOperationException();
        internal int Checks, Safe, Unsafe, Results;
        internal Action? Resume;

        internal bool IsCompleted
        {
            get
            {
                Checks++;
                Check(Flow.Value == 23, "check context");
                return failure == Failure.Check ? throw Error : ready;
            }
        }

        internal void Register(Action resume, bool critical)
        {
            if (critical) Unsafe++; else Safe++;
            Resume = resume;
        }

        internal int GetResult()
        {
            Results++;
            Check(Flow.Value == 23, "result context");
            return failure == Failure.Result ? throw Error : 19;
        }
    }

    // GetAwaiter returns the base type. Only the override registers correctly.
    class Reference(Gate gate) : INotifyCompletion
    {
        protected Gate Target => gate;
        public Reference GetAwaiter() => this;
        public bool IsCompleted => gate.IsCompleted;
        public virtual void OnCompleted(Action next) => gate.Register(next, true);
        public int GetResult() => gate.GetResult();
    }

    sealed class Derived(Gate gate) : Reference(gate)
    {
        public override void OnCompleted(Action next) => Target.Register(next, false);
    }

    readonly struct Value(Gate gate) : ICriticalNotifyCompletion
    {
        public Value GetAwaiter() => this;
        public bool IsCompleted => gate.IsCompleted;
        public void OnCompleted(Action next) => gate.Register(next, false);
        void ICriticalNotifyCompletion.UnsafeOnCompleted(Action next) => gate.Register(next, true);
        public int GetResult() => gate.GetResult();
    }

    interface IInline : INotifyCompletion
    {
        Gate Target { get; }

        void INotifyCompletion.OnCompleted(Action next)
        {
            Target.Register(next, false);
            next();
        }
    }

    readonly struct Inline(Gate gate) : IInline
    {
        public Gate Target => gate;
        public Inline GetAwaiter() => this;
        public bool IsCompleted => gate.IsCompleted;
        public int GetResult() => gate.GetResult();
    }

    static async ValueTask<int> AwaitInline(Gate gate)
    {
        Flow.Value = 23;
        return await new Inline(gate);
    }

    static async Task<int> AwaitReference(Gate gate)
    {
        Flow.Value = 23;
        int value = await new Derived(gate);
        return value + Flow.Value;
    }

    static async Task<int> AwaitValue(Gate gate)
    {
        Flow.Value = 23;
        int value = await new Value(gate);
        return value + Flow.Value;
    }

    static void Check(bool condition, string detail)
    {
        if (!condition) throw new Exception(detail);
    }

    static void Run(bool critical, bool ready, Failure failure)
    {
        Flow.Value = 7;
        var gate = new Gate(ready, failure);
        var task = critical ? AwaitValue(gate) : AwaitReference(gate);
        bool suspend = !ready && failure != Failure.Check;
        Check(Flow.Value == 7, "caller context");
        Check(task.IsCompleted != suspend && gate.Checks == 1, "suspension");
        Check(gate.Safe == (suspend && !critical ? 1 : 0) &&
              gate.Unsafe == (suspend && critical ? 1 : 0), "registration");

        // Invoke the saved continuation from a different context, without relying on thread timing.
        Flow.Value = 91;
        if (suspend)
        {
            Check(gate.Results == 0, "early result");
            gate.Resume!();
        }
        try
        {
            int value = task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
            Check(failure == Failure.None && value == 42, "result");
        }
        catch (InvalidOperationException ex)
        {
            Check(failure != Failure.None && ReferenceEquals(ex, gate.Error), "exception");
        }
        Check(Flow.Value == 91, "resumer context");
        Check(gate.Results == (failure == Failure.Check ? 0 : 1), "result count");
    }

    static void Main()
    {
        TaskResults.Run();
        var gate = new Gate(false, Failure.None);
        int value = AwaitInline(gate).AsTask().WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        Check(value == 19 && gate.Checks == 1 && gate.Safe == 1 && gate.Results == 1, "inline registration");
        Console.WriteLine("inline default interface ok");

        foreach (bool critical in new[] { false, true })
        {
            Run(critical, true, Failure.None);
            Run(critical, false, Failure.None);
            Run(critical, false, Failure.Check);
            Run(critical, true, Failure.Result);
            Run(critical, false, Failure.Result);
            Console.WriteLine(critical ? "value unsafe ok" : "reference safe ok");
        }
    }
}
