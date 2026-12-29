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

    public static int OnParent(ITransfer service) => service.Read(9);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Moved(ITransfer service)
    {
        Entered++;
        return service.Move(4);
    }

    // This assembly emits ldfld, stfld and ldflda. The replacement contract
    // has the same field signature but provides per-closed-type static storage.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Read<T>(Slots<T> receiver) => receiver.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Write<T>(Slots<T> receiver, int value) => receiver.Value = value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ref int Address<T>(Slots<T> receiver) => ref receiver.Value;

    // Only the second field access is a static lookup, fixed to Slots<string>
    // even when this generic method is compiled as a shared body.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Mixed<T>(Slots<string> item, Slots<string> receiver) => item.Bias + receiver.Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ReadChanged<T>(Slots<T> receiver)
    {
        Entered++;
        try { return receiver.Changed; }
        catch (MissingFieldException) { return -1; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WriteChanged<T>(Slots<T> receiver)
    {
        Entered++;
        receiver.Changed = 123;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ref int AddressChanged<T>(Slots<T> receiver)
    {
        Entered++;
        return ref receiver.Changed;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<string, int?, int> Bind(ITransfer service)
    {
        Entered++;
        return service.Send;
    }
}
