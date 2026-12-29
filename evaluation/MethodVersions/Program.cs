using System;

class Program
{
    static void Main(string[] args)
    {
        if (Calls.Compatible() != 25 || new Writer().Send(new Replacement { Value = 5 }) != 105)
            throw new Exception("Unchanged or replacement overload");
        if (args.Length != 0)
        {
            Console.WriteLine("No incompatible calls");
            return;
        }

        // Resolving a bad MemberRef fails on entry, even when the branch
        // containing it is skipped at run time. Inner catches cannot intercept it.
        Check(false);
        Check(true);
        try { _ = Calls.Removed<string>(); throw new Exception("Removed method accepted"); }
        catch (MissingMethodException) { }
        try { _ = Calls.Removed<object>(); throw new Exception("Shared method accepted"); }
        catch (MissingMethodException) { }
        try { _ = Calls.Bind(); throw new Exception("Static delegate accepted"); }
        catch (MissingMethodException) { }
        try { _ = Calls.TypeOnly(); throw new Exception("Missing token accepted"); }
        catch (TypeLoadException ex) when (ex.TypeName == "Retired") { }
        if (Calls.Entered != 0) throw new Exception("Entered an incompatible body");
        Console.WriteLine("Method versions passed");
    }

    static void Check(bool take)
    {
        try { _ = Calls.Changed(take); throw new Exception("Changed overload accepted"); }
        catch (MissingMethodException) { }
        try { _ = Calls.Deleted(take); throw new Exception("Missing type accepted"); }
        catch (TypeLoadException ex) when (ex.TypeName == "Retired") { }
    }
}
