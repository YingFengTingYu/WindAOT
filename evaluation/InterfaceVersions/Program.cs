using System;

sealed class Transfer : ITransfer
{
    public int Send(string topic, Options options) => options.Count;
    public int Send(string topic, string message) => message.Length;
    public int Read(int count) => count + 1;
    public int Move(int count) => count + 2;
    public int Move(long count) => (int)count + 3;
    public void Dispose() { }
}

class Program
{
    static void Main()
    {
        ITransfer transfer = new Transfer();
        if (Calls.Compatible(transfer) != 5) throw new Exception("Unchanged overload");
        // The old Read reference names IChannel. The old Move reference names
        // ITransfer and cannot bind to a new declaration on IChannel.
        if (Calls.OnParent(transfer) != 10 || ((IChannel)transfer).Move(4) != 6 || transfer.Move(4L) != 7)
            throw new Exception("Interface dispatch");
        try { _ = Calls.Moved(transfer); throw new Exception("Moved method accepted"); }
        catch (MissingMethodException) { }
        try { _ = Calls.Incompatible(transfer); throw new Exception("Missing member accepted"); }
        catch (MissingMethodException) { }
        try { _ = Calls.Bind(transfer); throw new Exception("Invalid delegate accepted"); }
        catch (MissingMethodException) { }
        if (Calls.Entered != 0) throw new Exception("Missing member failed too late");
        if (transfer.Send("new", new Options(8)) != 8) throw new Exception("Replacement overload");
        if (Calls.Read<string>(null!) != 41) throw new Exception("Static initializer");
        Calls.Write<string>(null!, 72);
        Calls.Address<object>(null!)++;
        if (Calls.Read<string>(null!) != 72 || Calls.Read<object>(null!) != 42)
            throw new Exception("Static field through instance opcode");
        var item = new Slots<string> { Bias = 6 };
        if (Calls.Mixed<object>(item, null!) != 78 || Calls.Mixed<string>(item, null!) != 78)
            throw new Exception("Mixed field bindings");

        // A change from Int32 to UInt32 breaks the old MemberRef even though
        // both have the same width. The caller's own catch must not run.
        try { _ = Calls.ReadChanged<string>(null!); throw new Exception("Missing read accepted"); }
        catch (MissingFieldException) { }
        try { _ = Calls.ReadChanged<object>(null!); throw new Exception("Shared missing read accepted"); }
        catch (MissingFieldException) { }
        try { Calls.WriteChanged<string>(null!); throw new Exception("Missing write accepted"); }
        catch (MissingFieldException) { }
        try { Calls.AddressChanged<object>(null!)++; throw new Exception("Missing address accepted"); }
        catch (MissingFieldException) { }
        if (Calls.Entered != 0 || Slots<string>.Changed != 89 || Slots<object>.Changed != 89)
            throw new Exception("Missing field failed too late");
        Console.WriteLine("Interface versions passed");
    }
}
