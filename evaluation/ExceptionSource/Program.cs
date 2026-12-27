using System.Runtime.CompilerServices;

internal static class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_source")]
    private static extern ref string? Stored(Exception e);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Raise(Exception value) => throw value;

    private static void Propagate(Exception value)
    {
        try { Raise(value); }
        catch (Exception e)
        {
            Console.WriteLine(Stored(e) ?? "<null>");
            throw;
        }
    }

    private static void Main()
    {
        var value = new InvalidOperationException("message") { HelpLink = "help" };
        Console.WriteLine(value.Source ?? "<null>");
        value.Source = new string('x', 17);
        GC.Collect();
        Console.WriteLine(Stored(value));
        Stored(value) = "second";
        Console.WriteLine(value.Source);
        value.Source = null;
        try { Propagate(value); }
        catch (InvalidOperationException e)
        {
            GC.Collect();
            Console.WriteLine(Stored(e) ?? "<null>");
            Console.WriteLine(e.Source);
            Console.WriteLine(Stored(e));
            Console.WriteLine(e.HelpLink);
            Stored(e) = null;
            Console.WriteLine(e.Source);
        }
        value.Source = "override";
        try { Raise(value); }
        catch (Exception e) { Console.WriteLine(e.Source); }
        var aggregate = new AggregateException("wrapper", value) { Source = "aggregate" };
        GC.Collect();
        Console.WriteLine(aggregate.InnerExceptions.Count);
        Console.WriteLine(aggregate.InnerException!.Source);
        Console.WriteLine(Stored(aggregate));
        try { Console.WriteLine(Stored(null!)); }
        catch (NullReferenceException) { Console.WriteLine("null receiver"); }
    }
}
