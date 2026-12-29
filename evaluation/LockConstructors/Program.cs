using System.Runtime.CompilerServices;

[assembly: IgnoresAccessChecksTo("System.Private.CoreLib")]

sealed class Owner
{
    private readonly Lock _plain = new();
    private readonly Lock _on = Construct(true);
    private readonly Lock _off = Construct(false);
    private readonly Lock _computed;
    private int _evaluations;

    private Owner() => _computed = Construct(Argument());

    private bool Argument() => ++_evaluations == 1;

    // The fixture build replaces the three calls with real newobj instructions.
    private static Lock Construct(bool value) => throw new InvalidOperationException("Missing IL fixture");

    private static void Main()
    {
        var owner = new Owner();
        if (owner._evaluations != 1) throw new Exception("Argument must execute exactly once");
        Lock[] locks = [owner._plain, owner._on, owner._off, owner._computed];
        foreach (var gate in locks)
        {
            if (gate == null || gate.IsHeldByCurrentThread) throw new Exception("Initial state");
            lock (gate)
            {
                if (!gate.IsHeldByCurrentThread || !gate.TryEnter(0)) throw new Exception("Reentry");
                gate.Exit();
                int held = 0;
                foreach (var other in locks)
                    if (other.IsHeldByCurrentThread) held++;
                if (held != 1 || !gate.IsHeldByCurrentThread) throw new Exception("Lock identity");
            }
            if (gate.IsHeldByCurrentThread) throw new Exception("Scope release");
        }
        Console.WriteLine("Lock constructors, argument and ownership passed");
    }
}

// CoreCLR checks the access of the IL emitted above against the internal BCL constructor.
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly)]
    sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
    {
        public string AssemblyName { get; } = assemblyName;
    }
}
