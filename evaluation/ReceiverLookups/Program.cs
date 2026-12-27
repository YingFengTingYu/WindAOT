using Receivers;
using System.Reflection;

static class Program
{
    static void Check(Reader value, Hooks expected)
    {
        if (value.Detected != expected) throw new Exception("Wrong method owner");
        Console.WriteLine((int)value.Detected);
    }

    static void Later() => Check(new Inherited(), Hooks.Read | Hooks.Try);

    // These unbounded reads must still fail explicitly in a trimmed image.
    // A successful, empty answer would expose a partial table as complete.
    static Type dynamicType = typeof(Empty);

    static int CheckTrimming()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        if (dynamicType.GetMethod("Absent", flags) != null) return 1;
        int refused = 0;
        try { dynamicType.GetMethods(); } catch (PlatformNotSupportedException) { refused++; }
        try { dynamicType.GetMethod("Other", flags); } catch (PlatformNotSupportedException) { refused++; }
        try { dynamicType.GetMethod("Absent", flags | BindingFlags.IgnoreCase); }
        catch (PlatformNotSupportedException) { refused++; }
        try { dynamicType.GetMethod("Absent", BindingFlags.Public | BindingFlags.Static); }
        catch (PlatformNotSupportedException) { refused++; }
        dynamicType = typeof(OtherReader);
        try { dynamicType.GetMethod("Absent", flags); } catch (PlatformNotSupportedException) { refused++; }
        Console.WriteLine(refused);
        return refused == 5 ? 0 : 2;
    }

    static int Main(string[] args)
    {
        if (args is ["--check-trimming"]) return CheckTrimming();
        Check(new DefaultReader(), Hooks.None);
        Check(new Direct(), Hooks.Read | Hooks.Local);
        Check(new Direct(), Hooks.Read | Hooks.Local);
        Later();
        if (Reader.Misses != 3 || !new Empty().Missing() || new OtherReader().Detect() != Hooks.None)
            throw new Exception("Unexpected cache or missing-method result");
        Console.WriteLine(Reader.Misses);
        Console.WriteLine(typeof(Dormant).Name);
        return 0;
    }
}
