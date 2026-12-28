using System;
using System.Runtime.CompilerServices;

public static class Calls
{
    public static int Entered;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Incompatible(ITransfer service)
    {
        Entered++;
        try { return service.Send("old", (int?)12); }
        catch (MissingMethodException) { return -1; }
    }

    public static int Compatible(ITransfer service) => service.Send("valid", "hello");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<string, int?, int> Bind(ITransfer service)
    {
        Entered++;
        return service.Send;
    }
}
