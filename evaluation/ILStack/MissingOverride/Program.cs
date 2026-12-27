using System.Runtime.CompilerServices;

// Static analysis only. The explicit override has no managed body.
readonly struct ExternalValue
{
    [MethodImpl(MethodImplOptions.InternalCall)]
    public override extern string ToString();
}

static class Program
{
    public static void Main() => System.Console.WriteLine($"{new ExternalValue()}");
}
