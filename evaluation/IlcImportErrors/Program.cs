using System;
using System.IO;
using System.Runtime.CompilerServices;

sealed class Transport : ITransfer
{
    public int Send(string topic, Options options) => options.Count;
    public int Send(string topic, string message) => message.Length;
}

static class Program
{
    private static int entered;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OnlyInFailedImport() => entered++;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int LoadOptional()
    {
        OnlyInFailedImport();
        try { return OptionalInput.Read(); }
        catch (FileNotFoundException) { return -1; }
    }

    static void Main()
    {
        var service = new Transport();
        if (Calls.Compatible(service) != 5) throw new Exception("compatible overload");
        try { _ = Calls.Incompatible(service); throw new Exception("missing method accepted"); }
        catch (MissingMethodException ex) { Console.WriteLine(ex.GetType().Name); }
        try { _ = Calls.Bind(service); throw new Exception("missing binding accepted"); }
        catch (MissingMethodException ex) { Console.WriteLine(ex.GetType().Name); }
        try { _ = LoadOptional(); throw new Exception("missing assembly accepted"); }
        catch (FileNotFoundException ex) { Console.WriteLine(ex.GetType().Name); }
        if (Calls.Entered != 0 || entered != 0) throw new Exception("late import failure");
        Console.WriteLine("ILC import errors passed");
    }
}
