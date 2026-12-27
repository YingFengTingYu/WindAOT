using Receivers;

static class Program
{
    static void Check(Reader value, Hooks expected)
    {
        if (value.Detected != expected) throw new Exception("Wrong method owner");
        Console.WriteLine((int)value.Detected);
    }

    static void Later() => Check(new Inherited(), Hooks.Read | Hooks.Try);

    static void Main()
    {
        Check(new DefaultReader(), Hooks.None);
        Check(new Direct(), Hooks.Read | Hooks.Local);
        Check(new Direct(), Hooks.Read | Hooks.Local);
        Later();
        if (Reader.Misses != 3 || !new Empty().Missing() || new OtherReader().Detect() != Hooks.None)
            throw new Exception("Unexpected cache or missing-method result");
        Console.WriteLine(Reader.Misses);
        Console.WriteLine(typeof(Dormant).Name);
    }
}
