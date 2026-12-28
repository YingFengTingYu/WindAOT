using System;

sealed class Transfer : ITransfer
{
    public int Send(string topic, Options options) => options.Count;
    public int Send(string topic, string message) => message.Length;
}

class Program
{
    static void Main()
    {
        ITransfer transfer = new Transfer();
        if (Calls.Compatible(transfer) != 5) throw new Exception("Unchanged overload");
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
        Console.WriteLine("Interface versions passed");
    }
}
