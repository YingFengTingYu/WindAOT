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

    // This assembly emits ldfld, stfld and ldflda. The replacement contract
    // has the same field signature but provides per-closed-type static storage.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Read<T>(Slots<T> receiver) => receiver.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Write<T>(Slots<T> receiver, int value) => receiver.Value = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ref int Address<T>(Slots<T> receiver) => ref receiver.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<string, int?, int> Bind(ITransfer service)
    {
        Entered++;
        return service.Send;
    }
}
