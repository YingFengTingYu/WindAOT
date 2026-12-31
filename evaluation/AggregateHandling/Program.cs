sealed class CustomAggregate : AggregateException
{
    public CustomAggregate(Exception error) : base("base", error) { }
    public override string Message => "custom";
}

static class Program
{
    static void Check(bool value, string label)
    {
        if (!value) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        int count = 0;
        var empty = new AggregateException();
        empty.Handle(_ => { count++; return false; });
        Check(count == 0, "empty");
        try
        {
            empty.Handle(null!);
            throw new Exception("missing null argument check");
        }
        catch (ArgumentNullException ex) { Check(ex.ParamName == "predicate", "predicate parameter"); }

        var a = new Exception("a");
        var b = new InvalidOperationException("b");
        var nested = new AggregateException("nested", b);
        var errors = new AggregateException("work", a, nested, b, a);
        errors.Handle(_ => { count++; return true; });
        Check(count == 4, "all handled");
        count = 0;
        try
        {
            errors.Handle(e =>
            {
                Check(e == errors.InnerExceptions[count++], "iteration order");
                GC.Collect();
                return e == b;
            });
            throw new Exception("missing unhandled errors");
        }
        catch (AggregateException ex)
        {
            Check(ex != errors && count == 4 && ex.InnerExceptions.Count == 3, "new aggregate");
            Check(ex.InnerException == a && ex.InnerExceptions[1] == nested && ex.InnerExceptions[2] == a, "no flatten or deduplication");
            Check(ex.Message == errors.Message + " (a) (" + nested.Message + ") (a)", "full original message");
            Check(errors.InnerExceptions.Count == 4, "original retained");
        }
        count = 0;
        try
        {
            errors.Handle(e => { count++; return e == nested ? throw b : false; });
            throw new Exception("missing callback failure");
        }
        catch (InvalidOperationException ex) { Check(count == 2 && ex == b, "callback exception"); }

        Func<Exception, bool> first = _ => { count++; return false; };
        first += _ => true;
        errors.Handle(first);
        Check(count == 6, "multicast last result");
        try
        {
            new CustomAggregate(a).Handle(_ => false);
            throw new Exception("missing derived result");
        }
        catch (AggregateException ex)
        {
            Check(ex.GetType() == typeof(AggregateException) && ex.Message == "custom (a)", "virtual message");
        }
        try
        {
            AggregateException? missing = null;
            missing!.Handle(null!);
            throw new Exception("missing null receiver check");
        }
        catch (NullReferenceException) { Check(true, "receiver before argument"); }
        return 100;
    }
}
